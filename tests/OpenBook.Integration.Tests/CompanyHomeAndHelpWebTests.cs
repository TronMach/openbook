using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Forms;
using OpenBook.Application.Sales;
using OpenBook.Domain.Email;
using OpenBook.Domain.Sales;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Help;
using OpenBook.Web.Hosting;

namespace OpenBook.Integration.Tests;

// 2026-12-21: Home as the company's own page, Help > Send feedback, Help > Use with an AI, and the communications center.
public sealed partial class SimpleViewWebTests
{
    // A one-pixel PNG, for the company's logo.
    private static readonly byte[] Pixel = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");

    [Fact]
    public async Task Home_is_the_company_page_with_its_settings_at_a_glance_and_help()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));

        var home = await browser.GetStringAsync("/");
        Assert.Contains("<h1>Corner Shop</h1>", home, StringComparison.Ordinal);
        Assert.Contains("Your company", home, StringComparison.Ordinal);
        // The broad settings, as the Settings page states them, each opening its page.
        Assert.Contains("<a href=\"/sales-tax\">Sales tax</a>", home, StringComparison.Ordinal);
        Assert.Contains("Not set up: no sales tax is charged", home, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/settings/users\">", home, StringComparison.Ordinal);
        Assert.Contains("people can sign in", home, StringComparison.Ordinal);
        Assert.Contains("<a href=\"/backup\">", home, StringComparison.Ordinal);
        // Help and guide: the guide, the AI file and feedback.
        Assert.Contains("Help and guide", home, StringComparison.Ordinal);
        Assert.Contains("href=\"/help/ai-guide\"", home, StringComparison.Ordinal);
        Assert.Contains("href=\"/help/feedback?from=/\"", home, StringComparison.Ordinal);
        // Getting started stays on Home until it's done; afterwards Help and guide keeps its chapter.
        Assert.Contains("Getting started", home, StringComparison.Ordinal);
        Assert.Contains("href=\"/help/01-getting-started\"", home, StringComparison.Ordinal);
        // One company per server here, so nothing to switch to.
        Assert.DoesNotContain("Switch company", home, StringComparison.Ordinal);

        // No logo yet; once the usual design has one, Home shows it.
        Assert.DoesNotContain("src=\"/home/logo", home, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await browser.GetAsync("/home/logo")).StatusCode);
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var designs = scope.ServiceProvider.GetRequiredService<FormDesignService>();
            await designs.SetLogoAsync((await designs.DefaultAsync()).Id, Pixel);
        }

        static string LogoIn(string page) => Regex.Match(page, "src=\"(/home/logo[^\"]*)\"").Groups[1].Value;
        var first = LogoIn(await browser.GetStringAsync("/"));
        Assert.StartsWith("/home/logo?v=", first, StringComparison.Ordinal);
        var logo = await browser.GetAsync(first);
        Assert.Equal(HttpStatusCode.OK, logo.StatusCode);
        Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Pixel, await logo.Content.ReadAsByteArrayAsync());

        // Another picture has another address, so the browser doesn't show the one it kept (another company's, say).
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var designs = scope.ServiceProvider.GetRequiredService<FormDesignService>();
            await designs.SetLogoAsync((await designs.DefaultAsync()).Id, [.. Pixel, 0]);
        }

        Assert.NotEqual(first, LogoIn(await browser.GetStringAsync("/")));

        // Signed out, the logo isn't served.
        var stranger = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.NotEqual(HttpStatusCode.OK, (await stranger.GetAsync("/home/logo")).StatusCode);
    }

    [Fact]
    public async Task Send_feedback_fills_in_a_GitHub_issue_and_sends_nothing_itself()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));
        var id = Guid.NewGuid();

        // Help leads to it from every page, naming the page; a record's id and the query are left out.
        Assert.Contains("href=\"/help/feedback?from=%2Fsales\"", await browser.GetStringAsync("/sales"), StringComparison.Ordinal);
        var page = await browser.GetStringAsync($"/help/feedback?from=/sales/invoices/{id}?tab=lines");
        Assert.Contains("Nothing is too small", page, StringComparison.Ordinal);
        Assert.Contains("id=\"feedback-page\" name=\"page\" value=\"/sales/invoices/{id}\"", page, StringComparison.Ordinal);

        // The form goes to GitHub's new-issue page for OpenBook, with the issue form for its kind and its fields filled in.
        async Task<HttpResponseMessage> SendAsync(HttpClient from, params (string Name, string Value)[] fields) => await from.PostAsync("/help/feedback/send",
            new FormUrlEncodedContent(fields.ToDictionary(f => f.Name, f => f.Value).Append(new("__RequestVerificationToken", TokenIn(page)))));
        async Task<string> OpenedAsync(params (string Name, string Value)[] fields)
        {
            var sent = await SendAsync(browser, fields);
            Assert.Equal(HttpStatusCode.Redirect, sent.StatusCode);
            return sent.Headers.Location!.OriginalString;
        }

        var to = await OpenedAsync(("kind", "screen"), ("title", "Save is hard to find"), ("text", "On a new bill I scroll to Save"), ("page", "/purchases/bills/new"));
        Assert.StartsWith("https://github.com/TronMach/openbook/issues/new?template=screen_or_wording.yml&", to, StringComparison.Ordinal);
        Assert.Contains("title=Save%20is%20hard%20to%20find", to, StringComparison.Ordinal);
        Assert.Contains("what=On%20a%20new%20bill%20I%20scroll%20to%20Save", to, StringComparison.Ordinal);
        Assert.Contains("page=%2Fpurchases%2Fbills%2Fnew", to, StringComparison.Ordinal);
        Assert.Contains("version=" + Uri.EscapeDataString(UpdateService.CurrentVersion), to, StringComparison.Ordinal);

        var bug = await OpenedAsync(("kind", "bug"), ("text", "It broke"));
        Assert.StartsWith("https://github.com/TronMach/openbook/issues/new?template=bug_report.yml&", bug, StringComparison.Ordinal);
        Assert.Contains("install=" + Uri.EscapeDataString("OpenBook Server (Docker)"), bug, StringComparison.Ordinal);
        // Anything else is an idea; the address is always OpenBook's own repository, whatever is sent.
        var idea = await OpenedAsync(("kind", "https://evil.example"), ("page", "//evil.example/x"));
        Assert.StartsWith("https://github.com/TronMach/openbook/issues/new?template=feature_request.yml&", idea, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", idea, StringComparison.Ordinal);

        // As long as the form allows, in an alphabet an address spells out: GitHub's is cut to fit, the file has it all.
        var letters = new string('ж', Feedback.MaxText);
        var cut = Uri.UnescapeDataString(await OpenedAsync(("kind", "idea"), ("text", letters)));
        Assert.Contains("ж" + Feedback.CutNote, cut, StringComparison.Ordinal);
        var file = await SendAsync(browser, ("kind", "idea"), ("text", letters), ("how", "file"));
        Assert.Contains(letters, await file.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        // Signed out, there's no form.
        var stranger = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var signedOut = await SendAsync(stranger, ("kind", "bug"));
        Assert.DoesNotContain("github.com", signedOut.Headers.Location?.OriginalString ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Feedback_keeps_only_the_page_path_and_every_issue_form_has_the_fields_it_fills()
    {
        Assert.Equal("/customers/{id}", Feedback.PagePath($"/customers/{Guid.NewGuid()}?q=rosa#notes"));
        Assert.Equal("/sales/invoices/{id}/edit", Feedback.PagePath("/sales/invoices/1043/edit"));
        Assert.Equal("", Feedback.PagePath("//evil.example/x"));
        Assert.Equal("", Feedback.PagePath("https://evil.example/x"));
        Assert.Equal("", Feedback.PagePath("/\\evil"));
        Assert.Equal(FeedbackKind.Idea, Feedback.Parse("anything"));
        Assert.Equal(FeedbackKind.Screen, Feedback.Parse("Screen"));
        Assert.True(Feedback.IssueUrl(FeedbackKind.Idea, new string('a', 900), new string('b', 9000), null, "1.0.0", InstallKind.Server).Length <= Feedback.MaxAddress);
        // Cut between whole characters, whatever they take in an address.
        var pictures = Feedback.IssueUrl(FeedbackKind.Bug, "語", string.Concat(Enumerable.Repeat("🚚語", 900)), "/sales", "1.0.0", InstallKind.Server);
        Assert.InRange(pictures.Length, Feedback.MaxAddress - 40, Feedback.MaxAddress);
        Assert.DoesNotContain("%EF%BF%BD", pictures, StringComparison.Ordinal);

        // GitHub fills in a form's field only by its id: each one Send feedback fills must be in the repository's form.
        var templates = Path.Combine(RepositoryRoot(), ".github", "ISSUE_TEMPLATE");
        foreach (var kind in Enum.GetValues<FeedbackKind>())
        {
            var url = Feedback.IssueUrl(kind, "t", "x", "/sales", "1.0.0", InstallKind.Desktop);
            var form = File.ReadAllText(Path.Combine(templates, Feedback.Template(kind)));
            foreach (var field in new Uri(url).Query.TrimStart('?').Split('&').Select(f => f.Split('=')[0]).Where(f => f is not ("template" or "title")))
                Assert.Contains($"id: {field}", form, StringComparison.Ordinal);
            if (kind == FeedbackKind.Bug)
            {
                foreach (var install in Enum.GetValues<InstallKind>())
                    Assert.Contains($"- {Feedback.InstallName(install)}", form, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task The_AI_guide_maps_every_page_and_job_and_holds_nothing_from_the_books()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));
        await using (var scope = _app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Rosa Delgado"));

        var page = await browser.GetStringAsync("/help/ai-guide");
        Assert.Contains("Claude, Gemini or ChatGPT", page, StringComparison.Ordinal);
        Assert.Contains("href=\"/help/ai-guide.md\"", page, StringComparison.Ordinal);

        var file = await browser.GetAsync("/help/ai-guide.md");
        Assert.Equal(HttpStatusCode.OK, file.StatusCode);
        Assert.Equal("text/markdown", file.Content.Headers.ContentType?.MediaType);
        Assert.Equal(AiGuide.FileName, file.Content.Headers.ContentDisposition?.FileNameStar ?? file.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var guide = await file.Content.ReadAsStringAsync();
        Assert.StartsWith("# OpenBook: a guide for AI assistants", guide, StringComparison.Ordinal);
        Assert.Contains($"- Version: {UpdateService.CurrentVersion}", guide, StringComparison.Ordinal);
        Assert.Contains("## Common jobs", guide, StringComparison.Ordinal);
        Assert.Contains("### Send an invoice", guide, StringComparison.Ordinal);
        Assert.Contains("Open Sales > New invoice (`/sales/invoices/new`).", guide, StringComparison.Ordinal);
        Assert.Contains("Settings > Communications center (`/settings/communications`)", guide, StringComparison.Ordinal);
        Assert.Contains("## Every page, by area", guide, StringComparison.Ordinal);
        Assert.Contains("`/customers/center`", guide, StringComparison.Ordinal);
        Assert.Contains("## Reports", guide, StringComparison.Ordinal);
        Assert.Contains("(`/reports/profit-and-loss`)", guide, StringComparison.Ordinal);
        Assert.Contains("## Settings", guide, StringComparison.Ordinal);
        Assert.Contains("## Keyboard shortcuts", guide, StringComparison.Ordinal);
        // Payroll isn't on in this company, so its job is left out.
        Assert.DoesNotContain("### Run payroll", guide, StringComparison.Ordinal);
        // Nothing from the books, not even the company's name.
        Assert.DoesNotContain("Rosa Delgado", guide, StringComparison.Ordinal);
        Assert.DoesNotContain("Corner Shop", guide, StringComparison.Ordinal);

        // Every job starts on a page of the app, and every chapter it names is in the guide.
        var help = _app.Services.GetRequiredService<HelpGuide>();
        foreach (var job in AiGuide.Jobs)
        {
            Assert.NotEqual(HttpStatusCode.NotFound, (await browser.GetAsync(job.Path)).StatusCode);
            if (help.IsInstalled)
                Assert.NotNull(help.Find(job.Chapter));
        }

        // The whole user guide in one file, one title, its chapters' own titles a level down.
        if (help.IsInstalled)
        {
            var whole = await browser.GetStringAsync("/help/user-guide.md");
            Assert.StartsWith("# The OpenBook user guide", whole, StringComparison.Ordinal);
            Assert.Single(whole.Split('\n'), l => l.StartsWith("# ", StringComparison.Ordinal));
            Assert.Contains("## " + help.Chapters[0].Title, whole, StringComparison.Ordinal);
        }

        // Signed out, neither file is given.
        var stranger = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        Assert.NotEqual(HttpStatusCode.OK, (await stranger.GetAsync("/help/ai-guide.md")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await stranger.GetAsync("/help/user-guide.md")).StatusCode);

        // Go to anything finds both Help pages.
        using var found = JsonDocument.Parse(await browser.GetStringAsync("/go/find?q=feedback"));
        Assert.Contains(found.RootElement.GetProperty("places").EnumerateArray(), p => p.GetProperty("href").GetString() == "/help/feedback");
        using var ai = JsonDocument.Parse(await browser.GetStringAsync("/go/find?q=chatgpt"));
        Assert.Contains(ai.RootElement.GetProperty("places").EnumerateArray(), p => p.GetProperty("href").GetString() == "/help/ai-guide");
    }

    [Fact]
    public async Task The_communications_center_gathers_how_messages_go_look_and_read_and_what_went()
    {
        var browser = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        await SetUp(browser, ("Input.DefaultViewMode", "Full"));

        var center = await browser.GetStringAsync("/settings/communications");
        Assert.Contains("<h1>Communications center</h1>", center, StringComparison.Ordinal);
        foreach (var href in new[] { "/settings/email", "/settings/forms", "/settings/email-templates", "/settings/texts", "/sales/collections/settings" })
            Assert.Contains($"href=\"{href}\"", center, StringComparison.Ordinal);
        Assert.Contains("Off: nothing can be emailed yet", center, StringComparison.Ordinal);
        Assert.Contains("What each email says", center, StringComparison.Ordinal);
        Assert.Contains("Nothing has been emailed or texted from OpenBook yet.", center, StringComparison.Ordinal);

        // What went out, newest first, emails and texts together, each leading to what it was about.
        Guid customerId;
        await using (var scope = _app.Services.CreateAsyncScope())
        {
            customerId = (await scope.ServiceProvider.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails("Rosa Delgado"))).Id;
            var db = scope.ServiceProvider.GetRequiredService<OpenBookDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.SentEmails.Add(SentEmail.Create(EmailKind.Statement, "customer", customerId, now.AddMinutes(-10), "owner", "rosa@example.test", null, null,
                "Your statement from Corner Shop", "Hello", null, null, null));
            db.SentTexts.Add(SentText.Create(EmailKind.Invoice, "customer", customerId, now.AddMinutes(-5), "owner", "+15555550123", "Your invoice is ready: (link)", null, null));
            await db.SaveChangesAsync();
        }

        center = await browser.GetStringAsync("/settings/communications");
        Assert.Contains("Your statement from Corner Shop", center, StringComparison.Ordinal);
        Assert.Contains("rosa@example.test", center, StringComparison.Ordinal);
        Assert.Contains("15555550123", center, StringComparison.Ordinal);
        Assert.True(center.IndexOf("15555550123", StringComparison.Ordinal) < center.IndexOf("rosa@example.test", StringComparison.Ordinal));
        Assert.Contains($"/customers/{customerId}", center, StringComparison.Ordinal);

        // Settings lists it, and the pages it gathers lead back to it.
        Assert.Contains("href=\"/settings/communications\"", await browser.GetStringAsync("/settings"), StringComparison.Ordinal);
        foreach (var href in new[] { "/settings/email", "/settings/forms", "/settings/email-templates", "/settings/texts" })
            Assert.Contains("href=\"/settings/communications\"", await browser.GetStringAsync(href), StringComparison.Ordinal);

        await using (var scope = _app.Services.CreateAsyncScope())
        {
            var recent = await scope.ServiceProvider.GetRequiredService<EmailService>().RecentAsync(1, (_, _) => Task.FromResult(true));
            Assert.True(Assert.Single(recent).IsText);
        }
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "OpenBook.slnx")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("The repository wasn't found above the tests.");
    }
}
