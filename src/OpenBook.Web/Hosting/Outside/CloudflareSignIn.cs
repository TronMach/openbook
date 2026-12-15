using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace OpenBook.Web.Hosting.Outside;

/// <summary>
/// "Connect to Cloudflare": the person allows OpenBook in their browser, which comes back to this computer with a code
/// (OAuth, authorization code with PKCE; no secret, since everyone can read this program). The access lasts an hour at most,
/// lives in this process only, and is given up with <see cref="RevokeAsync"/> when the setup ends.
/// </summary>
public sealed class CloudflareSignIn(HttpClient http, string clientId, int port = CloudflareSignIn.RegisteredPort)
{
    public const string AuthorizePage = "https://dash.cloudflare.com/oauth2/auth";
    public const string TokenPage = "https://dash.cloudflare.com/oauth2/token";
    public const string RevokePage = "https://dash.cloudflare.com/oauth2/revoke";

    /// <summary>The return address is registered with Cloudflare, port included, so it can't be another.</summary>
    public const int RegisteredPort = 53682;

    /// <summary>Only what's used: list domains, make one DNS record, make a tunnel.</summary>
    public const string Scopes = "zone.read dns.write teams-connectors.write";

    private const int LongestRequest = 16 * 1024;

    /// <summary>How long the person has to sign in and press Allow.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(10);

    private string ReturnAddress => $"http://127.0.0.1:{port}/callback";

    /// <summary>Opens Cloudflare's page through <paramref name="open"/> and waits for the person. Gives the access token.</summary>
    /// <exception cref="InvalidOperationException">They said no, ran out of time, or Cloudflare refused.</exception>
    public async Task<string> RunAsync(Func<string, Task> open, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(open);
        var verifier = Random();
        var state = Random();
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        using var listener = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException($"Another program on this computer is using port {port}, which Cloudflare's answer comes back to. Close other OpenBook setup windows, or restart this computer, and try again.", ex);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        string code;
        try
        {
            var answer = WaitAsync(listener, state, limit.Token);
            await open($"{AuthorizePage}?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(ReturnAddress)}"
                + $"&scope={Uri.EscapeDataString(Scopes)}&state={state}&code_challenge={challenge}&code_challenge_method=S256");
            var (given, refused) = await answer;
            code = given ?? throw new InvalidOperationException(refused == "access_denied"
                ? "Cloudflare wasn't allowed, so nothing was changed. To go on, press the button again and choose Allow."
                : $"Cloudflare didn't allow it ({refused ?? "no reason given"}). Nothing was changed.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Nothing came back from Cloudflare in time, so nothing was changed. Press the button again, sign in, and choose Allow.");
        }

        var (token, error) = Cloudflare.ParseGrant(await PostAsync(TokenPage, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = ReturnAddress,
            ["client_id"] = clientId,
            ["code_verifier"] = verifier,
        }, ct));
        return token ?? throw new InvalidOperationException($"Cloudflare didn't finish the sign-in ({error ?? "its answer couldn't be read"}). Try again.");
    }

    /// <summary>Gives the access up. It ends by itself within the hour, so a failure here isn't worth stopping for.</summary>
    public async Task<bool> RevokeAsync(string token)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token, ["token_type_hint"] = "access_token", ["client_id"] = clientId });
            using var response = await http.PostAsync(new Uri(RevokePage), content, CancellationToken.None);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<string> PostAsync(string page, Dictionary<string, string> form, CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var response = await http.PostAsync(new Uri(page), content, ct);
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new InvalidOperationException($"Cloudflare couldn't be reached ({ex.Message}). Check this computer's internet connection and try again.", ex);
        }
    }

    /// <summary>
    /// Waits for the browser to come back with our own <paramref name="state"/>. Anything else that connects (a browser's
    /// spare connection, another page guessing) is answered and ignored, each on its own so none holds up the real one.
    /// </summary>
    private static async Task<(string? Code, string? Error)> WaitAsync(TcpListener listener, string state, CancellationToken ct)
    {
        var found = new TaskCompletionSource<(string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = ct.Register(() => found.TrySetCanceled(ct));
        using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var accepting = Task.Run(async () =>
        {
            try
            {
                while (true)
                    _ = AnswerAsync(await listener.AcceptTcpClientAsync(done.Token), state, found, done.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }, CancellationToken.None);
        try
        {
            return await found.Task;
        }
        finally
        {
            await done.CancelAsync();
            await accepting;
        }
    }

    private static async Task AnswerAsync(TcpClient client, string state, TaskCompletionSource<(string?, string?)> found, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var request = await ReadRequestLineAsync(stream, ct);
                var (mine, code, error) = ReadCallback(request, state);
                var text = !mine ? "This isn't the answer OpenBook is waiting for."
                    : code is not null ? "OpenBook is connected to Cloudflare. Close this page and go back to the OpenBook window."
                    : "Cloudflare didn't allow it. Close this page and go back to the OpenBook window.";
                var page = Encoding.UTF8.GetBytes($"<!DOCTYPE html><html lang=\"en\"><meta charset=\"utf-8\"><title>OpenBook</title><body style=\"font-family:sans-serif;margin:3em\"><p>{text}</p></body></html>");
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {(mine ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {page.Length}\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"), CancellationToken.None);
                await stream.WriteAsync(page, CancellationToken.None);
                client.Client.Shutdown(SocketShutdown.Send);
                if (mine)
                    found.TrySetResult((code, code is null ? error : null));
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private static async Task<string> ReadRequestLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[LongestRequest];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct);
            if (read == 0)
                break;
            length += read;
            // The whole head, so the browser isn't cut off while it's still sending.
            if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0)
                break;
        }

        var text = Encoding.ASCII.GetString(buffer, 0, length);
        var end = text.IndexOf("\r\n", StringComparison.Ordinal);
        return end < 0 ? "" : text[..end];
    }

    /// <summary>Reads <c>GET /callback?code=…&amp;state=… HTTP/1.1</c>; not ours unless the state is.</summary>
    public static (bool Mine, string? Code, string? Error) ReadCallback(string requestLine, string state)
    {
        ArgumentNullException.ThrowIfNull(requestLine);
        var parts = requestLine.Split(' ');
        if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/callback?", StringComparison.Ordinal))
            return (false, null, null);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(parts[1]["/callback".Length..]);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(Value("state")), Encoding.UTF8.GetBytes(state)))
            return (false, null, null);
        var code = Value("code");
        var error = new string([.. Value("error").Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(60)]);
        return (true, code.Length == 0 ? null : code, error.Length == 0 ? null : error);

        string Value(string name) => query.TryGetValue(name, out var value) ? value.ToString() : "";
    }

    private static string Random() => Base64Url(RandomNumberGenerator.GetBytes(48));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
