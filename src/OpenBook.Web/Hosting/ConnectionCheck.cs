using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using OpenBook.Infrastructure.Net;
using OpenBook.Web.Security;

namespace OpenBook.Web.Hosting;

/// <summary>What the address in customers' links led to, the last time the connection check ran.</summary>
public enum ReachOutcome
{
    /// <summary>No address is set (Settings → Email, or Online payments).</summary>
    NoAddress,

    /// <summary>The address isn't a web address OpenBook can open.</summary>
    NotAnAddress,

    /// <summary>The name resolves to a private or local network address: customers elsewhere can't reach it.</summary>
    PrivateNetwork,

    /// <summary>The name isn't found.</summary>
    NameNotFound,

    /// <summary>Nothing answered at the address.</summary>
    NoAnswer,

    /// <summary>No answer within the time allowed.</summary>
    TimedOut,

    /// <summary>The HTTPS certificate wasn't accepted.</summary>
    Certificate,

    /// <summary>The address sends browsers somewhere else.</summary>
    Redirected,

    /// <summary>Something answered, but not this OpenBook.</summary>
    SomethingElse,

    /// <summary>It reaches this OpenBook's ordinary port: everything, sign-in included.</summary>
    OrdinaryPort,

    /// <summary>It reaches this OpenBook's public port: customers' pages only.</summary>
    PublicPort,
}

/// <param name="Detail">The status code, where a redirect went, or the error, for whoever looks into it.</param>
/// <param name="ViaTailnet">A Tailscale address, opened through the server's own tailnet: from there it can't be seen as the
/// internet sees it, so whether customers reach it is Funnel's to say (the setup helper checks that, L23).</param>
public sealed record ReachResult(DateTimeOffset At, string? Address, ReachOutcome Outcome, string? Detail, bool Https, TimeSpan Took, bool ViaTailnet = false)
{
    /// <summary>It reached this OpenBook, by either port.</summary>
    public bool Reached => Outcome is ReachOutcome.OrdinaryPort or ReachOutcome.PublicPort;
}

/// <summary>
/// The connection check on Settings → System (2026-11-29): opens <c>/reach</c> at the address OpenBook puts in customers'
/// links, from outside as a customer would (through the router or tunnel), and says whether it came back to this
/// OpenBook and by which port. Through the public port is what's wanted for a server whose people reach it privately;
/// through the ordinary port means the sign-in page faces whoever has the address. Calls go through
/// <see cref="PublicNetwork"/>, since the address is typed in: a name on a private network is reported, not opened.
/// </summary>
public sealed class ConnectionCheck(IHttpClientFactory clients, OpenBook.Application.IClock clock)
{
    public const string HttpClientName = "connection-check";

    /// <summary>For Tailscale addresses (<c>….ts.net</c>), which on the server resolve to its tailnet (<see cref="PublicNetwork.TailnetHandler"/>).</summary>
    public const string TailnetClientName = "connection-check-tailnet";

    /// <summary>This copy of OpenBook, so the check knows it came back to itself rather than to another server.</summary>
    public string Instance { get; } = Guid.NewGuid().ToString("N");

    /// <summary>The last check's result, until OpenBook restarts.</summary>
    public ReachResult? Last { get; private set; }

    /// <summary>What <c>/reach</c> answers.</summary>
    public sealed record Answer(string OpenBook, string Port);

    public Answer AnswerFor(HttpContext http, int? publicPort)
    {
        ArgumentNullException.ThrowIfNull(http);
        return new Answer(Instance, PublicPort.IsPublic(http, publicPort) ? "public" : http.CameFromOutside() ? "outside" : "ordinary");
    }

    public async Task<ReachResult> RunAsync(string? address, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var at = clock.UtcNow;
        var tailnet = false;
        ReachResult Result(ReachOutcome outcome, string? detail = null, bool https = false) =>
            Last = new ReachResult(at, address, outcome, detail, https, Stopwatch.GetElapsedTime(started), tailnet);

        if (string.IsNullOrWhiteSpace(address))
            return Result(ReachOutcome.NoAddress);
        if (!Uri.TryCreate(address.TrimEnd('/') + PublicPort.ReachPath, UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            return Result(ReachOutcome.NotAnAddress);

        var https = url.Scheme == Uri.UriSchemeHttps;
        tailnet = PublicNetwork.IsTailnetName(url.Host);
        var client = clients.CreateClient(tailnet ? TailnetClientName : HttpClientName);
        try
        {
            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
                return Result(ReachOutcome.Redirected, response.Headers.Location?.ToString() ?? status.ToString(System.Globalization.CultureInfo.InvariantCulture), https);
            if (response.StatusCode != HttpStatusCode.OK)
                return Result(ReachOutcome.SomethingElse, $"{status} {response.ReasonPhrase}", https);

            Answer? answer;
            try
            {
                answer = await response.Content.ReadFromJsonAsync<Answer>(ct);
            }
            catch (System.Text.Json.JsonException)
            {
                answer = null;
            }
            catch (NotSupportedException)
            {
                // Not JSON at all: a web page of something else's.
                answer = null;
            }

            if (answer is null || !string.Equals(answer.OpenBook, Instance, StringComparison.Ordinal))
                return Result(ReachOutcome.SomethingElse, answer is null ? "not OpenBook" : "another copy of OpenBook", https);
            return Result(answer.Port == "public" ? ReachOutcome.PublicPort : ReachOutcome.OrdinaryPort, null, https);
        }
        catch (HttpRequestException ex) when (ex is PrivateNetworkException || ex.InnerException is PrivateNetworkException)
        {
            return Result(ReachOutcome.PrivateNetwork, url.Host, https);
        }
        catch (HttpRequestException ex)
        {
            var outcome = ex.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => ReachOutcome.NameNotFound,
                HttpRequestError.SecureConnectionError => ReachOutcome.Certificate,
                _ => ReachOutcome.NoAnswer,
            };
            return Result(outcome, ex.InnerException?.Message ?? ex.Message, https);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return Result(ReachOutcome.TimedOut, null, https);
        }
    }
}
