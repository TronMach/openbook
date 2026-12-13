using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;
using OpenBook.Web.Security;

namespace OpenBook.Web.Diagnostics;

/// <summary>
/// A form sent with a token that no longer fits (the page sat open past a sign-in or sign-out in another tab, or past
/// a restart that changed the keys) is refused with a 400, as it must be. This gives the person a page that says so
/// instead of a blank one: the request goes on as a plain GET, so the status page that follows
/// (<c>UseStatusCodePagesWithReExecute</c>, just outside this) draws <c>NotFound.razor</c>, which reads
/// <see cref="Key"/> and shows "This page is out of date". Nothing of the refused form is read after this, which also
/// keeps the status page from failing on a form it may not touch (that failure was a blank 500 and three stack traces
/// in the log for each such form). One log line now.
/// </summary>
internal sealed partial class OutOfDateFormMiddleware(RequestDelegate next, ILogger<OutOfDateFormMiddleware> logger)
{
    /// <summary>In <c>HttpContext.Items</c> when the request was an out-of-date form: the local page to go back to, or "".</summary>
    public const string Key = "OpenBook.OutOfDateForm";
    private const string RefusedKey = "OpenBook.OutOfDateForm.Refused";

    public async Task InvokeAsync(HttpContext http)
    {
        await next(http);

        var request = http.Request;
        if (http.Response.StatusCode != StatusCodes.Status400BadRequest || http.Response.HasStarted
            || !HttpMethods.IsPost(request.Method) || !IsForm(request.ContentType)
            || request.Path.StartsWithSegments("/api") || request.Path.StartsWithSegments("/_blazor")
            || !TokenRefused(http))
        {
            return;
        }

        // Not a warning: anyone can cause these, and warnings fill the System page's short list.
        var refused = Printable(request.Path.Value);
        Refused(logger, refused);
        http.Items[Key] = Back(http) ?? "";
        // From here the request is a plain GET: the status page mustn't run the form or read it.
        request.Method = HttpMethods.Get;
        request.ContentType = null;
        request.ContentLength = null;
        request.Body = Stream.Null;
        http.Features.Set<IFormFeature>(new FormFeature(FormCollection.Empty));
        http.Features.Set<IAntiforgeryValidationFeature>(null);
        // A page that refuses its form has already said its answer is HTML, and the status page leaves such an answer alone.
        http.Response.ContentType = null;
    }

    /// <summary>
    /// The framework marks a refused token on the request when the endpoint binds a form or is a page. The two
    /// endpoints that check the token by hand (sign-out, ending a session) answer with <see cref="Refuse"/>.
    /// </summary>
    private static bool TokenRefused(HttpContext http) =>
        http.Features.Get<IAntiforgeryValidationFeature>() is { IsValid: false } || http.Items.ContainsKey(RefusedKey);

    /// <summary>Read from the header: <c>HasFormContentType</c> itself fails on a request whose token was refused.</summary>
    private static bool IsForm(string? contentType) =>
        contentType is not null
        && (contentType.StartsWith("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase)
            || contentType.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase));

    /// <summary>The answer of an endpoint that checked the token itself and found it wrong.</summary>
    public static IResult Refuse(HttpContext http)
    {
        http.Items[RefusedKey] = true;
        return Results.BadRequest();
    }

    /// <summary>The page the form was on, when the browser says and it's one of ours; a page's own address otherwise.</summary>
    private static string? Back(HttpContext http)
    {
        if (Uri.TryCreate(http.Request.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
            && string.Equals(referer.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)
            && AccessRules.LocalPath(referer.PathAndQuery) is { } from)
        {
            return from;
        }

        return http.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Components.Endpoints.ComponentTypeMetadata>() is not null
            ? AccessRules.LocalPath(http.Request.Path + http.Request.QueryString)
            : null;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "An out-of-date form was refused: {Path}")]
    private static partial void Refused(ILogger logger, string path);

    /// <summary>A path for the log: no line breaks or other control characters, and not endless.</summary>
    private static string Printable(string? path) => new([.. (path ?? "").Where(c => !char.IsControl(c)).Take(200)]);
}
