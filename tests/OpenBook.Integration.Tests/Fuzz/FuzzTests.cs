using System.Diagnostics;
using System.Globalization;
using System.Text;
using OpenBook.Application.Banking;
using OpenBook.Application.Channels;
using OpenBook.Application.Documents;
using OpenBook.Application.Import;
using OpenBook.Application.Import.Migration;
using OpenBook.Application.Reporting;
using OpenBook.Application.Updates;
using OpenBook.Domain.Channels;
using OpenBook.Domain.Common;
using OpenBook.Domain.Documents;
using OpenBook.Domain.Email;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Purchases;
using OpenBook.Infrastructure.Documents;

namespace OpenBook.Integration.Tests.Fuzz;

/// <summary>
/// Fuzzing the readers of files and text people hand OpenBook (imports, statements, channel reports, documents, typed
/// lists, answers from services): each gets its valid samples damaged thousands of ways (<see cref="Mutator"/>) and must
/// either read the result or refuse it with a <see cref="DomainException"/> (the message the page shows), never fail
/// with anything else, which would be an error page, and never work for more than <see cref="Limit"/>. No database.
/// Deterministic: the same reader and case number damage the same way, so a failure names the case to rerun. Set
/// OPENBOOK_FUZZ_CASES for a longer run (the default keeps the suite quick); failing inputs are saved under
/// artifacts/fuzz to look at.
/// </summary>
public sealed class FuzzTests
{
    /// <summary>Processor time one read may take (<see cref="Run"/>).</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>Time on the clock after which a read still running fails, whatever it used: one waiting on something never ends.</summary>
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(60);

    private static int Cases => int.TryParse(Environment.GetEnvironmentVariable("OPENBOOK_FUZZ_CASES"), out var n) && n > 0 ? n : 300;

    private sealed record Target(string Name, Action<byte[]> Read, params string[] Seeds)
    {
        /// <summary>Samples that aren't text (fonts).</summary>
        public byte[][] Binary { get; init; } = [];
    }

    private static string Text(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static readonly Target[] Targets =
    [
        new("iif", b => MigrationReaders.Read(MigrationSource.QuickBooksIif, b, "USD"), Seeds.Iif),
        new("qbxml", b => { MigrationReaders.Read(MigrationSource.QuickBooksQbxml, b, "USD"); MigrationReaders.ReadCompany(MigrationSource.QuickBooksQbxml, b); }, Seeds.Qbxml),
        new("quickbooks-online", b => { MigrationReaders.Read(MigrationSource.QuickBooksOnline, b, "USD"); MigrationReaders.ReadCompany(MigrationSource.QuickBooksOnline, b); }, Seeds.QuickBooksOnline),
        new("quickbooks-online-reports", b => MigrationReaders.Read(MigrationSource.QuickBooksOnline, b, "USD"), Seeds.QuickBooksOnlineJournal, Seeds.QuickBooksOnlineBalances),
        new("open-invoices-report", b => GroupedReport.Flatten(Text(b), "Customer", out _), Seeds.OpenInvoicesReport),
        new("gnucash", b => { MigrationReaders.Read(MigrationSource.GnuCash, b, "USD"); MigrationReaders.ReadCompany(MigrationSource.GnuCash, b); }, Seeds.GnuCash),
        new("xero", b => MigrationReaders.Read(MigrationSource.Xero, b, "USD"), Seeds.XeroChart, Seeds.XeroContacts, Seeds.XeroJournal),
        new("wave", b => MigrationReaders.Read(MigrationSource.Wave, b, "USD"), Seeds.Wave),
        new("freshbooks", b => MigrationReaders.Read(MigrationSource.FreshBooks, b, "USD"), Seeds.FreshBooks),
        new("ofx", b => Ofx.Parse(Text(b)), Seeds.SgmlOfx, Seeds.XmlOfx),
        new("csv", b => Csv.Parse(Text(b)), Seeds.Statement, Seeds.Wave, Seeds.Etsy, Seeds.QuickBooksItems),
        new("pay-register", b =>
        {
            var table = OpenBook.Application.Payroll.PayRegister.Read(Text(b));
            var checks = OpenBook.Application.Payroll.PayRegister.Paychecks(table, table.Guesses, out _);
            if (checks.Any(c => c.Amounts.Values.Any(a => Math.Abs(a) > Money.MaxAmount)))
                throw new InvalidOperationException("an amount past what money can hold");
        }, Seeds.PayRegisterRows, Seeds.PayRegisterLines, Seeds.PayRegisterSummary),
        new("tax-rate-file", b => OpenBook.Domain.SalesTax.TaxAreas.Read(new StringReader(Text(b)), new StringReader(TaxByAddressTests.Boundaries), new DateOnly(2025, 1, 1)).Find("30303", new DateOnly(2027, 1, 1), true), TaxByAddressTests.Rates()),
        new("tax-boundary-file", b => OpenBook.Domain.SalesTax.TaxAreas.Read(new StringReader(TaxByAddressTests.Rates()), new StringReader(Text(b)), new DateOnly(2025, 1, 1)).Find("30303-1234", new DateOnly(2027, 1, 1), true), TaxByAddressTests.Boundaries),
        new("iris-template", b => IrisFile.Fill(Text(b), IrisFile.Nec, [Seeds.IrisReturn]), Seeds.IrisTemplate),
        new("excel", b => Csv.Parse(ExcelFiles.TextOf(b))) { Binary = [Seeds.Workbook(), Seeds.Workbook(stored: true)] },
        new("bank-csv", b => BankFile(Text(b)), Seeds.Statement, Seeds.BankWithoutHeadings, Seeds.BankDebitColumn),
        new("statement-values", b => StatementLine(Text(b)), Seeds.Statement),
        new("settlement-csv", b => OpenBook.Application.Settlements.SettlementReader.Read(Text(b), new DateOnly(2026, 3, 13)), Seeds.Settlement),
        new("owner-charges-csv", b => OpenBook.Application.Settlements.OwnerChargeReader.Read(Text(b)), Seeds.FuelCard, Seeds.Tolls),
        new("settlement-words", b => OpenBook.Application.Settlements.SettlementTextParser.Parse(
            new OpenBook.Application.Settlements.StatementWords(true, StatementPages.ReadTsv(Text(b), 1)), new DateOnly(2026, 3, 13)), Seeds.OcrWords),
        new("settlement-answer", b => ClaudeSettlementReader.Parse(Text(b)), Seeds.SettlementAnswer),
        new("settlement-pdf", b =>
        {
            var pages = new StatementPages(null);
            var count = pages.Inspect("a.pdf", b).Count;
            if (count > 0)
                pages.WordsAsync("a.pdf", pages.Extract("a.pdf", b, [1]), [1], default).GetAwaiter().GetResult();
        }) { Binary = [FakeStatementPages.Pdf("REVENUE SECTION\nRV 100 1 0309 TRIP 1.00", null)] },
        new("channel-amazon", b => ChannelReports.Read(ChannelKind.Amazon, Text(b)), Seeds.Amazon),
        new("channel-ebay", b => ChannelReports.Read(ChannelKind.Ebay, Text(b)), Seeds.Ebay),
        new("channel-etsy", b => ChannelReports.Read(ChannelKind.Etsy, Text(b)), Seeds.Etsy),
        new("channel-paypal", b => ChannelReports.Read(ChannelKind.PayPal, Text(b)), Seeds.PayPal),
        new("channel-general", b => ChannelReports.Read(ChannelKind.Shopify, Text(b), "payouts.csv"), Seeds.ShopifyPayouts),
        new("channel-orders", b => { ChannelOrderReports.Read(ChannelKind.Amazon, Text(b)); ChannelOrderReports.Read(ChannelKind.Etsy, Text(b)); ChannelOrderReports.Read(ChannelKind.Shopify, Text(b)); },
            Seeds.AmazonOrders, Seeds.EtsyOrders, Seeds.ShopifyOrders),
        new("channel-returns", b => ChannelOrderReports.ReadReturns(Text(b)), Seeds.Returns),
        new("vendor-file", b =>
        {
            var records = VendorFile.Records(b);
            foreach (var hasHeader in new[] { true, false })
            {
                var table = VendorFile.Look(records, hasHeader: hasHeader);
                var columns = hasHeader ? VendorFile.Guess(table) : new VendorFileColumns(0, 1, 2, 3, 4, 5, 6);
                if (columns.Code is null && columns.Barcode is null && columns.Description is null)
                    continue;
                // What's read has to fit the document, whatever the figures say.
                var read = VendorFile.Lines(table, columns, DocumentKind.VendorInvoice);
                CapturedDocument.Create(DocumentKind.VendorInvoice, "a.csv", DateTimeOffset.UnixEpoch, "test")
                    .Read(null, DocumentReadMethods.Columns, null, DocumentFields.Empty with { Lines = read.Lines });
            }
        }, Seeds.VendorFile) { Binary = [Seeds.Workbook()] },
        new("gs1-label", b =>
        {
            // A label (L25 I6): its numbers have to fit where a scan keeps them.
            if (OpenBook.Domain.Inventory.Gs1.Read(Text(b), new DateOnly(2026, 12, 27)) is not { } label)
                return;
            var number = label.Lot ?? label.Serial;
            OpenBook.Domain.Inventory.ScanEntry.Create(Guid.NewGuid(), Guid.NewGuid(), label.Product ?? "code", null, null, 1m, label.Count ?? 1m, "test", DateTimeOffset.UnixEpoch, label.Lot, label.Serial, label.ExpiresOn);
            if (number is { Length: > 20 } || label.Weight is <= 0m)
                throw new InvalidOperationException("a number that isn't on any label");
        }, Seeds.Gs1Bracketed, Seeds.Gs1Plain),
        new("document-text", b => { foreach (var kind in Enum.GetValues<DocumentKind>()) DocumentParser.Parse(Text(b), kind, ["Paper Co", "Acme"], "Browser Test Co"); }, Seeds.VendorInvoice),
        new("receipt-text", b => ReceiptParser.Parse(Text(b), ["Corner Cafe", "Paper Co"]), Seeds.Receipt),
        new("claude-answer", b => ClaudeDocumentReader.Parse(Text(b)), Seeds.ClaudeAnswer),
        new("check-answer", b =>
        {
            var reading = OpenBook.Application.Documents.CheckReading.Parse(Text(b));
            // What a reading stores: the amounts weighed against each other on a check.
            var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", DateTimeOffset.UnixEpoch, null);
            check.ReadCheck(DocumentReadMethods.Claude, null, new CheckFields(reading.Payer, reading.PayerAddress, reading.Number, reading.Date, reading.AmountInFigures,
                reading.AmountInWords, reading.Memo, reading.BankName, reading.RoutingNumber, null, null));
        }, Seeds.CheckAnswer),
        new("check-words", b => CheckAmountWords.Parse(Text(b)), Seeds.CheckWords),
        new("check-page", b =>
        {
            // A page of checks (L21 K4): each check's position must stay on the page, and placing it in a stack must take it.
            var page = OpenBook.Application.Documents.CheckPageReading.Parse(Text(b));
            if (page.Checks.Count > OpenBook.Application.Documents.CheckPageReading.MaxChecks)
                throw new InvalidOperationException("too many checks kept");
            foreach (var found in page.Checks)
            {
                if (found.Crop is { } crop && (crop.Left < 0 || crop.Top < 0 || crop.Width < CheckCrop.MinSize || crop.Height < CheckCrop.MinSize
                    || crop.Left + crop.Width > CheckCrop.Scale || crop.Top + crop.Height > CheckCrop.Scale))
                    throw new InvalidOperationException($"crop off the page: {crop}");
                var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "page.jpg", DateTimeOffset.UnixEpoch, null);
                check.PlaceInStack(Guid.Empty, 1, 1, 1, found.Crop);
                if (check.Crop != found.Crop)
                    throw new InvalidOperationException("the crop changed when it was kept");
                check.ReadCheck(DocumentReadMethods.Claude, null, new CheckFields(found.Reading.Payer, found.Reading.PayerAddress, found.Reading.Number, found.Reading.Date,
                    found.Reading.AmountInFigures, found.Reading.AmountInWords, found.Reading.Memo, found.Reading.BankName, found.Reading.RoutingNumber, null, null));
            }
        }, Seeds.CheckPage),
        new("micr-line", b =>
        {
            // The numbers along a check's bottom read on this server (L21 K6): only digits come out, in their limits.
            if (OpenBook.Application.Documents.MicrLine.Parse(Text(b)) is { } micr
                && (PayerAccounts.Routing(micr.Routing) != micr.Routing || (micr.Account is { } a && PayerAccounts.Account(a) != a)
                    || (micr.CheckNumber is { } n && (n.Length > 10 || !n.All(char.IsAsciiDigit)))))
                throw new InvalidOperationException($"MICR numbers out of bounds: {micr}");
        }, Seeds.MicrLine),
        new("check-text", b =>
        {
            // A check's printed text read on this server (L21 K6), the MICR line from the second half: what's read must store.
            var text = Text(b);
            var half = text.Length / 2;
            if (OpenBook.Application.Documents.CheckTextReading.Page(text[..half], text[half..]) is { Checks: [var found, ..] })
            {
                var check = CapturedDocument.Create(DocumentKind.CustomerCheck, "check.jpg", DateTimeOffset.UnixEpoch, null);
                check.ReadCheck(DocumentReadMethods.Ocr, null, new CheckFields(found.Reading.Payer, found.Reading.PayerAddress, found.Reading.Number, found.Reading.Date,
                    found.Reading.AmountInFigures, found.Reading.AmountInWords, found.Reading.Memo, found.Reading.BankName, found.Reading.RoutingNumber, null, null));
                if (check.Total is not null)
                    throw new InvalidOperationException("an amount read on this server was taken");
            }
        }, Seeds.CheckText),
        new("simplefin", b => SimpleFin.Parse(Text(b), TimeZoneInfo.Utc), Seeds.SimpleFin),
        new("passkey", b =>
        {
            var parts = Text(b).Split('|');
            OpenBook.Application.Companies.WebAuthn.Register(new OpenBook.Application.Companies.NewPasskey(parts[0], parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(2), -7), "c", "https://b.test", "b.test");
        }, Seeds.Passkey),
        new("passkey-attestation", b =>
        {
            // The attestation object and the COSE key in it, read with PasskeyCbor (2026-12-17).
            var parts = Text(b).Split('|');
            OpenBook.Application.Companies.WebAuthn.Register(new OpenBook.Application.Companies.NewPasskey(parts[0], null, null, 0, parts.ElementAtOrDefault(1)), "c", "https://b.test", "b.test");
        }, Seeds.PasskeyAttestation),
        new("microsoft-mail", b => { _ = OpenBook.Application.Forms.MicrosoftMail.Token(Text(b)); }, Seeds.MicrosoftToken),
        new("top-bar-file", b =>
        {
            // A top bar file (2026-12-14): what's read stays within its limits; whether a page may go on the bar is checked on import.
            foreach (var page in OpenBook.Application.Companies.TopBarFile.Read(b, out _))
                if (page.Path is null || page.Name is { Length: > OpenBook.Domain.Companies.TopBar.MaxNameLength })
                    throw new InvalidOperationException("a page read out of bounds");
        }, Seeds.TopBarFile),
        new("microsoft-mail-error", b => { _ = OpenBook.Application.Forms.MicrosoftMail.Error(Text(b), 400); }, Seeds.MicrosoftToken),
        new("mailbox-message", b =>
        {
            MimeKit.MimeMessage message;
            try
            {
                using var stream = new MemoryStream(b);
                message = MimeKit.MimeMessage.Load(stream);
            }
            catch (FormatException)
            {
                // MimeKit's own refusal; the mail server has read the message by then.
                return;
            }

            OpenBook.Infrastructure.Documents.MailboxFiles.Read(1, message);
        }, Seeds.BillMessage),
        new("plaid", b => { Plaid.TransactionsPage(Text(b)); Plaid.Accounts(Text(b)); _ = Plaid.Error(Text(b), 400); }, Seeds.Plaid),
        new("paypal", b =>
        {
            OpenBook.Application.Sales.PayPal.Order(Text(b));
        }, Seeds.PayPalOrder),
        new("paypal-event", b => { OpenBook.Application.Sales.PayPal.Event(Text(b)); _ = OpenBook.Application.Sales.PayPal.Error(Text(b), 422); _ = OpenBook.Application.Sales.PayPal.Issue(Text(b)); },
            Seeds.PayPalEvent),
        new("twilio", b =>
        {
            try
            {
                OpenBook.Application.Forms.Twilio.MessageId(Text(b));
            }
            catch (DomainException)
            {
            }

            _ = OpenBook.Application.Forms.Twilio.Error(Text(b), 400);
        }, Seeds.TwilioMessage, Seeds.TwilioError),
        new("phone-number", b => { _ = PhoneNumbers.TryNormalize(Text(b), "en-GB"); _ = TextTemplates.Measure(Text(b)); }, Seeds.PhoneNumber),
        new("paypal-refund", b => { OpenBook.Application.Sales.PayPal.Refund(Text(b)); OpenBook.Application.Sales.PayPal.FindRefund(Text(b), "obr-1"); }, Seeds.PayPalRefund),
        new("square-refund", b =>
        {
            OpenBook.Application.Sales.Square.Refund(Text(b));
            OpenBook.Application.Sales.Square.RefundReason(Text(b));
            OpenBook.Application.Sales.Square.RefundIds(Text(b));
        }, Seeds.SquareRefund),
        new("stripe-refund", b => { OpenBook.Application.Sales.StripeAnswers.Refund(Text(b)); OpenBook.Application.Sales.StripeAnswers.FindRefund(Text(b), "obr-1"); }, Seeds.StripeRefund),
        new("stripe-charge", b =>
        {
            _ = OpenBook.Application.Sales.StripeAnswers.Error(Text(b), 400);
            OpenBook.Application.Sales.StripeAnswers.ChargeEvent(Text(b));
            OpenBook.Application.Sales.StripeAnswers.Declined(Text(b));
            OpenBook.Application.Sales.StripeAnswers.FindIntent(Text(b), "obc-1");
        }, Seeds.StripeCharge),
        new("stripe-setup", b => { OpenBook.Application.Sales.StripeAnswers.Setup(Text(b)); }, Seeds.StripeSetup),
        new("square", b => { OpenBook.Application.Sales.Square.Order(Text(b), ""); }, Seeds.SquareOrder),
        new("square-event", b => { OpenBook.Application.Sales.Square.Event(Text(b)); _ = OpenBook.Application.Sales.Square.Error(Text(b), 400); }, Seeds.SquareEvent),
        new("update-manifest", b => UpdateManifest.Parse(Text(b)), Seeds.Manifest),
        new("tailscale", b =>
        {
            OpenBook.Web.Hosting.Outside.Tailscale.ParseStatus(Text(b));
            OpenBook.Web.Hosting.Outside.Tailscale.ParseServe(Text(b), "openbook.tail1234.ts.net");
            OpenBook.Web.Hosting.Outside.Tailscale.ParseServe(Text(b), null);
            _ = OpenBook.Web.Hosting.Outside.Tailscale.PageToOpen(Text(b));
        }, Seeds.TailscaleStatus, Seeds.TailscaleServe),
        new("cloudflare", b =>
        {
            var result = OpenBook.Web.Hosting.Outside.Cloudflare.ParseAnswer(Text(b)).Result;
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseDomains(result);
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseRecords(result);
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseRecord(result);
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseTunnel(result);
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseGrant(Text(b));
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseReach(Text(b));
            OpenBook.Web.Hosting.Outside.CloudflareSignIn.ReadCallback(Text(b), "state");
            OpenBook.Web.Hosting.Outside.Cloudflare.ParseZoneName(result);
        }, Seeds.CloudflareDomains, Seeds.CloudflareTunnel, Seeds.CloudflareCallback),
        new("cloudflared", b =>
        {
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.LoginPage(Text(b));
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.ParseSignIn(Text(b), "cert.pem");
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.ParseCredentials(Text(b));
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.ParseRoute(Text(b));
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.RecordTaken(Text(b));
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.LastWords(Text(b));
            _ = OpenBook.Web.Hosting.Outside.Cloudflared.DomainOf(Text(b));
        }, Seeds.CloudflaredSignIn, Seeds.CloudflaredCredentials, Seeds.CloudflaredOutput),
        new("report-query", b => BuilderOptions.Parse(ReportParameters.Parse(Text(b))), Seeds.ReportQuery),
        new("address", b => AddressParts.Parse(Text(b)), Seeds.Address),
        new("lots", b => { LotText.Parse(Text(b), ItemTracking.Lot, 5m, "Mug"); LotText.Parse(Text(b), ItemTracking.Serial, 3m, "Laptop"); }, Seeds.Lots),
        new("email-addresses", b => EmailAddresses.Parse(Text(b), "To"), Seeds.Emails),
        new("trusted-networks", b => { _ = OpenBook.Domain.Companies.NetworkList.Normalize(Text(b)); }, Seeds.TrustedNetworks),
        new("font-cmap", b => OpenBook.Application.Forms.FontCoverage.Read(b).Missing(["Acme 山田 م 😀 Z"]))
        {
            Binary = [Seeds.MinimalFont(4), Seeds.MinimalFont(12)],
        },
        new("gift-history", b => OpenBook.Application.Nonprofit.GiftHistoryService.Read(Text(b),
            new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase) { ["Pat Lee"] = Guid.NewGuid() }, DateTimeOffset.UnixEpoch), Seeds.GiftHistory),
        new("share-probe", b =>
        {
            // Files the other computer's probe wrote: read or turned down, never thrown (OpenBook.Web share-probe).
            OpenBook.Web.Cli.ShareProbe.Parse<OpenBook.Web.Cli.ShareProbe.Note>(b, out _, out _);
            OpenBook.Web.Cli.ShareProbe.Parse<OpenBook.Web.Cli.ShareProbe.BigManifest>(b, out _, out _);
        }, Seeds.ShareProbeNote, Seeds.ShareProbeManifest),
        new("audit-requests", b => OpenBook.Application.Reporting.AuditRequestService.Read(2025, Text(b), ["Trial balance"], DateTimeOffset.UnixEpoch), Seeds.AuditRequests),
    ];

    public static TheoryData<string> Names() => [.. Targets.Select(t => t.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Damaged_input_is_read_or_refused_cleanly(string name)
    {
        var target = Targets.Single(t => t.Name == name);
        var seeds = target.Seeds.Select(s => Encoding.UTF8.GetBytes(s)).Concat(target.Binary).ToArray();
        var failures = new Dictionary<string, (int Case, string Detail, byte[] Input)>();

        // The samples themselves must read.
        for (var i = 0; i < seeds.Length; i++)
            if (Run(target, seeds[i]) is { } problem)
                failures.TryAdd($"sample {i + 1}: {problem.Key}", (-1 - i, problem.Detail, seeds[i]));

        var baseSeed = StableHash(name);
        for (var n = 0; n < Cases && failures.Count < 20; n++)
        {
            var random = new Random(unchecked(baseSeed + n * 7919));
            var input = Mutator.Mutate(seeds[random.Next(seeds.Length)], random);
            if (Run(target, input) is { } problem)
                failures.TryAdd(problem.Key, (n, problem.Detail, input));
        }

        if (failures.Count == 0)
            return;
        var folder = SaveFolder(name);
        // The first kind goes on the first line: the test runner's summary shows only that line.
        var (firstKey, (firstCase, _, _)) = failures.First();
        var report = new StringBuilder($"{failures.Count} kind(s) of failure in {name}, first case {firstCase}: {firstKey} (inputs saved in {folder}):{Environment.NewLine}");
        foreach (var (key, (number, detail, input)) in failures)
        {
            File.WriteAllBytes(Path.Combine(folder, $"case-{number}.txt"), input);
            report.AppendLine(CultureInfo.InvariantCulture, $"- case {number}: {key}{Environment.NewLine}  {detail}");
        }

        Assert.Fail(report.ToString());
    }

    /// <summary>The time limit's clock, on the systems the suites run on: waiting adds nothing, working does, and another thread can read it.</summary>
    [Fact]
    public async Task The_limit_counts_work_not_waiting()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return;
        ThreadCpu? clock = null;
        using var spinning = new ManualResetEventSlim();
        using var stop = new ManualResetEventSlim();
        var work = Task.Factory.StartNew(() =>
        {
            using var cpu = ThreadCpu.Start();
            Assert.NotNull(cpu);
            Thread.Sleep(500);
            var asleep = cpu.Elapsed!.Value;
            Volatile.Write(ref clock, cpu);
            spinning.Set();
            while (!stop.IsSet)
            {
            }

            return (Asleep: asleep, Working: cpu.Elapsed!.Value - asleep);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // Read from here, as Run does while a read goes on, until it has worked 250 ms, however long a busy machine takes.
        Assert.True(spinning.Wait(TimeSpan.FromSeconds(30)));
        var watch = Stopwatch.StartNew();
        TimeSpan? seen;
        while ((seen = Volatile.Read(ref clock)!.Elapsed) < TimeSpan.FromMilliseconds(250) && watch.Elapsed < TimeSpan.FromSeconds(30))
            Thread.Sleep(10);
        stop.Set();
        var (asleep, working) = await work;

        Assert.True(asleep < TimeSpan.FromMilliseconds(100), $"500 ms asleep counted as {asleep}");
        Assert.True(seen >= TimeSpan.FromMilliseconds(250), $"read from another thread: {seen}");
        Assert.True(working >= TimeSpan.FromMilliseconds(150), $"working counted as {working}");
    }

    /// <summary>
    /// Null when the reader read the input or refused it properly; otherwise what went wrong, grouped by kind. The limit
    /// is on the processor time the reading thread uses (<see cref="ThreadCpu"/>), not the time on the clock: on a busy
    /// CI runner one thread can wait for a processor for seconds (seen 2026-12-04 and 2026-12-06: 1,631 bytes of a
    /// returns report "still running" after 10 s, read in 1 ms alone), while a reader that is really slow on an input
    /// spends that time working. A slow read is timed once more before it counts (seen 2026-12-01: one SimpleFIN case at
    /// 5.8 s on CI, all 300 in 0.12 s locally). A read that uses no processor and never ends (one waiting on something)
    /// stops at <see cref="Backstop"/> on the clock. While the read hasn't begun there is no processor time to judge, so
    /// the limit judges nothing and only the backstop applies: the thread this starts can itself be kept waiting for a
    /// processor (seen 2026-12-10, the Linux job: the 7 MB ofx case 139 reported "more than 10 s of processor time" when
    /// the reading thread hadn't started yet, the clock on the wall standing in for it; that input reads in 3 ms).
    /// </summary>
    private static (string Key, string Detail)? Run(Target target, byte[] input, bool again = true)
    {
        ThreadCpu? clock = null;
        var spent = TimeSpan.Zero;
        var task = Task.Factory.StartNew(() =>
        {
            var cpu = ThreadCpu.Start();
            Volatile.Write(ref clock, cpu);
            var watch = Stopwatch.StartNew();
            try
            {
                target.Read(input);
            }
            finally
            {
                // Read on the thread itself: on Linux a thread's clock goes with it.
                spent = cpu?.Elapsed ?? watch.Elapsed;
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // Waits without throwing: a refusal is the reader's answer, looked at below.
        var wall = Stopwatch.StartNew();
        var done = ((IAsyncResult)task).AsyncWaitHandle;
        while (!done.WaitOne(TimeSpan.FromMilliseconds(250)))
        {
            // Null before the read starts, for a moment when the thread has just ended, and where there's no ThreadCpu.
            // The limit may only ever judge this, never the clock on the wall: the clock counts waiting, which is the
            // whole thing the limit is meant not to count. Null means "nothing to judge yet", not "no time used".
            var used = Volatile.Read(ref clock)?.Elapsed;
            if (used > Limit + Limit)
                return ("took too long (still running)", $"more than {(Limit + Limit).TotalSeconds:N0} s of processor time on {input.Length:N0} bytes");
            if (wall.Elapsed > Backstop)
                return ("took too long (still running)", $"more than {Backstop.TotalSeconds:N0} s on the clock on {input.Length:N0} bytes, {used?.TotalSeconds:N1} s of it working");
        }

        clock?.Dispose();
        var error = task.Exception?.InnerException;
        if (error is null or DomainException or DocumentReadException)
        {
            if (spent <= Limit)
                return null;
            return again ? Run(target, input, again: false) : ($"slow ({spent.TotalSeconds:N1} s of processor time)", $"{input.Length:N0} bytes");
        }
        var frame = new StackTrace(error).GetFrames().Select(f => f.GetMethod()).FirstOrDefault(m => m?.DeclaringType?.Namespace?.StartsWith("OpenBook", StringComparison.Ordinal) == true);
        var where = frame is null ? "(framework)" : $"{frame.DeclaringType!.Name}.{frame.Name}";
        return ($"{error.GetType().Name} in {where}", error.Message.Length > 300 ? error.Message[..300] : error.Message);
    }

    // What the statement import does with each row's cells: dates in each order, amounts.
    private static BankCsvFile BankFile(string text)
    {
        var records = Csv.Parse(text);
        _ = BankCsv.Look(records);
        var file = BankCsv.Read(records);
        foreach (var record in file.Body)
            _ = BankCsv.TryReadAmount(BankCsv.Field(record, file.Columns.Amount), out _, out _);
        return BankCsv.Read(records, file.Columns with { HasHeader = !file.Columns.HasHeader });
    }

    private static void StatementLine(string text)
    {
        foreach (var record in Csv.Parse(text))
            foreach (var cell in record.Fields)
            {
                _ = StatementValues.TryParseAmount(cell, out _);
                foreach (var order in Enum.GetValues<DateOrder>())
                    _ = StatementValues.TryParseDate(cell, order, out _);
            }

        var cells = Csv.Parse(text).SelectMany(r => r.Fields).ToList();
        StatementValues.DetectDateOrder(cells, CultureInfo.GetCultureInfo("en-US"), out _);
    }

    private static int StableHash(string text)
    {
        var hash = 17;
        foreach (var c in text)
            hash = unchecked(hash * 31 + c);
        return hash;
    }

    private static string SaveFolder(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenBook.slnx")))
            dir = dir.Parent;
        var folder = Path.Combine(dir?.FullName ?? Path.GetTempPath(), "artifacts", "fuzz", name);
        Directory.CreateDirectory(folder);
        return folder;
    }
}
