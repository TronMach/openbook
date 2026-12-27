using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Companies;
using OpenBook.Domain.Companies;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>
/// A browser test: runs only where a browser Playwright can drive is installed (Microsoft Edge, which Windows has, or
/// Chrome), and never downloads one. <c>OPENBOOK_TEST_BROWSER=0</c> skips them; <c>OPENBOOK_TEST_BROWSER=chrome</c> or
/// <c>msedge</c> picks the browser.
/// </summary>
public sealed class BrowserFactAttribute : FactAttribute
{
    public BrowserFactAttribute()
    {
        if (BrowserApp.Channel is null)
            Skip = "No browser to drive: install Microsoft Edge or Chrome, or unset OPENBOOK_TEST_BROWSER=0.";
    }
}

/// <summary>
/// Browser tests share their apps and browsers, one test at a time: each browser is a heavy process. The accessibility
/// checks use a second app whose company has a year of made-up history (<see cref="DemoBrowserApp"/>).
/// </summary>
[CollectionDefinition(Name)]
public sealed class BrowserGroup : ICollectionFixture<BrowserApp>, ICollectionFixture<DemoBrowserApp>
{
    public const string Name = "Browser";
}

/// <summary>
/// OpenBook served on a real port (Kestrel, a free port on loopback) with a company set up and its owner, plus a
/// headless browser. Each test opens its own context (cookies, storage), signs in through the real page and watches
/// for script errors and failed requests (<see cref="BrowserPage"/>). On PostgreSQL too, like the other web tests.
/// </summary>
public class BrowserApp : IAsyncLifetime
{
    public const string Username = "owner";
    public const string Password = "correct horse battery";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-browser-{Guid.NewGuid():N}");
    private WebTestDatabase? _database;
    private WebApplicationFactory<Program>? _app;
    private IPlaywright? _playwright;
    private IBrowser? _browser;
    private IBrowser? _withCamera;

    /// <summary>The browser to drive, or null when there's none (or browser tests are switched off).</summary>
    public static string? Channel { get; } = FindChannel();

    public string Address { get; private set; } = string.Empty;

    public IServiceProvider Services => _app!.Services;

    public async Task InitializeAsync()
    {
        if (Channel is null)
            return;
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder);
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:BackupDirectory", Path.Combine(_folder, "backups"));
            b.UseSetting("OpenBook:LogDirectory", Path.Combine(_folder, "logs"));
            // A test signs in many times from one address: the sign-in limit is for people, not this.
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
        });
        // A free port each time (UseKestrel(0) falls back to the default 5000), so two runs at once don't collide.
        _app.UseKestrel(k => k.Listen(System.Net.IPAddress.Loopback, 0));
        _app.StartServer();
        Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .First().Replace("[::]", "127.0.0.1", StringComparison.Ordinal).Replace("0.0.0.0", "127.0.0.1", StringComparison.Ordinal).TrimEnd('/');

        await using (var scope = _app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<CompanySetupService>().SetUpAsync(
                new SetUpCompanyCommand("Browser Test Co", Business, "USD", 1, Username, Password));
        await SeedAsync(_app.Services);

        _playwright = await Playwright.CreateAsync();
        _browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Channel = Channel, Headless = true });
    }

    /// <summary>The company's business type.</summary>
    protected virtual BusinessType Business => BusinessType.SingleMemberLlc;

    /// <summary>What the company holds besides its owner, made once the company is set up.</summary>
    protected virtual Task SeedAsync(IServiceProvider services) => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (_withCamera is not null)
            await _withCamera.DisposeAsync();
        if (_browser is not null)
            await _browser.DisposeAsync();
        _playwright?.Dispose();
        if (_app is not null)
            await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (_database is not null)
            await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    /// <summary>A new browser context and page, not signed in. <paramref name="test"/> names what a failure leaves behind.</summary>
    public Task<BrowserPage> OpenAsync([CallerMemberName] string test = "") => OpenAsync(_browser!, test);

    private async Task<BrowserPage> OpenAsync(IBrowser browser, string test)
    {
        var context = await browser.NewContextAsync(new BrowserNewContextOptions
        {
            BaseURL = Address,
            ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
            Locale = "en-US",
        });
        return new BrowserPage(context, await context.NewPageAsync(), test);
    }

    /// <summary>A new page signed in as the owner, through the real sign-in form.</summary>
    public async Task<BrowserPage> SignedInAsync([CallerMemberName] string test = "") => await SignInAsync(await OpenAsync(test));

    /// <summary>A signed-in page in a second browser whose camera, already allowed, plays <paramref name="video"/> (a .y4m) over and over. One test uses it.</summary>
    public async Task<BrowserPage> SignedInWithCameraAsync(string video, [CallerMemberName] string test = "")
    {
        _withCamera ??= await _playwright!.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Channel = Channel, Headless = true,
            Args = ["--use-fake-ui-for-media-stream", "--use-fake-device-for-media-stream", $"--use-file-for-fake-video-capture={video}"],
        });
        return await SignInAsync(await OpenAsync(_withCamera, test));
    }

    private static async Task<BrowserPage> SignInAsync(BrowserPage page)
    {
        // The first request of a run can wait on a cold app and a busy machine (two suites at once): longer than a click.
        await page.Page.GotoAsync("/login", new() { Timeout = 120_000 });
        await page.Page.Locator("#username").FillAsync(Username);
        await page.Page.Locator("#password").FillAsync(Password);
        await page.Page.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await page.Page.WaitForURLAsync(url => !url.Contains("/login", StringComparison.Ordinal), new() { Timeout = 120_000 });
        return page;
    }

    /// <summary>Runs <paramref name="work"/> with the app's services in a scope of its own, like one request.</summary>
    public async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static string? FindChannel()
    {
        var chosen = Environment.GetEnvironmentVariable("OPENBOOK_TEST_BROWSER");
        if (chosen == "0")
            return null;
        if (chosen is "msedge" or "chrome")
            return chosen;
        string[] edge =
        [
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            "/opt/microsoft/msedge/msedge",
            "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
        ];
        string[] chrome =
        [
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
            "/opt/google/chrome/chrome",
            "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
        ];
        return edge.Any(File.Exists) ? "msedge" : chrome.Any(File.Exists) ? "chrome" : null;
    }
}

/// <summary>
/// The browser app with a year of everyday work in its company (<c>make-demo</c>'s generator, at eight invoices a
/// month) and one record of every other kind (<see cref="EveryRecordKind"/>), so lists have rows and every kind of
/// record page has one to open.
/// </summary>
public sealed class DemoBrowserApp : BrowserApp
{
    protected override BusinessType Business => BusinessType.SoleProprietorship;

    /// <summary>Pages for someone not signed in that only a token reaches (an invitation, a customer's portal).</summary>
    public IReadOnlyList<string> TokenPages { get; private set; } = [];

    /// <summary>Signed-in pages no link leads to (<see cref="EveryRecordKind.AddAsync"/>).</summary>
    public IReadOnlyList<string> UnlinkedPages { get; private set; } = [];

    protected override async Task SeedAsync(IServiceProvider services)
    {
        await OpenBook.Web.Cli.DemoCompanyCommand.FillAsync(services, years: 1, perMonth: 8);
        (TokenPages, UnlinkedPages) = await EveryRecordKind.AddAsync(services);
    }
}

/// <summary>
/// A page with what went wrong on it: script errors, console errors and requests that failed or answered 4xx/5xx.
/// <see cref="AssertCleanAsync"/> fails a test that left any. A page closed before a clean check passed (a test that
/// failed on the way) leaves a screenshot, its address, its text and its problems in <c>artifacts/browser-failures</c>,
/// which CI keeps with the test results.
/// </summary>
public sealed class BrowserPage : IAsyncDisposable
{
    private readonly List<string> _problems = [];
    private readonly string _test;

    public BrowserPage(IBrowserContext context, IPage page, string test = "")
    {
        Context = context;
        Page = page;
        _test = test;
        page.Console += (_, message) =>
        {
            if (message.Type == "error")
                Note($"Console error on {page.Url}: {message.Text}");
        };
        page.PageError += (_, error) => Note($"Script error on {page.Url}: {error}");
        page.RequestFailed += (_, request) =>
        {
            // A navigation that replaces a page cancels what the old one was still loading: not a fault.
            if (request.Failure is not ("net::ERR_ABORTED" or "NS_BINDING_ABORTED"))
                Note($"Request failed: {request.Method} {request.Url} ({request.Failure})");
        };
        page.Response += (_, response) =>
        {
            if (response.Status >= 400 && !Expected.Any(e => response.Url.Contains(e, StringComparison.Ordinal)))
                Note($"{response.Status} from {response.Request.Method} {response.Url}");
        };
    }

    public IBrowserContext Context { get; }
    public IPage Page { get; }

    /// <summary>Addresses a test expects to fail (a page it checks says "not found", say).</summary>
    public List<string> Expected { get; } = [];

    public IReadOnlyList<string> Problems
    {
        get
        {
            lock (_problems)
                return [.. _problems];
        }
    }

    /// <summary>The test got to its end: nothing is kept when the page closes.</summary>
    public bool Finished { get; set; }

    public Task AssertCleanAsync()
    {
        var problems = Problems;
        Finished = problems.Count == 0;
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (!Finished)
            await KeepEvidenceAsync();
        await Context.CloseAsync();
    }

    /// <summary>What the page showed when its test stopped; never fails the test any further.</summary>
    private async Task KeepEvidenceAsync()
    {
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenBook.slnx")))
                dir = dir.Parent;
            var name = $"{(_test.Length > 0 ? _test : "page")}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}";
            var folder = Path.Combine(dir?.FullName ?? Path.GetTempPath(), "artifacts", "browser-failures", LedgerDatabase.OnPostgres ? "postgres" : "sqlite", name);
            Directory.CreateDirectory(folder);
            var text = new System.Text.StringBuilder().AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Address: {Page.Url}").AppendLine();
            foreach (var problem in Problems)
                text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Problem: {problem}");
            try
            {
                text.AppendLine().AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"Focused: {await Page.EvaluateAsync<string>("() => { const e = document.activeElement; return e ? `${e.tagName} ${e.getAttribute('aria-label') ?? e.id ?? ''}` : 'nothing'; }")}");
                text.AppendLine().AppendLine(await Page.Locator("body").AriaSnapshotAsync(new() { Timeout = 5000 }));
            }
            catch (PlaywrightException ex)
            {
                text.AppendLine(System.Globalization.CultureInfo.InvariantCulture, $"(no page text: {ex.Message})");
            }

            await File.WriteAllTextAsync(Path.Combine(folder, "page.txt"), text.ToString());
            await Page.ScreenshotAsync(new() { Path = Path.Combine(folder, "page.png"), FullPage = true, Timeout = 5000 });
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            // Evidence is a help, not a test: a page already gone leaves what it could.
        }
    }

    private void Note(string problem)
    {
        lock (_problems)
            _problems.Add(problem);
    }
}
