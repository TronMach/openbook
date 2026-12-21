using System.Text;
using OpenBook.Web.Help;
using OpenBook.Web.Hosting;

namespace OpenBook.Web.Endpoints;

/// <summary>
/// Help's own endpoints and the home page's logo (2026-12-21): Send feedback's hand-over to GitHub, and the Use with an AI
/// files. None of them changes anything; the guide files hold no data from the books.
/// </summary>
public static class HelpEndpoints
{
    public static IEndpointRouteBuilder MapHelpEndpoints(this IEndpointRouteBuilder app)
    {
        // Builds GitHub's new-issue address from the feedback form and goes there. OpenBook sends nothing: the person
        // reads the issue on GitHub and submits it with their own account. Always the one repository, never an address
        // from the request.
        app.MapGet("/help/feedback/send", (HttpContext http, Installation install) =>
        {
            var query = http.Request.Query;
            if (query["how"] == "file")
            {
                // No GitHub account: the same words as a text file, to send by email or any other way.
                var text = Feedback.AsText(Feedback.Parse(query["kind"]), query["title"], query["text"], query["page"], UpdateService.CurrentVersion, install.Kind);
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8", Feedback.FileName);
            }

            var url = Feedback.IssueUrl(Feedback.Parse(query["kind"]), query["title"], query["text"], query["page"], UpdateService.CurrentVersion, install.Kind);
            return Results.Redirect(url);
        }).RequireAuthorization();

        // The guide for AI assistants: written now, for this person (only the pages they can open).
        app.MapGet("/help/ai-guide.md", async (HttpContext http, AiGuide guide) =>
        {
            var text = await guide.WriteAsync(http.User, http.RequestAborted);
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetBytes(text), "text/markdown; charset=utf-8", AiGuide.FileName);
        }).RequireAuthorization();

        // The whole user guide in one file.
        app.MapGet("/help/user-guide.md", (HttpContext http, AiGuide guide) =>
        {
            if (guide.WriteFullGuide() is not { } text)
                return Results.NotFound();
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(Encoding.UTF8.GetBytes(text), "text/markdown; charset=utf-8", AiGuide.FullGuideFileName);
        }).RequireAuthorization();
        // The logo of the company's usual form design, for the home page (PNG or JPEG only, as designs keep them).
        app.MapGet("/home/logo", async (HttpContext http, OpenBook.Application.Forms.FormDesignService designs, CancellationToken ct) =>
        {
            var design = await designs.DefaultAsync(ct);
            if (design.Logo is not { Length: > 0 } logo || design.LogoContentType is not ("image/png" or "image/jpeg"))
                return Results.NotFound();
            http.Response.Headers.CacheControl = "private, max-age=300";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(logo, design.LogoContentType);
        }).RequireAuthorization();
        return app;
    }
}
