using Microsoft.AspNetCore.Http.Features;
using OpenBook.Api;
using OpenBook.Application;
using OpenBook.Infrastructure;
using OpenBook.Web.Cli;
using OpenBook.Web.Components;
using OpenBook.Web.Endpoints;
using OpenBook.Web.Security;

// Container health checks: answer before building anything.
if (args is [HealthCheckCommand.Name, ..])
    return await HealthCheckCommand.RunAsync(args);

// Measuring how a shared Google Drive folder behaves between two computers (the Drive check-out plan, M0): no app needed.
if (args is [ShareProbeCommand.Name, ..])
    return await ShareProbeCommand.RunAsync(args);

// What the Windows installer runs (administrators only): they set up the service rather than use the app.
if (args is [WindowsServerCommands.Install or WindowsServerCommands.Remove or WindowsServerCommands.Stop, ..])
    return await WindowsServerCommands.RunAsync(args);

// What the setup helper for reaching Server for Windows from outside runs (administrators only, L23).
if (OutsideCommands.Handles(args))
    return await OutsideCommands.RunAsync(args);

var isResetPassword = args is [ResetPasswordCommand.Name, ..];
var isRestoreBackup = args is [RestoreBackupCommand.Name, ..];
var isMakeDemo = args is [DemoCompanyCommand.Name, ..];
var encryptionCommand = args is [EncryptionCommands.Encrypt or EncryptionCommands.Decrypt, ..] ? args[0] : null;
var isMoveToPostgres = args is [MoveToPostgresCommand.Name, ..];
var isVerifyAudit = args is [VerifyAuditCommand.Name, ..];
var isRekeyDatabase = args is [RekeyCommands.Database, ..];
var isRekeySecrets = args is [RekeyCommands.Secrets, ..];
var isBringDesktop = args is [BringDesktopCommand.Name, ..];
// Commands that use the app's services and then end, without serving pages.
var isConsoleCommand = isResetPassword || isRestoreBackup || isMakeDemo || isVerifyAudit || isRekeySecrets || isBringDesktop;

// "--safe-mode" starts without add-ins (for one that stops OpenBook starting); it isn't a configuration key.
var safeModeArgument = args.Contains("--safe-mode", StringComparer.OrdinalIgnoreCase);
var isWindowsService = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService();
// "--company <name>" (Desktop and Server for Windows, L19): the company a command is for, rather than the one open.
var companyArgument = OpenBook.Web.Hosting.CompanyRun.TakeCompanyArgument(ref args);
var servesBooks = !isConsoleCommand && encryptionCommand is null && !isMoveToPostgres && !isRekeyDatabase;

// A Windows service reports in to Windows once, then opens one company after another as people switch (CompanyRun).
if (servesBooks && isWindowsService)
    return await OpenBook.Web.Hosting.CompanyRun.AsWindowsServiceAsync(args, ServeAsync);
return await ServeAsync(CancellationToken.None);

// Opens the install's company (or the one a command is for), serves it until it stops, and when someone opened another
// company meanwhile (CompanySwitch), closes it and opens that one in the same process, at the same address.
async Task<int> ServeAsync(CancellationToken stopping)
{
    OpenBook.Web.Hosting.CompanySwitch? companies = null;
    OpenBook.Web.Hosting.CompanyEntry? opening = null;
    OpenBook.Web.Hosting.CompanyEntry? previous = null;
    string? problem = null;
    FileStream? folderLock = null;
    int? keptPort = null;
    var first = true;
    try
    {
        while (true)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = args.Where(a => !string.Equals(a, "--safe-mode", StringComparison.OrdinalIgnoreCase)
                    && !ResetPasswordCommand.IsFlag(a)).ToArray(),
                // A service starts in the system folder; the app's own is where its pages' files are.
                ContentRootPath = isWindowsService ? AppContext.BaseDirectory : null,
            });
            if (isConsoleCommand || encryptionCommand is not null || isMoveToPostgres || isRekeyDatabase)
                builder.Logging.ClearProviders();

            // Desktop, Server or Windows Server (L13). Desktop and Windows Server decide the company file and folders themselves and
            // ignore those settings.
            var installation = OpenBook.Web.Hosting.Installation.Read(builder.Configuration);
            if (OpenBook.Web.Hosting.WindowsServerHost.NoAccess(installation) is { } noAccess)
            {
                await Console.Error.WriteLineAsync(noAccess);
                return 1;
            }

            OpenBook.Web.Hosting.WindowsServerHost.AddSettings(builder.Configuration, installation);

            // Several companies (Desktop and Server for Windows, L19): the one open last, the one switched to, or the one a
            // command names, each in a folder of its own.
            if (installation.KeepsCompanies)
            {
                if (companies is null)
                {
                    try
                    {
                        companies = new OpenBook.Web.Hosting.CompanySwitch(OpenBook.Web.Hosting.CompanyList.Load(installation.DataFolder!));
                    }
                    catch (InvalidOperationException ex)
                    {
                        await Console.Error.WriteLineAsync(ex.Message);
                        return 1;
                    }
                }

                opening ??= companyArgument is null ? companies.Companies!.Open : companies.Companies!.Find(companyArgument);
                if (opening is null)
                {
                    await Console.Error.WriteLineAsync(OpenBook.Web.Hosting.CompanyRun.NoSuchCompany(companyArgument!, companies.Companies!));
                    return 1;
                }

                installation = installation.ForCompany(companies.Companies!.FolderOf(opening));
                if (keptPort is { } port)
                    installation = installation.OnPort(port);
                Directory.CreateDirectory(installation.CompanyFolder!);
            }
            else if (companyArgument is not null)
            {
                await Console.Error.WriteLineAsync("--company is for OpenBook Desktop and Server for Windows, which keep several companies. Here, the connection string says which company.");
                return 1;
            }

            companies ??= new OpenBook.Web.Hosting.CompanySwitch(null);
            var connectionString = installation.CompanyFile is { } companyFile
                ? $"Data Source={companyFile}"
                : builder.Configuration.GetConnectionString("OpenBook") ?? "Data Source=openbook.db";
            var backupDirectory = installation.BackupFolder ?? builder.Configuration["OpenBook:BackupDirectory"];
            if (installation.DataFolder is not null)
                Directory.CreateDirectory(installation.DataFolder);

            // These move or rewrite the company file, so they need it to themselves.
            if ((isRestoreBackup || isRekeySecrets || isBringDesktop || isRekeyDatabase || isMoveToPostgres || encryptionCommand is not null)
                && installation.IsWindowsServer && OpenBook.Web.Hosting.WindowsServerHost.IsRunning(installation))
            {
                await Console.Error.WriteLineAsync(WindowsServerCommands.StopFirst);
                return 1;
            }

            // Before anything opens the file: the conversion needs it to be closed.
            if (encryptionCommand is not null)
                return await EncryptionCommands.RunAsync(builder.Configuration, installation, connectionString, encryptionCommand);
            if (isMoveToPostgres)
                return await MoveToPostgresCommand.RunAsync(builder.Configuration, installation, connectionString, args);
            if (isRekeyDatabase)
                return await RekeyCommands.RekeyDatabaseAsync(builder.Configuration, installation, connectionString);

            // A server never serves the books with the sample database password from docker-compose.yml.
            if (!isConsoleCommand && !installation.IsDesktop
                && OpenBook.Web.Hosting.SamplePasswords.Refusal(connectionString) is { } samplePassword)
            {
                await Console.Error.WriteLineAsync(samplePassword);
                return 1;
            }

            // Keys it can't read (put back from a backup as another user) would fail every sign-in while the server looks healthy.
            if (!isConsoleCommand
                && OpenBook.Web.Hosting.KeyFolderCheck.Refusal(installation.KeysFolder ?? builder.Configuration["OpenBook:DataProtectionKeys"]) is { } unreadableKeys)
            {
                await Console.Error.WriteLineAsync(unreadableKeys);
                return 1;
            }

            // A desktop copy already running for this install: open its page instead of starting another.
            if (!isConsoleCommand && installation.IsDesktop)
            {
                if (first && await OpenBook.Web.Hosting.DesktopHost.HandOverAsync(installation))
                    return 0;
                OpenBook.Web.Hosting.DesktopHost.Listen(builder, installation);
            }

            // OpenBook Server for Windows: one copy for its folder, reachable from the office network. The lock is kept while
            // one company after another opens.
            if (!isConsoleCommand && installation.IsWindowsServer)
            {
                if (folderLock is null)
                {
                    folderLock = OpenBook.Web.Hosting.WindowsServerHost.TakeLock(installation, out var whyNot);
                    if (folderLock is null)
                    {
                        await Console.Error.WriteLineAsync(whyNot);
                        return 1;
                    }
                }

                OpenBook.Web.Hosting.WindowsServerHost.Listen(builder);
                if (isWindowsService)
                {
                    // Backups being made and files being uploaded pass through the service's own folder, not one others may read.
                    var temp = Directory.CreateDirectory(Path.Combine(installation.DataFolder!, "temp")).FullName;
                    Environment.SetEnvironmentVariable("TEMP", temp);
                    Environment.SetEnvironmentVariable("TMP", temp);
                    // The service's own host (CompanyRun) answers Windows; this company only stops when told to.
                    builder.Services.AddSingleton<IHostLifetime, OpenBook.Web.Hosting.CompanyRun.QuietLifetime>();
                    // Into Windows' event log, as the service's own host does.
                    if (OperatingSystem.IsWindows())
                    {
                        var source = builder.Environment.ApplicationName;
                        builder.Logging.AddEventLog(o =>
                        {
                            if (OperatingSystem.IsWindows())
                                o.SourceName = source;
                        });
                    }
                }
            }

            // The port for customers' links and payment webhooks, beside the ordinary one (PublicPort).
            if (!isConsoleCommand && !installation.IsDesktop && !installation.IsWindowsServer)
                OpenBook.Web.Security.PublicPort.Listen(builder);

            // Responses don't name the web server, and browsers that have seen HTTPS keep to it for a year (sent only over HTTPS,
            // never to localhost; UseHsts below, outside development).
            builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);
            builder.Services.AddHsts(o => o.MaxAge = TimeSpan.FromDays(365));

            // Add services to the container.
            builder.Services.AddLocalization(o => o.ResourcesPath = "Resources");
            // A static form's list may be long: the batch change of products and services posts every ticked item (1,024 by default).
            builder.Services.AddRazorComponents(o => o.MaxFormMappingCollectionSize = OpenBook.Application.Inventory.ItemBatchService.MaxItems)
                .AddInteractiveServerComponents();

            // The log goes to files beside the company file (or the backups folder), and the System page shows recent problems.
            if (!isConsoleCommand)
            {
                var logFolder = OpenBook.Web.Diagnostics.LogFolder.For(
                    installation.LogFolder ?? builder.Configuration["OpenBook:LogDirectory"], backupDirectory, connectionString, builder.Environment.ContentRootPath);
                // Made by the container, so it's disposed (and the file closed) when the app stops.
                builder.Services.AddSingleton(_ => new OpenBook.Web.Diagnostics.FileLoggerProvider(logFolder));
                builder.Services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<OpenBook.Web.Diagnostics.FileLoggerProvider>());
                builder.Logging.AddFilter<OpenBook.Web.Diagnostics.FileLoggerProvider>("Microsoft", LogLevel.Warning);
                builder.Logging.AddFilter<OpenBook.Web.Diagnostics.FileLoggerProvider>("System", LogLevel.Warning);
            }

            builder.Services.AddSingleton(installation);
            builder.Services.AddSingleton(companies);
            builder.Services.AddSingleton<OpenBook.Web.Hosting.DesktopQuit>();
            builder.Services.AddSingleton<OpenBook.Web.Hosting.CloudFolders>();
            builder.Services.AddSingleton<OpenBook.Web.Hosting.DesktopPasswordReset>();
            if (installation.IsDesktop)
            {
                builder.Services.AddHostedService<OpenBook.Web.Hosting.DesktopControlService>();
                OpenBook.Web.Hosting.DesktopHost.RestrictHosts(builder.Services);
            }

            builder.Services.AddSingleton<SetupCode>();
            builder.Services.AddSingleton<OpenBook.Web.Hosting.IInstallerLauncher, OpenBook.Web.Hosting.ProcessInstallerLauncher>();
            builder.Services.AddSingleton(OpenBook.Web.Hosting.UpdateTrust.BuiltIn);
            builder.Services.AddSingleton<OpenBook.Web.Hosting.UpdateService>();
            builder.Services.AddHostedService<OpenBook.Web.Hosting.UpdateCheckService>();
            builder.Services.AddHttpClient(OpenBook.Web.Hosting.UpdateService.HttpClientName, c =>
            {
                // An installer is large; the feed is small and answers quickly.
                c.Timeout = TimeSpan.FromMinutes(15);
                c.DefaultRequestHeaders.UserAgent.ParseAdd($"OpenBook/{OpenBook.Web.Hosting.UpdateService.CurrentVersion}");
            });
            // The connection check opens the address in customers' links, which is typed in: public addresses only, unless allowed.
            builder.Services.AddSingleton<OpenBook.Web.Hosting.ConnectionCheck>();
            builder.Services.AddHttpClient(OpenBook.Web.Hosting.ConnectionCheck.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
                .ConfigurePrimaryHttpMessageHandler(sp => OpenBook.Infrastructure.Net.PublicNetwork.Handler(sp.GetRequiredService<OpenBook.Infrastructure.Net.OutboundPolicy>()));
            builder.Services.AddHttpClient(OpenBook.Web.Hosting.ConnectionCheck.TailnetClientName, c => c.Timeout = TimeSpan.FromSeconds(15))
                .ConfigurePrimaryHttpMessageHandler(sp => OpenBook.Infrastructure.Net.PublicNetwork.TailnetHandler(sp.GetRequiredService<OpenBook.Infrastructure.Net.OutboundPolicy>()));
            builder.Services.AddSingleton<OpenBook.Web.Diagnostics.AdminAlerts>();
            if (!isConsoleCommand)
                builder.Services.AddHostedService<OpenBook.Web.Diagnostics.AdminAlertSender>();
            // Traces and metrics, only when an OTLP endpoint is given.
            OpenBook.Web.Diagnostics.Telemetry.AddOpenBookTelemetry(builder.Services, builder.Configuration);
            builder.Services.AddSingleton<OpenBook.Web.Diagnostics.JobStatus>();
            builder.Services.AddSingleton<OpenBook.Web.Diagnostics.BooksCheckStatus>();
            builder.Services.AddSingleton(OpenBook.Web.Help.HelpGuide.ForApp());
            // Images are read only when Tesseract is installed and its path given; PDFs and text are read either way.
            builder.Services.AddSingleton<OpenBook.Application.Purchases.IReceiptTextExtractor>(
                new OpenBook.Infrastructure.Payments.ReceiptTextExtractor(builder.Configuration["OpenBook:Ocr:TesseractPath"]));
            builder.Services.AddSingleton<OpenBook.Application.Settlements.IStatementPages>(new OpenBook.Infrastructure.Documents.StatementPages(builder.Configuration["OpenBook:Ocr:TesseractPath"]));
            // Checks read on this server (L21 K6): the printed parts with Tesseract, the MICR line only with E-13B trained data, which OpenBook doesn't ship.
            builder.Services.AddSingleton<OpenBook.Application.Documents.ICheckTextReader>(new OpenBook.Infrastructure.Documents.CheckTextReader(
                builder.Configuration["OpenBook:Ocr:TesseractPath"], builder.Configuration["OpenBook:Ocr:MicrTrainedData"]));
            // Webhooks and bank connections go to addresses people type in: private networks only when allowed.
            builder.Services.AddSingleton(new OpenBook.Infrastructure.Net.OutboundPolicy(builder.Configuration.GetValue<bool>("OpenBook:Outbound:AllowPrivateNetworks")));
            // Add-ins load before the services that use them (the report catalog, the importer).
            builder.Services.AddSingleton(OpenBook.Web.Plugins.PluginLoader.Load(
                Path.GetFullPath(installation.PluginsFolder ?? builder.Configuration["OpenBook:Plugins:Path"] ?? "plugins"),
                safeModeArgument || builder.Configuration.GetValue<bool>("OpenBook:Plugins:SafeMode")));
            // The IRS's 94x schema package for checking e-file data (L10 P8): OpenBook:IrsSchemas, else "IRS schemas" in the data folder.
            builder.Services.AddSingleton<OpenBook.Application.Payroll.IIrsSchemas>(new OpenBook.Infrastructure.Forms.IrsSchemaFolder(
                builder.Configuration["OpenBook:IrsSchemas"] ?? (installation.DataFolder is { } dataFolder ? Path.Combine(dataFolder, "IRS schemas") : "irs-schemas")));
            builder.Services
                .AddOpenBookApplication()
                .AddOpenBookInfrastructure(
                    connectionString,
                    backupDirectory,
                    builder.Configuration["OpenBook:EncryptionKey"],
                    installation.CompanyFile is not null ? DatabaseProvider.Sqlite : DatabaseProviders.Parse(builder.Configuration["OpenBook:Database"], connectionString),
                    installation.RestoreHint(companies.Companies is { All.Count: > 1 } ? opening?.Id : null))
                .AddOpenBookApi()
                .AddOpenBookWebSecurity(installation.KeysFolder ?? builder.Configuration["OpenBook:DataProtectionKeys"]);
            builder.Services.AddOpenBookRateLimits(builder.Configuration);
            builder.Services.AddOpenBookTrustedProxies(builder.Configuration);
            builder.Services.Configure<FormOptions>(o =>
            {
                o.MultipartBodyLengthLimit = AccountEndpoints.MaxBackupUploadBytes;
                // Grids post a field per cell: budgets, counts, reorder lists. The default of 1,024 stops them at a few hundred rows.
                o.ValueCountLimit = 100_000;
            });
            builder.Services.AddScoped<OpenBook.Web.Components.LineFieldCache>();
            builder.Services.AddScoped<OpenBook.Web.Components.RenderTurn>();
            builder.Services.AddScoped<OpenBook.Web.Components.SettingsCatalog>();
            builder.Services.AddScoped<OpenBook.Web.Components.GoToAnything.GoToFinder>();
            builder.Services.AddScoped<OpenBook.Web.Help.AiGuide>();

            var app = builder.Build();
            app.UseOpenBookTrustedProxies();

            if (isResetPassword)
                return await ResetPasswordCommand.RunAsync(app.Services, args);
            if (isRestoreBackup)
                return await RestoreBackupCommand.RunAsync(app.Services, args);
            if (isMakeDemo)
                return await DemoCompanyCommand.RunAsync(app.Services, args);
            if (isVerifyAudit)
                return await VerifyAuditCommand.RunAsync(app.Services, args);
            if (isRekeySecrets)
                return await RekeyCommands.RekeySecretsAsync(app.Services);
            if (isBringDesktop)
                return await BringDesktopCommand.RunAsync(app.Services, args);

            OpenBook.Domain.Companies.Company? opened;
            try
            {
                // A company started from a backup (Settings > Companies): the backup becomes its file before it opens.
                problem = await OpenBook.Web.Hosting.CompanyRun.RestoreAsync(app.Services, companies, opening?.Id, stopping) ?? problem;
                // Before its jobs start: a company started from a backup sends nothing until an admin turns its connections on.
                OpenBook.Web.Hosting.CompanyRun.PauseOutgoingIfAsked(app.Services, companies, opening?.Id);
                opened = await OpenBook.Web.Hosting.WindowsServerHost.PrepareDatabaseAsync(app.Services, stopping);
            }
            catch (Exception ex) when (previous is not null && opening?.Id != previous.Id && ex is not OperationCanceledException)
            {
                // Another company was asked for and can't be opened: the one that was open opens again, and says why.
                problem = OpenBook.Web.Hosting.CompanyRun.CouldNotOpen(opening!, ex);
                OpenBook.Web.Hosting.CompanyRun.LogCouldNotOpen(app.Logger, opening!.DisplayName, ex);
                await app.DisposeAsync();
                OpenBook.Web.Hosting.CompanyRun.ResetForNextCompany();
                opening = previous;
                previous = null;
                continue;
            }
            catch (OpenBook.Domain.Common.DomainException ex) when (ex.Code.StartsWith("company.", StringComparison.Ordinal))
            {
                // A damaged or newer company file, or no room for the copy before an update: said plainly, without a stack trace.
                Console.Error.WriteLine(ex.Message);
                OpenBook.Web.Hosting.CompanyRun.LogRefused(app.Logger, ex.Message);
                await app.DisposeAsync();
                return 1;
            }

            // Configure the HTTP request pipeline.
            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler("/Error", createScopeForErrors: true);
                // A year (AddHsts above), without includeSubDomains: other sites under the same domain aren't OpenBook's to decide.
                app.UseHsts();
            }
            app.UseMiddleware<SecurityHeadersMiddleware>();
            // The public port answers customers' pages only, before anything else looks at the request.
            app.UseMiddleware<OpenBook.Web.Security.PublicPort.Gate>();
            // OpenBook's own people from the internet: marked here, and held to approved devices below.
            app.UseMiddleware<OpenBook.Web.Security.OutsidePort.Gate>();
            app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
            // Inside the status pages: a refused out-of-date form becomes a plain GET before the status page is drawn for it.
            app.UseMiddleware<OpenBook.Web.Diagnostics.OutOfDateFormMiddleware>();
            app.UseMiddleware<OpenBook.Web.Diagnostics.ApiErrorMiddleware>();
            app.UseMiddleware<OpenBook.Web.Diagnostics.NotFoundMiddleware>();
            // The tunnel or proxy in front of the public port gives customers HTTPS; a redirect there would go to the ordinary port.
            app.UseWhen(http => !http.CameInOnPublicPort(), branch => branch.UseHttpsRedirection());
            // Before anything reads the request: sign-in and anonymous links are limited per address (RateLimits).
            app.UseOpenBookRateLimits();
            app.UseRequestLocalization(OpenBook.Web.Localization.AppCulture.Options());

            app.UseMiddleware<SetupGateMiddleware>();
            // Always here, never inside a branch: when the app itself hasn't called it, ASP.NET Core adds it at the very start, before
            // forwarded addresses and the ports are known, and the device rule and the keys' address lists then went by the proxy's
            // address (found 2026-12-15; TrustedProxyTests, OutsidePortTests).
            app.UseAuthentication();
            // Nobody is signed in on the public port, whatever cookie the browser sends.
            app.UseWhen(http => http.CameInOnPublicPort(), branch => branch.Use((http, next) =>
            {
                http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity());
                return next(http);
            }));
            app.UseAuthorization();
            app.UseMiddleware<AccessMiddleware>();
            app.UseMiddleware<PayrollSightMiddleware>();
            app.UseMiddleware<CustomerScopeMiddleware>();
            // API writes with an Idempotency-Key answer a repeat with the first response (after access is decided).
            app.UseMiddleware<IdempotencyMiddleware>();
            app.UseMiddleware<ClosingPasswordMiddleware>();
            app.UseAntiforgery();
            // The way back from a setting opened with an area page's Set up group.
            app.UseMiddleware<OpenBook.Web.Components.SetUpReturnMiddleware>();

            app.MapStaticAssets();

            // For container and load balancer probes: the app is up and its database answers.
            app.MapGet("/healthz", async (OpenBook.Infrastructure.Persistence.OpenBookDbContext db, CancellationToken ct) =>
                await db.Database.CanConnectAsync(ct) ? Results.Ok("ok") : Results.StatusCode(StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();
            app.MapOpenBookApi();
            app.MapAccountEndpoints();
            app.MapCompanyEndpoints();
            app.MapGoToEndpoints();
            app.MapHelpEndpoints();
            app.MapNexusEndpoints();
            app.MapTaxAreaEndpoints();
            app.MapMicrosoftMailEndpoints();
            app.MapPasskeyEndpoints();
            app.MapSingleSignOn();
            app.MapAttachmentEndpoints();
            app.MapCheckEndpoints();
            app.MapBankingEndpoints();
            app.MapInventoryEndpoints();
            app.MapScanEndpoints();
            app.MapReportEndpoints();
            app.MapPricingEndpoints();
            app.MapTerritoryEndpoints();
            app.MapPayrollEndpoints();
            app.MapPayrollQuarterEndpoints();
            app.MapDirectDepositEndpoints();
            app.MapPayrollBenefitEndpoints();
            app.MapTimeOffEndpoints();
            app.MapPayrollYearEndpoints();
            app.MapOwnPayEndpoints();
            app.MapSegmentEndpoints();
            app.MapCollectionEndpoints();
            app.MapSalesFlowEndpoints();
            app.MapReturnEndpoints();
            app.MapProjectEndpoints();
            app.MapAssetEndpoints();
            app.MapNonprofitEndpoints();
            app.MapChannelEndpoints();
            app.MapSettlementEndpoints();
            app.MapDispatchEndpoints();
            app.MapDashboardEndpoints();
            app.MapAuditRequestEndpoints();
            app.MapExpenseClaimEndpoints();
            app.MapCommissionEndpoints();
            app.MapPluginEndpoints();
            app.MapGet("/capture/drafts/{id:guid}/photo", async (Guid id, HttpContext http, OpenBook.Application.Capture.CaptureService capture, CancellationToken ct) =>
            {
                if (await capture.PhotoAsync(id, http.User.GetUserId(), ct) is not { } photo)
                    return Results.NotFound();
                http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.File(photo.Bytes, "application/octet-stream", Path.GetFileName(photo.Name));
            }).RequireAuthorization();

            app.MapPost("/capture/drafts/{id:guid}/{action:regex(^(retry|dismiss|done)$)}", async (IFormCollection _, Guid id, string action, HttpContext http,
                OpenBook.Application.Capture.CaptureService capture, CancellationToken ct) =>
            {
                try
                {
                    if (action == "retry")
                        await capture.RetryAsync(id, http.User.GetUserId(), kind => OpenBook.Application.Companies.AuthClaims.MayWrite(http.User, OpenBook.Application.Capture.CaptureService.AreaOf(kind)), ct);
                    else if (action == "done")
                        await capture.AcknowledgeAsync(id, http.User.GetUserId(), ct);
                    else
                        await capture.DismissAsync(id, http.User.GetUserId(), ct);
                    return Results.Redirect("/capture");
                }
                catch (OpenBook.Domain.Common.DomainException ex)
                {
                    return Results.Redirect("/capture?error=" + Uri.EscapeDataString(ex.Message));
                }
            }).RequireAuthorization();
            app.MapPost("/capture/devices/{id:guid}/revoke", async (Guid id, IFormCollection form, HttpContext http, OpenBook.Application.Capture.CaptureService capture,
                OpenBook.Application.Companies.AuthService auth, CancellationToken ct) =>
            {
                await capture.RevokeDeviceAsync(id, http.User.GetUserId(), http.User.GetSessionId(), ct);
                if (form["endSessions"] == "true")
                    await WebSecurity.SignInAsync(http, await auth.EndOtherSessionsAsync(http.User.GetUserId(), ct));
                return Results.Redirect("/capture");
            }).RequireAuthorization();

            // Without signing in, on purpose: a signed-out lost device asks this to know it must wipe itself.
            app.MapGet("/capture/device-status/{id:guid}", async (Guid id, OpenBook.Application.Capture.CaptureService capture, CancellationToken ct) =>
                Results.Json(new { revoked = await capture.IsRevokedAsync(id, ct) }));

            app.MapPost("/account/sessions/end-others", async (IFormCollection form, HttpContext http, OpenBook.Application.Companies.AuthService auth, CancellationToken ct) =>
            {
                // The stamp changes, so this browser's cookie is issued again to keep it signed in.
                await WebSecurity.SignInAsync(http, await auth.EndOtherSessionsAsync(http.User.GetUserId(), ct));
                var back = form["back"].ToString();
                return Results.Redirect((OpenBook.Web.Security.AccessRules.LocalPath(back) ?? "/account/password") + "?signedOut=true");
            }).RequireAuthorization();
            app.MapPost("/account/region", (IFormCollection form, HttpContext http) =>
            {
                if (OpenBook.Web.Localization.AppCulture.CookieValue(form["region"], form["language"]) is { } value)
                    http.Response.Cookies.Append(Microsoft.AspNetCore.Localization.CookieRequestCultureProvider.DefaultCookieName, value,
                        new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), HttpOnly = true, SameSite = SameSiteMode.Lax, IsEssential = true, Secure = http.Request.IsHttps });
                var back = form["back"].ToString();
                return Results.Redirect(OpenBook.Web.Security.AccessRules.LocalPath(back) ?? "/account/region");
            }).RequireAuthorization();
            // OpenBook Desktop runs in the background; this backs it up and stops it (Settings > System; the tray icon does the
            // same through its pipe). A server is stopped by whoever runs it.
            app.MapPost("/settings/system/quit", async (IFormCollection _, OpenBook.Web.Hosting.Installation install, OpenBook.Web.Hosting.DesktopQuit quit, CancellationToken ct) =>
            {
                if (!install.IsDesktop)
                    return Results.NotFound();
                var backup = await quit.BackUpAsync(ct);
                quit.Stop();
                var said = System.Net.WebUtility.HtmlEncode(OpenBook.Web.Hosting.DesktopQuit.Describe(backup));
                return Results.Content($"""
                    <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>OpenBook has stopped</title></head>
                    <body style="font-family: system-ui, sans-serif; margin: 3rem auto; max-width: 32rem">
                    <h1>OpenBook has stopped</h1><p>{said}</p><p>You can close this tab. Start OpenBook again from the Start menu.</p></body></html>
                    """, "text/html");
            }).RequireAuthorization();
            // Updates (Settings > System, admins): check now, switch automatic checks, and on the desktop install what's downloaded.
            app.MapPost("/settings/system/updates/check", async (IFormCollection form, OpenBook.Web.Hosting.UpdateService updates, CancellationToken ct) =>
            {
                var status = await updates.CheckAsync(ct);
                return Results.Redirect(status.Error is null ? "/settings/system?updates=checked#updates" : "/settings/system?updates=failed#updates");
            }).RequireAuthorization();
            app.MapPost("/settings/system/updates/auto", (IFormCollection form, OpenBook.Web.Hosting.Installation install, OpenBook.Web.Hosting.UpdateService updates) =>
            {
                if (!install.IsDesktop && !install.IsWindowsServer)
                    return Results.NotFound();
                updates.SetEnabled(form["check"] == "true");
                return Results.Redirect("/settings/system#updates");
            }).RequireAuthorization();
            app.MapPost("/settings/system/updates/install", async (IFormCollection form, OpenBook.Web.Hosting.Installation install, OpenBook.Web.Hosting.UpdateService updates, CancellationToken ct) =>
            {
                if (!install.IsDesktop)
                    return Results.NotFound();
                var version = updates.Status.Available?.Version;
                if (await updates.InstallAsync(form["anyway"] == "true", ct) is { } refusal)
                    return Results.Redirect($"/settings/system?installError={Uri.EscapeDataString(refusal)}#updates");
                return Results.Content($"""
                    <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>Updating OpenBook</title></head>
                    <body style="font-family: system-ui, sans-serif; margin: 3rem auto; max-width: 32rem">
                    <h1>Updating OpenBook</h1><p>Your books were backed up, and OpenBook {System.Net.WebUtility.HtmlEncode(version ?? "")} is being installed. It starts
                    again by itself in a minute or two and opens a new tab; you can close this one.</p></body></html>
                    """, "text/html");
            }).RequireAuthorization();
            // The support file (Settings > System, admins): set-up, jobs, recent problems and a week of logs with personal details
            // taken out, for the admin to read and send with a bug report. OpenBook sends it nowhere itself.
            app.MapGet("/settings/system/support-file", (IServiceProvider services, OpenBook.Web.Hosting.Installation install, OpenBook.Infrastructure.Persistence.OpenBookStorage storage,
                OpenBook.Web.Diagnostics.JobStatus jobs, OpenBook.Application.Plugins.PluginRegistry plugins) =>
            {
                var log = services.GetService<OpenBook.Web.Diagnostics.FileLoggerProvider>();
                var now = DateTimeOffset.UtcNow;
                var facts = new OpenBook.Web.Diagnostics.SupportFacts(
                    OpenBook.Web.Hosting.UpdateService.CurrentVersion,
                    install.Kind switch { OpenBook.Web.Hosting.InstallKind.Desktop => "Desktop", OpenBook.Web.Hosting.InstallKind.WindowsServer => "Server for Windows", _ => "Server" },
                    $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}",
                    storage.Provider == OpenBook.Infrastructure.DatabaseProvider.Postgres ? "PostgreSQL" : storage.Encrypted ? "SQLite, encrypted" : "SQLite",
                    CompanyTime.Zone.Id,
                    new DateTimeOffset(System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime(), TimeSpan.Zero),
                    plugins.SafeMode ? "safe mode: none loaded" : $"{plugins.Plugins.Count} found",
                    jobs.Runs,
                    log?.RecentProblems ?? [],
                    log?.Directory);
                using var zip = new MemoryStream();
                OpenBook.Web.Diagnostics.SupportFile.Write(zip, facts, now);
                return Results.File(zip.ToArray(), "application/zip", OpenBook.Web.Diagnostics.SupportFile.FileName(now));
            }).RequireAuthorization();
            app.MapPurchasingEndpoints();
            app.MapMergeEndpoints();
            app.MapErasureEndpoints();
            app.MapDraftEndpoints();
            app.MapOnlineEndpoints();
            app.MapDocumentEndpoints();
            app.MapCustomFieldEndpoints();
            app.MapFormDesignEndpoints();
            app.MapPrintEndpoints();
            app.MapEmailEndpoints();
            app.MapTextEndpoints();
            app.MapPortabilityEndpoints();
            app.MapConnectionEndpoints();
            app.MapRazorComponents<App>()
                // Blazor would send its own policy (frame-ancestors only) on pages, before SecurityHeadersMiddleware's fuller one.
                .AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = null);

            if (installation.IsDesktop)
                OpenBook.Web.Hosting.DesktopHost.OnStarted(app, installation, companies, openBrowser: first || companies.OpensBrowser);
            if (folderLock is not null)
                OpenBook.Web.Hosting.WindowsServerHost.OnStarted(app, installation, companies);
            SetupCode.AnnounceWhenStarted(app);

            companies.Attach(app.Lifetime.StopApplication);
            await app.StartAsync(stopping);
            if (opening is not null)
                companies.Companies!.Opened(opening.Id, opened?.Name, DateTimeOffset.UtcNow);
            companies.Opened(problem);
            problem = null;
            if (installation.IsDesktop)
                keptPort = OpenBook.Web.Hosting.CompanyRun.BoundPort(app.Services) ?? keptPort;
            await app.WaitForShutdownAsync(stopping);

            // Stopped: for good, or to open another company (CompanySwitch.Open).
            var next = companies.Next;
            await app.DisposeAsync();
            if (next is null || stopping.IsCancellationRequested)
                return 0;
            OpenBook.Web.Hosting.CompanyRun.ResetForNextCompany();
            previous = opening;
            opening = next;
            first = false;
        }
    }
    finally
    {
        folderLock?.Dispose();
    }
}

/// <summary>Visible to the API tests (WebApplicationFactory).</summary>
public partial class Program;
