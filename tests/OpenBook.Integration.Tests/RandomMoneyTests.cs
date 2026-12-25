using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Banking;
using OpenBook.Application.Inventory;
using OpenBook.Application.Ledger;
using OpenBook.Application.Purchases;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Inventory;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;
using Xunit.Abstractions;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Random documents dated anywhere in three months, entered, changed, voided and paid in any order: sales tax with several
/// and dated rates, warehouses, transfers, lots, serials, assemblies, bundles, landed cost, discounts, late fees,
/// write-offs, retainers, progress invoices with retainage, returned payments, vendor credits, vendor deposits, purchase
/// orders and deposits. After them the ledger holds together (entries balance and never change), and aging, stock, tax
/// and undeposited funds agree with their accounts on past dates too, on both bases. Problems are collected by kind, so
/// one doesn't hide the rest. The suite runs a couple of short fixed runs; for a long hunt set OPENBOOK_RANDOM_STEPS
/// (450, say) and OPENBOOK_RANDOM_SEEDS (11,22,33).
/// </summary>
public sealed class RandomMoneyTests(ITestOutputHelper output) : IAsyncLifetime
{
    private static readonly DateOnly Start = new(2026, 1, 1);
    private static readonly DateOnly[] CheckDates =
        [Start.AddDays(-1), Start.AddDays(5), Start.AddDays(20), Start.AddDays(45), Start.AddDays(60), Start.AddDays(75), Start.AddDays(95), new(2030, 12, 31)];

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!, _undeposited = null!, _supplies = null!, _fees = null!;
    private Item _consulting = null!, _exemptService = null!;
    private Item _fifo = null!, _average = null!, _short = null!, _lot = null!, _serial = null!, _kit = null!, _auto = null!, _bundle = null!;
    private readonly List<Customer> _customers = [];
    private readonly List<Vendor> _vendors = [];
    private readonly List<Guid> _codes = [];
    private readonly List<TaxAgency> _agencies = [];
    private Guid? _east;
    private int _serialNumber;
    private decimal _cashTaxOut;
    private readonly Dictionary<Guid, (Guid Entry, Guid Account, decimal Amount)> _seenLines = [];
    private readonly Dictionary<Guid, DateOnly> _seenEntryDates = [];
    private readonly Dictionary<string, (int Count, string First)> _problems = [];

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _undeposited = await _db.CreateAccount("Undeposited Funds", AccountType.OtherCurrentAsset, "1200");
        _supplies = await _db.CreateAccount("Supplies", AccountType.Expense, "6100");
        _fees = await _db.CreateAccount("Merchant fees", AccountType.Expense, "6200");
        var services = await _db.CreateAccount("Service Revenue", AccountType.Income, "4000");
        var products = await _db.CreateAccount("Product Sales", AccountType.Income, "4100");
        Task<Item> Make(ItemDetails d) => In<ItemService, Item>(s => s.CreateAsync(d));
        _consulting = await Make(new ItemDetails("Consulting", ItemType.Service, services.Id, 100m));
        _exemptService = await Make(new ItemDetails("Advice", ItemType.Service, services.Id, 80m, Taxable: false));
        _fifo = await Make(new ItemDetails("Fifo widget", ItemType.Inventory, products.Id, 25m, PurchaseCost: 10m));
        _average = await Make(new ItemDetails("Average gadget", ItemType.Inventory, products.Id, 19m, PurchaseCost: 7m, CostMethod: InventoryCostMethod.Average));
        _short = await Make(new ItemDetails("Short-sold part", ItemType.Inventory, products.Id, 13m, PurchaseCost: 3.33m, SellShort: ShortStock.Allow));
        _lot = await Make(new ItemDetails("Lot syrup", ItemType.Inventory, products.Id, 31m, PurchaseCost: 11.11m, Tracking: ItemTracking.Lot));
        _serial = await Make(new ItemDetails("Serial pump", ItemType.Inventory, products.Id, 210m, PurchaseCost: 99.95m, Tracking: ItemTracking.Serial));
        _kit = await Make(new ItemDetails("Assembled kit", ItemType.Assembly, products.Id, 75m));
        _auto = await Make(new ItemDetails("Made to order", ItemType.Assembly, products.Id, 60m, AutoBuild: true));
        _bundle = await Make(new ItemDetails("Bundle", ItemType.Bundle, products.Id, 140m));
        await In<ItemService, Item>(s => s.SetComponentsAsync(_kit.Id, [(_fifo.Id, 2m), (_average.Id, 1m)]));
        await In<ItemService, Item>(s => s.SetComponentsAsync(_auto.Id, [(_fifo.Id, 1m), (_short.Id, 3m)]));
        await In<ItemService, Item>(s => s.SetComponentsAsync(_bundle.Id, [(_average.Id, 2m), (_consulting.Id, 1m)]));

        foreach (var name in new[] { "State", "City" })
            _agencies.Add(await In<SalesTaxService, TaxAgency>(s => s.CreateAgencyAsync(new TaxAgencyDetails(name))));
        var state = await In<SalesTaxService, TaxRate>(s => s.CreateRateAsync(new TaxRateDetails("State 4", _agencies[0].Id, 4m)));
        var county = await In<SalesTaxService, TaxRate>(s => s.CreateRateAsync(new TaxRateDetails("County", _agencies[0].Id, 2.475m)));
        var city = await In<SalesTaxService, TaxRate>(s => s.CreateRateAsync(new TaxRateDetails("City", _agencies[1].Id, 1.25m)));
        await In<SalesTaxService, TaxRate>(s => s.SetRateChangeAsync(state.Id, new DateOnly(2026, 2, 15), 4.5m));
        _codes.Add((await In<SalesTaxService, IReadOnlyList<TaxCode>>(s => s.ListCodesAsync())).Single(c => c.RateIds.SequenceEqual([state.Id])).Id);
        _codes.Add((await In<SalesTaxService, TaxCode>(s => s.CreateCodeAsync(new TaxCodeDetails("Downtown", [state.Id, county.Id, city.Id])))).Id);
        _codes.Add((await In<SalesTaxService, TaxCode>(s => s.CreateCodeAsync(new TaxCodeDetails("City only", [city.Id])))).Id);

        foreach (var name in new[] { "Acme", "Globex", "Initech" })
            _customers.Add(await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails(name, PaymentTermsDays: 15, EarlyPaymentDiscountPercent: 2m, EarlyPaymentDiscountDays: 10))));
        foreach (var name in new[] { "Paper Co", "Parts Inc" })
            _vendors.Add(await In<VendorService, Vendor>(s => s.CreateAsync(new VendorDetails(name, DefaultExpenseAccountId: _supplies.Id))));
        await In<WarehouseService, Warehouse>(s => s.DefaultAsync());
        _east = (await In<WarehouseService, Warehouse>(s => s.CreateAsync("East"))).Id;
        await In<CollectionService, CollectionSettings>(s => s.SaveLateFeesAsync(new LateFeeSettingsCommand(true, false, 1.5m, 0m, 5, 30)));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private void Problem(string kind, string text)
    {
        _problems[kind] = _problems.TryGetValue(kind, out var p) ? (p.Count + 1, p.First) : (1, text);
    }

    private void Check(bool ok, string kind, Func<string> text)
    {
        if (!ok)
            Problem(kind, text());
    }

    public static TheoryData<int, int> Runs()
    {
        var steps = int.TryParse(Environment.GetEnvironmentVariable("OPENBOOK_RANDOM_STEPS"), out var n) ? n : 120;
        var seeds = Environment.GetEnvironmentVariable("OPENBOOK_RANDOM_SEEDS") is { Length: > 0 } typed ? typed.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)) : [32, 99];
        var runs = new TheoryData<int, int>();
        foreach (var seed in seeds)
            runs.Add(seed, steps);
        return runs;
    }

    [Theory]
    [MemberData(nameof(Runs))]
    public async Task Any_mix_of_documents_leaves_the_books_whole_on_every_date(int seed, int steps)
    {
        var random = new Random(seed);
        var done = new List<string>();
        var refusals = new Dictionary<string, int>();
        var counts = new Dictionary<string, int>();
        for (var step = 1; step <= steps; step++)
        {
            var date = Start.AddDays(random.Next(0, 90));
            var operation = random.Next(0, 62);
            if (step < 25)
                operation = 2; // Stock first.
            string what;
            try
            {
                what = await StepAsync(operation, date, random);
                counts[what] = counts.GetValueOrDefault(what) + 1;
            }
            catch (DomainException ex)
            {
                what = $"refused {operation} {ex.Code}";
                refusals[$"{operation}:{ex.Code}"] = refusals.GetValueOrDefault($"{operation}:{ex.Code}") + 1;
            }
            catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
            {
                what = $"CRASH {operation} {ex.GetType().Name}";
                Problem($"crash {operation} {ex.GetType().Name}", $"seed {seed} step {step}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?[..Math.Min(1500, ex.StackTrace.Length)]}");
            }

            done.Add($"{step}:{what}@{date:MM-dd}");
            var when = $"seed {seed}, step {step} (last: {string.Join("; ", done.TakeLast(4))})";
            if (step % 5 == 0 || step == steps)
                await CheckLinesAsync(when);
            if (step % 10 == 0 || step == steps)
                await CheckTiesAsync(when);
            if (step % 50 == 0 || step == steps)
            {
                var report = await In<BooksCheckService, BooksCheckReport>(s => s.RunAsync());
                foreach (var r in report.Results.Where(r => r.Outcome == CheckOutcome.Problem))
                    Problem($"books check {r.Key}", $"{when}: {r.Title}: {r.Summary} {string.Join(" | ", r.Findings.Take(4).Select(f => f.Text))}");
            }

            if (_problems.Count >= 8)
                break;
        }

        output.WriteLine($"seed {seed}: {done.Count(d => !d.Contains("refused"))} done of {done.Count}");
        output.WriteLine($"cash-basis tax report furthest from the account: {_cashTaxOut}");
        output.WriteLine("done: " + string.Join(", ", counts.OrderByDescending(r => r.Value).Select(r => $"{r.Key}×{r.Value}")));
        output.WriteLine("refusals: " + string.Join(", ", refusals.OrderByDescending(r => r.Value).Select(r => $"{r.Key}×{r.Value}")));
        foreach (var (kind, (count, first)) in _problems)
            output.WriteLine($"PROBLEM {kind} ×{count}: {first}\n");
        if (_problems.Count > 0)
            output.WriteLine("steps: " + string.Join("; ", done));
        Assert.True(_problems.Count == 0, $"seed {seed}: " + string.Join("\n", _problems.Select(p => $"{p.Key} ×{p.Value.Count}: {p.Value.First}")));
    }

    private async Task CheckLinesAsync(string when)
    {
        var entries = await _db.InDb(db => db.JournalEntries.AsNoTracking().Include(e => e.Lines).ToListAsync());
        var byId = entries.ToDictionary(e => e.Id);
        var lineIds = new HashSet<Guid>();
        var reversals = entries.Where(e => e.ReversesEntryId is not null && e.Source != JournalEntry.AutoReversalSource).ToLookup(e => e.ReversesEntryId!.Value);
        foreach (var entry in entries)
        {
            Check(entry.Lines.Sum(l => l.Amount) == 0m, "unbalanced entry", () => $"{when}: entry {entry.Number} ({entry.Source}) is out by {entry.Lines.Sum(l => l.Amount)}");
            Check(entry.Lines.All(l => decimal.Round(l.Amount, 2) == l.Amount), "sub-cent line", () => $"{when}: entry {entry.Number} ({entry.Source})");
            if (_seenEntryDates.TryGetValue(entry.Id, out var seenDate))
                Check(seenDate == entry.Date, "entry moved", () => $"{when}: entry {entry.Number} moved from {seenDate} to {entry.Date}");
            else
                _seenEntryDates[entry.Id] = entry.Date;
            foreach (var line in entry.Lines)
            {
                lineIds.Add(line.Id);
                if (_seenLines.TryGetValue(line.Id, out var seen))
                    Check(seen == (entry.Id, line.AccountId, line.Amount), "line changed", () => $"{when}: line of entry {entry.Number} changed");
                else
                    _seenLines[line.Id] = (entry.Id, line.AccountId, line.Amount);
            }

            if (entry.ReversesEntryId is { } reversed && entry.Source != JournalEntry.AutoReversalSource)
            {
                var original = byId[reversed];
                var mirror = original.Lines.Select(l => (l.AccountId, -l.Amount)).OrderBy(x => x.AccountId).ThenBy(x => x.Item2);
                Check(mirror.SequenceEqual(entry.Lines.Select(l => (l.AccountId, l.Amount)).OrderBy(x => x.AccountId).ThenBy(x => x.Amount)), "void not a mirror", () => $"{when}: entry {entry.Number}");
                Check(entry.Date == original.Date, "void on another date", () => $"{when}: entry {entry.Number}");
            }

            if (entry.Status == JournalEntryStatus.Voided)
                Check(reversals[entry.Id].Count() == 1, "voided without one reversal", () => $"{when}: entry {entry.Number}");
        }

        Check(_seenLines.Keys.All(lineIds.Contains), "lines gone", () => when);
    }

    private async Task CheckTiesAsync(string when)
    {
        var assetAccounts = (await _db.InDb(db => db.Items.AsNoTracking().Where(i => i.InventoryAssetAccountId != null).Select(i => i.InventoryAssetAccountId!.Value).ToListAsync())).ToHashSet();
        foreach (var asOf in CheckDates)
        {
            var tb = await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(asOf, ReportBasis.Accrual));
            Check(tb.TotalDebits == tb.TotalCredits, "trial balance", () => $"{when}: {asOf}: {tb.TotalDebits} vs {tb.TotalCredits}");
            decimal Net(Func<TrialBalanceLine, bool> which) => tb.Lines.Where(which).Sum(l => l.Debit.Amount - l.Credit.Amount);

            var ar = (await In<ReceivablesService, AgingReport>(s => s.AgingAsync(asOf))).Totals.Total;
            Check(ar == Net(l => l.Type == AccountType.AccountsReceivable), "A/R aging", () => $"{when}: on {asOf} A/R aging {ar}, account {Net(l => l.Type == AccountType.AccountsReceivable)}");
            var ap = (await In<PayablesService, PayablesAgingReport>(s => s.AgingAsync(asOf))).Totals.Total;
            Check(ap == -Net(l => l.Type == AccountType.AccountsPayable), "A/P aging", () => $"{when}: on {asOf} A/P aging {ap}, account {-Net(l => l.Type == AccountType.AccountsPayable)}");

            var stock = await In<InventoryService, IReadOnlyList<StockLevel>>(s => s.StockAsync(asOf));
            var inventory = Net(l => assetAccounts.Contains(l.AccountId));
            Check(stock.Sum(s => s.Value) == inventory, "inventory valuation",
                () => $"{when}: on {asOf} stock at cost {stock.Sum(s => s.Value)} ({string.Join(", ", stock.Select(s => $"{s.Item.Name} {s.Quantity}@{s.Value}"))}), account {inventory}");
            foreach (var level in stock)
            {
                var name = level.Item.Name;
                if (level.Item.SellShort != ShortStock.Allow)
                {
                    Check(level.Quantity >= 0m, $"negative quantity", () => $"{when}: on {asOf} {name} at {level.Quantity} worth {level.Value}");
                    Check(level.Value >= 0m, $"negative value", () => $"{when}: on {asOf} {name} at {level.Quantity} worth {level.Value}");
                }

                // A sale made short takes stock dated later at its real cost (docs/dev/inventory.md), so such an item can show value with none left between the two.
                if (level.Quantity == 0m && level.Item.SellShort != ShortStock.Allow)
                    Check(level.Value == 0m, "value with none left", () => $"{when}: on {asOf} {name} has none left but is worth {level.Value}");
            }

            if (asOf.Year == 2030)
            {
                var places = await In<InventoryService, IReadOnlyList<StockAt>>(s => s.StockByPlaceAsync());
                foreach (var level in stock)
                    Check(places.Where(p => p.Item.Id == level.Item.Id).Sum(p => p.Quantity) == level.Quantity, "stock by place", () => $"{when}: {level.Item.Name}: places {places.Where(p => p.Item.Id == level.Item.Id).Sum(p => p.Quantity)}, all {level.Quantity}");
                foreach (var p in places.Where(p => p.Item.SellShort != ShortStock.Allow))
                    Check(p.Quantity >= 0m, "negative place", () => $"{when}: {p.Item.Name} {p.Quantity} at {p.Place}");
            }

            // Accrual and cash statements balance, and net income is the same on both statements.
            foreach (var basis in new[] { ReportBasis.Accrual, ReportBasis.Cash })
            {
                var sheet = await In<FinancialReports, BalanceSheet>(s => s.BalanceSheetAsync(asOf, basis));
                Check(sheet.IsBalanced, $"balance sheet {basis}", () => $"{when}: {asOf}: assets {sheet.TotalAssets}, liabilities and equity {sheet.TotalLiabilitiesAndEquity}");
                var pl = await In<FinancialReports, ProfitAndLoss>(s => s.ProfitAndLossAsync(Start.AddYears(-1), asOf, basis));
                var income = sheet.Equity.Rows.Where(r => r.Label is "Net income" or "Retained earnings" && r.AccountId is null).Sum(r => r.Amount ?? 0m);
                Check(pl.NetIncome == income, $"net income {basis}", () => $"{when}: {asOf}: P&L {pl.NetIncome}, balance sheet {income}");
                var liability = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(Start, asOf < Start ? Start : asOf, basis));
                foreach (var a in liability.Agencies)
                    if (basis == ReportBasis.Cash)
                        _cashTaxOut = Math.Max(_cashTaxOut, Math.Abs(a.OwedAtStart + a.Tax - a.Paid - a.OwedAtEnd));
                foreach (var a in liability.Agencies)
                    Check(Math.Abs(a.OwedAtStart + a.Tax - a.Paid - a.OwedAtEnd) <= (basis == ReportBasis.Cash ? 0.05m : 0m), $"tax liability {basis}",
                        () => $"{when}: to {asOf} {a.Agency.Name}: start {a.OwedAtStart} + tax {a.Tax} - paid {a.Paid} vs account {a.OwedAtEnd}");
                foreach (var split in new[] { new DateOnly(2026, 2, 15) }.Where(d => basis == ReportBasis.Accrual && d < asOf))
                {
                    var second = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(split, asOf, basis));
                    foreach (var a in second.Agencies)
                        Check(a.OwedAtStart + a.Tax - a.Paid == a.OwedAtEnd, $"tax liability later period {basis}",
                            () => $"{when}: {split} to {asOf} {a.Agency.Name}: start {a.OwedAtStart} + tax {a.Tax} - paid {a.Paid} vs account {a.OwedAtEnd}");
                }
            }

            if (asOf.Year == 2030)
            {
                var cashSheet = await In<TrialBalanceQuery, TrialBalance>(s => s.RunAsync(asOf, ReportBasis.Cash));
                var cashReceivable = cashSheet.Lines.Where(l => l.Type == AccountType.AccountsReceivable).Sum(l => l.Debit.Amount - l.Credit.Amount);
                var unapplied = 0m;
                foreach (var c in _customers)
                {
                    unapplied += (await In<CreditService, IReadOnlyList<AvailableCredit>>(s => s.AvailableAsync(c.Id))).Where(a => a.Kind == CreditKind.Payment).Sum(a => a.Available);
                    var statement = await In<ReceivablesService, CustomerStatement>(s => s.StatementAsync(c.Id, Start.AddDays(30), asOf));
                    var owed = (await In<ReceivablesService, CustomerAging>(s => s.CustomerAgingAsync(c.Id, asOf))).Buckets.Total;
                    Check(statement.ClosingBalance == owed, "statement", () => $"{when}: {c.DisplayName}: statement closes at {statement.ClosingBalance}, aging {owed}");
                    Check(statement.OpeningBalance + statement.Lines.Sum(l => l.Amount) == statement.ClosingBalance, "statement lines", () => $"{when}: {c.DisplayName}");
                }

                Check(cashReceivable == -unapplied, "cash A/R", () => $"{when}: cash-basis A/R {cashReceivable}, money not applied {-unapplied}");
                var cashPayable = cashSheet.Lines.Where(l => l.Type == AccountType.AccountsPayable).Sum(l => l.Debit.Amount - l.Credit.Amount);
                Check(cashPayable == 0m, "cash A/P", () => $"{when}: cash-basis A/P {cashPayable}");
                var waiting = (await In<DepositService, IReadOnlyList<UndepositedItem>>(s => s.UndepositedAsync())).Sum(w => w.Amount);
                Check(waiting == Net(l => l.AccountId == _undeposited.Id), "undeposited funds", () => $"{when}: waiting {waiting}, account {Net(l => l.AccountId == _undeposited.Id)}");
                Check(await _db.InDb(db => db.Invoices.AsNoTracking().Where(i => i.Status == DocumentStatus.Posted).ToListAsync()) is var all && all.All(i => i.Balance >= 0m), "overpaid invoice", () => when);
            }
        }
    }

    /// <summary>Net income and tax collected on the cash basis by each check date before the day.</summary>
    private async Task<List<(DateOnly, decimal, decimal)>> CashFiguresAsync(DateOnly before)
    {
        var figures = new List<(DateOnly, decimal, decimal)>();
        foreach (var date in CheckDates.Where(d => d >= Start && d < before))
        {
            figures.Add((date, (await In<FinancialReports, ProfitAndLoss>(s => s.ProfitAndLossAsync(Start, date, ReportBasis.Cash))).NetIncome,
                (await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(Start, date, ReportBasis.Cash))).Agencies.Sum(a => a.Tax)));
        }

        return figures;
    }

    private async Task<string> StepAsync(int operation, DateOnly date, Random random)
    {
        T Pick<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];
        decimal Cents(int low, int high) => random.Next(low * 100, high * 100) / 100m;
        bool Coin() => random.Next(2) == 0;
        DateOnly Later(DateOnly a) => date < a ? a : date;
        var customer = Pick(_customers);
        var vendor = Pick(_vendors);
        Guid? warehouse = random.Next(3) == 0 ? _east : null;
        Guid? code = random.Next(4) switch { 0 => Guid.Empty, var i => _codes[i - 1] };
        var invoices = await In<ISalesStore, IReadOnlyList<Invoice>>(s => s.ListInvoicesAsync(null, default));
        var posted = invoices.Where(i => i.Status == DocumentStatus.Posted).ToList();
        var open = posted.Where(i => i.Balance > 0m).ToList();
        var bills = await In<IPurchasesStore, IReadOnlyList<Bill>>(s => s.ListBillsAsync(null, default));
        var postedBills = bills.Where(b => b.Status == DocumentStatus.Posted).ToList();
        var openBills = postedBills.Where(b => b.Balance > 0m && b.CanBePaid).ToList();
        IReadOnlyList<Item> sellable = [_fifo, _average, _short, _lot, _serial, _kit, _auto, _bundle];
        IReadOnlyList<Item> buyable = [_fifo, _fifo, _average, _average, _short, _lot, _serial];

        SalesLineDraft StockLine()
        {
            var item = Pick(sellable);
            return new SalesLineDraft(item.Id, null, item == _serial || item == _auto || item == _kit ? 1 : random.Next(1, 5), Cents(5, 60));
        }

        List<SalesLineDraft> SalesLines()
        {
            var lines = new List<SalesLineDraft>();
            for (var i = random.Next(1, 4); i > 0; i--)
                lines.Add(random.Next(4) switch
                {
                    0 => new SalesLineDraft(_consulting.Id, null, random.Next(1, 6), Cents(10, 150)),
                    1 => new SalesLineDraft(_exemptService.Id, null, 1.25m, Cents(10, 90)),
                    _ => StockLine(),
                });
            if (random.Next(3) == 0)
                lines.Add(new SalesLineDraft(null, "Discount", 1m, random.Next(1, 30), SalesLineKind.DiscountPercent));
            else if (random.Next(5) == 0)
                lines.Add(new SalesLineDraft(null, "Off", 1m, Cents(1, 5), SalesLineKind.DiscountAmount));
            return lines;
        }

        string? Lots(Item item, decimal quantity) => item == _lot ? $"L{random.Next(1, 6)}: {quantity:0.####}"
            : item == _serial ? string.Join(", ", Enumerable.Range(0, (int)quantity).Select(_ => $"SN{++_serialNumber}")) : null;

        BillLineDraft Receipt()
        {
            var item = Pick(buyable);
            var quantity = item == _serial ? random.Next(1, 4) : random.Next(1, 25);
            return new BillLineDraft(_supplies.Id, decimal.Round(quantity * Cents(1, 15), 2), ItemId: item.Id, Quantity: quantity, Lots: Lots(item, quantity));
        }

        switch (operation)
        {
            case 0:
            case 1:
            case 40:
            case 41:
            case 42:
                await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(customer.Id, date, SalesLines(), TaxCodeId: code, WarehouseId: warehouse)));
                return "invoice";
            case 2:
            case 3:
            case 43:
            case 44:
            {
                List<BillLineDraft> lines = [Receipt()];
                if (Coin()) lines.Add(Receipt());
                if (Coin()) lines.Add(new BillLineDraft(_supplies.Id, Cents(5, 50)));
                await In<BillService, Bill>(s => s.CreateAsync(new CreateBillCommand(vendor.Id, date, lines, WarehouseId: warehouse)));
                return "bill";
            }
            case 4 or 45 or 46 when open.Count > 0:
            {
                var invoice = Pick(open);
                var amount = Coin() ? invoice.Balance : decimal.Round(invoice.Balance / 3m, 2);
                var discount = random.Next(3) == 0 ? Math.Min(invoice.Balance - amount, 1.11m) : 0m;
                var extra = random.Next(4) == 0 ? 12.34m : 0m;
                await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(invoice.CustomerId, Later(invoice.Date),
                    Coin() ? _undeposited.Id : _checking.Id, [new ApplyToInvoice(invoice.Id, amount, discount)], Amount: amount + extra)));
                return "payment";
            }
            case 5:
            {
                var payments = (await In<ISalesStore, IReadOnlyList<CustomerPayment>>(s => s.ListPaymentsAsync(null, default))).Where(p => p.Status == DocumentStatus.Posted).ToList();
                if (payments.Count == 0) return "nothing";
                await In<PaymentService, CustomerPayment>(s => s.VoidAsync(Pick(payments).Id, "Test"));
                return "void payment";
            }
            case 6 when posted.Count > 0:
                await In<InvoiceService, Invoice>(s => s.VoidAsync(Pick(posted).Id, "Test"));
                return "void invoice";
            case 7 or 47 when posted.Count > 0:
            {
                var invoice = Pick(posted);
                await In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(Coin() ? invoice.Date : date, SalesLines(), "Test", TaxCodeId: Coin() ? null : code, WarehouseId: warehouse)));
                return "change invoice";
            }
            case 8:
            case 9:
            {
                var item = Pick<Item>([_consulting, _exemptService, _fifo, _average, _short, _lot, _kit, _bundle]);
                var quantity = random.Next(1, 3);
                var memo = await In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(customer.Id, date,
                    [new SalesLineDraft(item.Id, null, quantity, Cents(5, 30), Lots: item == _lot ? Lots(item, quantity) : null, WriteOff: random.Next(5) == 0 && item.IsInventory)], TaxCodeId: code, WarehouseId: warehouse)));
                var target = open.FirstOrDefault(i => i.CustomerId == customer.Id);
                if (target is not null && random.Next(3) > 0)
                    await In<CreditService, bool>(async s =>
                    {
                        await s.ApplyAsync(customer.Id, Later(target.Date), [new ApplyCredit(CreditKind.CreditMemo, memo.Id, target.Id, decimal.Round(Math.Min(memo.Total, target.Balance) / random.Next(1, 3), 2))]);
                        return true;
                    });
                return "credit memo";
            }
            case 10:
            {
                var memos = (await In<ISalesStore, IReadOnlyList<CreditMemo>>(s => s.ListCreditMemosAsync(null, default))).Where(m => m.Status == DocumentStatus.Posted).ToList();
                if (memos.Count == 0) return "nothing";
                var memo = Pick(memos);
                if (Coin())
                {
                    await In<CreditService, CreditMemo>(s => s.VoidCreditMemoAsync(memo.Id, "Test"));
                    return "void memo";
                }

                await In<CreditService, CreditMemo>(s => s.ChangeCreditMemoAsync(memo.Id, new ChangeCreditMemoCommand(Coin() ? memo.Date : date, [new SalesLineDraft(Pick<Item>([_consulting, _fifo]).Id, null, 1m, Cents(5, 40))], "Test")));
                return "change memo";
            }
            case 11 or 48 when openBills.Count > 0:
            {
                var bill = Pick(openBills);
                await In<BillPaymentService, IReadOnlyList<BillPayment>>(s => s.PayAsync(new PayBillsCommand(Later(bill.Date), _checking.Id,
                    [new ApplyToBill(bill.Id, Coin() ? bill.Balance : decimal.Round(bill.Balance / 3m, 2))])));
                return "pay bill";
            }
            case 12:
            {
                var payments = (await In<IPurchasesStore, IReadOnlyList<BillPayment>>(s => s.ListPaymentsAsync(null, default))).Where(p => p.Status == DocumentStatus.Posted).ToList();
                if (payments.Count == 0) return "nothing";
                await In<BillPaymentService, BillPayment>(s => s.VoidAsync(Pick(payments).Id, "Test"));
                return "void bill payment";
            }
            case 13 when postedBills.Count > 0:
                await In<BillService, Bill>(s => s.VoidAsync(Pick(postedBills).Id, "Test"));
                return "void bill";
            case 14 when postedBills.Count > 0:
            {
                var bill = Pick(postedBills);
                await In<BillService, Bill>(s => s.ChangeAsync(bill.Id, new ChangeBillCommand(Coin() ? bill.Date : date, Coin() ? [Receipt()] : [new BillLineDraft(_supplies.Id, Cents(20, 200))], "Test", WarehouseId: warehouse)));
                return "change bill";
            }
            case 15:
            {
                var stock = random.Next(2) == 0;
                var credit = await In<VendorCreditService, VendorCredit>(s => s.CreateAsync(new CreateVendorCreditCommand(vendor.Id, date,
                    stock ? [new BillLineDraft(_supplies.Id, Cents(5, 40), ItemId: Pick<Item>([_fifo, _average]).Id, Quantity: random.Next(1, 4))] : [new BillLineDraft(_supplies.Id, Cents(5, 40))])));
                var target = openBills.FirstOrDefault(b => b.VendorId == vendor.Id);
                if (target is not null && random.Next(3) > 0)
                    await In<VendorCreditService, bool>(async s =>
                    {
                        await s.ApplyAsync(vendor.Id, Later(target.Date), [new ApplyVendorCredit(credit.Id, target.Id, Math.Min(credit.Total, target.Balance))]);
                        return true;
                    });
                return stock ? "vendor credit (stock)" : "vendor credit";
            }
            case 16:
            {
                var credits = (await In<IPurchasesStore, IReadOnlyList<VendorCredit>>(s => s.ListVendorCreditsAsync(null, default))).Where(c => c.Status == DocumentStatus.Posted).ToList();
                if (credits.Count == 0) return "nothing";
                await In<VendorCreditService, VendorCredit>(s => s.VoidAsync(Pick(credits).Id, "Test"));
                return "void vendor credit";
            }
            case 17:
            case 18:
            {
                var item = Pick<Item>([_fifo, _average, _short, _lot, _kit]);
                var change = Coin() ? random.Next(1, 10) : -random.Next(1, 4);
                var place = new StockPlace(warehouse, null);
                if (random.Next(5) == 0)
                {
                    await In<InventoryAdjustmentService, InventoryAdjustment>(s => s.CreateAsync(new CreateInventoryAdjustmentCommand(date, [new InventoryAdjustmentLineDraft(item.Id, 0m, ValueChange: -Cents(1, 9))])));
                    return "write-down";
                }

                await In<InventoryAdjustmentService, InventoryAdjustment>(s => s.CreateAsync(new CreateInventoryAdjustmentCommand(date,
                    [new InventoryAdjustmentLineDraft(item.Id, change, change > 0 ? Cents(1, 12) : null, place, change > 0 ? Lots(item, change) : null)])));
                return change > 0 ? "stock in" : "stock out";
            }
            case 19:
            {
                var adjustments = await _db.InDb(db => db.InventoryAdjustments.AsNoTracking().Where(a => a.Status == DocumentStatus.Posted).Select(a => a.Id).ToListAsync());
                if (adjustments.Count == 0) return "nothing";
                await In<InventoryAdjustmentService, InventoryAdjustment>(s => s.VoidAsync(Pick(adjustments), "Test"));
                return "void adjustment";
            }
            case 20 when open.Count > 0:
            {
                var writeOffs = (await In<WriteOffService, IReadOnlyList<BadDebtWriteOff>>(s => s.ListAsync())).Where(w => w.Status == DocumentStatus.Posted).ToList();
                if (writeOffs.Count > 0 && random.Next(3) == 0)
                {
                    await In<WriteOffService, BadDebtWriteOff>(s => s.VoidAsync(Pick(writeOffs).Id, "Test"));
                    return "void write-off";
                }

                var invoice = Pick(open);
                await In<WriteOffService, IReadOnlyList<BadDebtWriteOff>>(s => s.WriteOffAsync(new WriteOffCommand(Later(invoice.Date), [new WriteOffLine(invoice.Id, Coin() ? null : decimal.Round(invoice.Balance / 2m, 2))])));
                return "write off";
            }
            case 21:
            case 49:
            {
                var waiting = (await In<DepositService, IReadOnlyList<UndepositedItem>>(s => s.UndepositedAsync())).OrderBy(_ => random.Next()).Take(random.Next(1, 5)).ToList();
                if (waiting.Count == 0) return "nothing";
                var fee = random.Next(2) == 0 ? new[] { new DepositExtraDraft(_fees.Id, -Cents(0, 2)) } : null;
                await In<DepositService, BankDeposit>(s => s.DepositAsync(new MakeDepositCommand(_checking.Id, Later(waiting.Max(w => w.Date)), waiting.Select(w => (w.Kind, w.Id)).ToList(), Extras: fee?[0].Amount == 0m ? null : fee)));
                return "deposit";
            }
            case 22:
            case 23:
            {
                var receipts = (await In<SalesReceiptService, IReadOnlyList<SalesReceipt>>(s => s.ListAsync())).Where(r => r.Status == DocumentStatus.Posted).ToList();
                if (receipts.Count > 0 && random.Next(4) == 0)
                {
                    await In<SalesReceiptService, SalesReceipt>(s => s.VoidAsync(Pick(receipts).Id, "Test"));
                    return "void receipt";
                }

                if (receipts.Count > 0 && random.Next(4) == 0)
                {
                    var r = Pick(receipts);
                    await In<SalesReceiptService, SalesReceipt>(s => s.ChangeAsync(r.Id, new ChangeSalesReceiptCommand(Coin() ? r.Date : date, SalesLines(), "Test", r.CustomerId, WarehouseId: warehouse)));
                    return "change receipt";
                }

                await In<SalesReceiptService, SalesReceipt>(s => s.CreateAsync(new CreateSalesReceiptCommand(Coin() ? customer.Id : null, date, Coin() ? _undeposited.Id : _checking.Id, SalesLines(), TaxCodeId: code, WarehouseId: warehouse)));
                return "sales receipt";
            }
            case 24:
            case 25:
            {
                var transfers = (await In<StockTransferService, IReadOnlyList<StockTransfer>>(s => s.ListAsync())).Where(t => t.Status == DocumentStatus.Posted).ToList();
                if (transfers.Count > 0 && random.Next(4) == 0)
                {
                    await In<StockTransferService, StockTransfer>(s => s.VoidAsync(Pick(transfers).Id, "Test"));
                    return "void transfer";
                }

                var (from, to) = Coin() ? ((Guid?)null, _east) : (_east, null);
                await In<StockTransferService, StockTransfer>(s => s.CreateAsync(new CreateStockTransferCommand(date, [new StockTransferLineDraft(Pick<Item>([_fifo, _average, _short, _kit]).Id, random.Next(1, 6), new StockPlace(from, null), new StockPlace(to, null))])));
                return "transfer";
            }
            case 26:
            case 27:
            {
                var builds = (await In<AssemblyBuildService, IReadOnlyList<AssemblyBuild>>(s => s.ListAsync())).Where(t => t.Status == DocumentStatus.Posted).ToList();
                if (builds.Count > 0 && random.Next(4) == 0)
                {
                    await In<AssemblyBuildService, AssemblyBuild>(s => s.VoidAsync(Pick(builds).Id, "Test"));
                    return "void build";
                }

                await In<AssemblyBuildService, AssemblyBuild>(s => s.CreateAsync(new BuildAssemblyCommand(Coin() ? _kit.Id : _auto.Id, random.Next(1, 5), date, WarehouseId: warehouse)));
                return "build";
            }
            case 28 or 29:
            {
                var landed = (await In<LandedCostService, IReadOnlyList<LandedCost>>(s => s.ListAsync())).Where(t => t.Status == DocumentStatus.Posted).ToList();
                if (landed.Count > 0 && random.Next(4) == 0)
                {
                    await In<LandedCostService, LandedCost>(s => s.VoidAsync(Pick(landed).Id, "Test"));
                    return "void landed";
                }

                var candidates = await In<LandedCostService, IReadOnlyList<LandedCostCandidate>>(s => s.CandidatesAsync());
                if (candidates.Count == 0) return "nothing";
                var chosen = candidates.OrderBy(_ => random.Next()).Take(random.Next(1, 3)).ToList();
                await In<LandedCostService, LandedCost>(s => s.CreateAsync(new CreateLandedCostCommand(Later(chosen.Max(c => c.Bill.Date)), Cents(1, 40), chosen.Select(c => c.Bill.Id).ToList(),
                    Coin() ? LandedCostMethod.ByValue : LandedCostMethod.ByQuantity, _supplies.Id)));
                return "landed cost";
            }
            case 30:
            case 31:
            case 32:
            {
                var retainers = (await In<RetainerService, IReadOnlyList<Retainer>>(s => s.ListAsync())).Where(r => r.Status == DocumentStatus.Posted).ToList();
                if (retainers.Count == 0 || random.Next(3) == 0)
                {
                    await In<RetainerService, Retainer>(s => s.ReceiveAsync(new ReceiveRetainerCommand(customer.Id, date, Coin() ? _undeposited.Id : _checking.Id, Cents(20, 300))));
                    return "retainer";
                }

                var retainer = Pick(retainers);
                switch (random.Next(5))
                {
                    case 0:
                        await In<RetainerService, Retainer>(s => s.VoidAsync(retainer.Id, "Test"));
                        return "void retainer";
                    case 1:
                        await In<RetainerService, RetainerRefund>(s => s.RefundAsync(retainer.Id, new RefundRetainerCommand(Later(retainer.Date), _checking.Id, 5m)));
                        return "refund retainer";
                    case 2 when retainer.Applications.Any(a => !a.IsVoided):
                        await In<RetainerService, Retainer>(s => s.VoidApplicationAsync(retainer.Id, retainer.Applications.First(a => !a.IsVoided).Id, "Test"));
                        return "void retainer application";
                    default:
                        var target = open.FirstOrDefault(i => i.CustomerId == retainer.CustomerId);
                        if (target is null) return "nothing";
                        await In<RetainerService, RetainerApplication>(s => s.ApplyAsync(retainer.Id, new ApplyRetainerCommand(target.Id, Later(target.Date > retainer.Date ? target.Date : retainer.Date))));
                        return "apply retainer";
                }
            }
            case 33:
            case 34:
            {
                var deposits = (await In<VendorDepositService, IReadOnlyList<VendorDepositBalance>>(s => s.ListAsync())).Where(d => d.Deposit.Status == DocumentStatus.Posted).ToList();
                if (deposits.Count == 0 || random.Next(3) == 0)
                {
                    await In<VendorDepositService, VendorDeposit>(s => s.CreateAsync(new CreateVendorDepositCommand(vendor.Id, date, Cents(20, 200), _checking.Id)));
                    return "vendor deposit";
                }

                var deposit = Pick(deposits);
                switch (random.Next(4))
                {
                    case 0:
                        await In<VendorDepositService, VendorDeposit>(s => s.VoidAsync(deposit.Deposit.Id, "Test"));
                        return "void vendor deposit";
                    case 1:
                        await In<VendorDepositService, VendorDepositRefund>(s => s.RefundAsync(deposit.Deposit.Id, new RefundVendorDepositCommand(Later(deposit.Deposit.Date), 3m, _checking.Id)));
                        return "refund vendor deposit";
                    default:
                        var target = openBills.FirstOrDefault(b => b.VendorId == deposit.Deposit.VendorId);
                        if (target is null || deposit.Remaining <= 0m) return "nothing";
                        await In<VendorDepositService, IReadOnlyList<BillPayment>>(s => s.ApplyAsync(deposit.Deposit.Id, Later(target.Date > deposit.Deposit.Date ? target.Date : deposit.Deposit.Date),
                            [new ApplyToBill(target.Id, Math.Min(deposit.Remaining, target.Balance))]));
                        return "apply vendor deposit";
                }
            }
            case 35:
            case 36:
            case 50:
            {
                var estimates = (await In<EstimateService, IReadOnlyList<Estimate>>(s => s.ListAsync())).Where(e => e.Status != EstimateStatus.Closed).ToList();
                if (estimates.Count == 0 || random.Next(3) == 0)
                {
                    await In<EstimateService, Estimate>(s => s.CreateAsync(new SaveEstimateCommand(customer.Id, date, SalesLines(), TaxCodeId: code)));
                    return "estimate";
                }

                var estimate = Pick(estimates);
                await In<EstimateService, Invoice>(s => s.ProgressInvoiceAsync(estimate.Id, new InvoiceFromSourceCommand(Later(estimate.Date), Percent: Coin() ? 33.3m : null, RetainagePercent: Coin() ? 10m : null)));
                return "progress invoice";
            }
            case 37:
            {
                var estimates = (await In<EstimateService, IReadOnlyList<Estimate>>(s => s.ListAsync())).ToList();
                if (estimates.Count == 0) return "nothing";
                await In<EstimateService, Invoice>(s => s.BillRetainageAsync(Pick(estimates).Id, date));
                return "bill retainage";
            }
            case 38:
            {
                var payments = (await In<ISalesStore, IReadOnlyList<CustomerPayment>>(s => s.ListPaymentsAsync(null, default))).Where(p => p.Status == DocumentStatus.Posted).ToList();
                if (payments.Count == 0) return "nothing";
                var payment = Pick(payments);
                if (payment.ReturnEntryId is not null)
                {
                    await In<PaymentService, CustomerPayment>(s => s.UndoReturnAsync(payment.Id, "Test"));
                    return "undo returned payment";
                }

                await In<PaymentService, CustomerPayment>(s => s.ReturnAsync(payment.Id, Later(payment.Date), Coin() ? 25m : 0m, null, "NSF"));
                return "payment returned";
            }
            case 39:
            case 51:
            {
                var credits = await In<CreditService, IReadOnlyList<AvailableCredit>>(s => s.AvailableAsync(customer.Id));
                if (credits.Count == 0) return "nothing";
                var credit = Pick(credits);
                await In<CreditService, CustomerRefund>(s => s.RefundAsync(new RefundCreditCommand(credit.Kind, credit.Id, Later(credit.Date), _checking.Id, Coin() ? credit.Available : decimal.Round(credit.Available / 2m, 2))));
                return "refund credit";
            }
            case 52:
            {
                await In<LateFeeService, IReadOnlyList<Invoice>>(s => s.ChargeAsync(date));
                return "late fees";
            }
            case 53:
            case 54:
            {
                var paid = (await In<SalesTaxPaymentService, IReadOnlyList<SalesTaxPayment>>(s => s.ListAsync())).Where(p => p.Status == DocumentStatus.Posted).ToList();
                if (paid.Count > 0 && random.Next(3) == 0)
                {
                    await In<SalesTaxPaymentService, SalesTaxPayment>(s => s.VoidAsync(Pick(paid).Id, "Test"));
                    return "void tax payment";
                }

                var agency = Pick(_agencies);
                var owed = (await In<SalesTaxPaymentService, IReadOnlyDictionary<Guid, decimal>>(s => s.OwedAsync(date))).GetValueOrDefault(agency.Id);
                if (owed <= 1m) return "nothing";
                await In<SalesTaxPaymentService, SalesTaxPayment>(s => s.PayAsync(new PaySalesTaxCommand(agency.Id, date, _checking.Id, owed, Coin() ? 0m : -0.37m, _supplies.Id)));
                return "pay sales tax";
            }
            case 55:
            {
                var payments = (await In<ISalesStore, IReadOnlyList<CustomerPayment>>(s => s.ListPaymentsAsync(null, default))).Where(p => p.Status == DocumentStatus.Posted).ToList();
                if (payments.Count == 0) return "nothing";
                var payment = Pick(payments);
                var target = open.FirstOrDefault(i => i.CustomerId == payment.CustomerId);
                if (target is null) return "nothing";
                await In<PaymentService, CustomerPayment>(s => s.ChangeAsync(payment.Id, new ChangePaymentCommand(Coin() ? payment.Date : Later(target.Date), [new ApplyToInvoice(target.Id, Math.Min(target.Balance, payment.Amount))], "Test", Amount: payment.Amount)));
                return "change payment";
            }
            case 56:
            {
                var payments = (await In<IPurchasesStore, IReadOnlyList<BillPayment>>(s => s.ListPaymentsAsync(null, default))).Where(p => p.Status == DocumentStatus.Posted).ToList();
                if (payments.Count == 0) return "nothing";
                var payment = Pick(payments);
                var target = openBills.FirstOrDefault(b => b.VendorId == payment.VendorId);
                if (target is null) return "nothing";
                await In<BillPaymentService, BillPayment>(s => s.ChangeAsync(payment.Id, new ChangeBillPaymentCommand(Coin() ? payment.Date : Later(target.Date), [new ApplyToBill(target.Id, Math.Min(target.Balance, 10m))], "Test")));
                return "change bill payment";
            }
            case 57:
            {
                var credits = await In<CreditService, IReadOnlyList<AvailableCredit>>(s => s.AvailableAsync(customer.Id));
                var target = open.FirstOrDefault(i => i.CustomerId == customer.Id);
                if (credits.Count == 0 || target is null) return "nothing";
                var credit = Pick(credits);
                var on = Later(credit.Date > target.Date ? credit.Date : target.Date);
                // Credit memos count on cash basis from the day they're applied (more of one already on the invoice keeps its first date).
                var fresh = credit.Kind == CreditKind.CreditMemo
                    && (await In<ISalesStore, IReadOnlyList<CreditMemo>>(s => s.FindCreditMemosAsync([credit.Id], default))).Single().Applications.All(a => a.InvoiceId != target.Id);
                var before = fresh ? await CashFiguresAsync(on) : [];
                await _db.InScope(sp => sp.GetRequiredService<CreditService>().ApplyAsync(customer.Id, on, [new ApplyCredit(credit.Kind, credit.Id, target.Id, Math.Min(credit.Available, target.Balance))]));
                if (fresh)
                    Check(before.SequenceEqual(await CashFiguresAsync(on)), "credit changed cash figures before it", () => $"credit applied on {on} to invoice {target.Number}");
                return "apply credit";
            }
            case 58:
            {
                var deposits = (await In<DepositService, IReadOnlyList<BankDeposit>>(s => s.ListAsync())).Where(d => d.Status == DocumentStatus.Posted).ToList();
                if (deposits.Count == 0) return "nothing";
                await In<DepositService, BankDeposit>(s => s.VoidAsync(Pick(deposits).Id, "Test"));
                return "void deposit";
            }
            case 59:
            {
                if (posted.Count == 0) return "nothing";
                var invoice = Pick(posted);
                var returnable = await In<ReturnService, IReadOnlyList<ReturnableLine>>(s => s.ReturnableAsync(invoice.Id));
                var line = returnable.FirstOrDefault(r => r.Returnable >= 1m && r.Line.ItemId is not null && r.Line.ItemId != _serial.Id && r.Line.ItemId != _lot.Id);
                if (line is null) return "nothing";
                var made = await In<ReturnService, ReturnAuthorization>(s => s.CreateAsync(new SaveReturnCommand(invoice.CustomerId, invoice.Date,
                    [new SalesLineDraft(line.Line.ItemId, null, 1m, line.Line.Rate)], "Test", invoice.Id)));
                await In<ReturnService, CreditMemo>(s => s.ReceiveAsync(made.Id, new ReceiveReturnCommand(Later(invoice.Date))));
                return "return from invoice";
            }
            case 60:
            {
                var order = await In<PurchaseOrderService, PurchaseOrder>(s => s.CreateAsync(new SavePurchaseOrderCommand(vendor.Id, date,
                    [new PurchaseOrderLineDraft(Pick<Item>([_fifo, _average, _short]).Id, null, null, random.Next(4, 12), Cents(1, 12))], WarehouseId: warehouse)));
                var number = order.Lines[0].LineNumber;
                await In<PurchaseOrderService, int>(s => s.ReceiveAsync(order.Id, new ReceiveGoodsCommand(date.AddDays(random.Next(0, 9)), [new ReceiveLine(number, 3m)])));
                if (Coin())
                    await In<PurchaseOrderService, Bill>(s => s.CreateBillAsync(order.Id, new BillFromOrderCommand(date.AddDays(random.Next(0, 12)), Lines: [new BillOrderLine(number, 3m, Cents(1, 12))])));
                return "purchase order";
            }
            case 61:
            {
                var item = Pick<Item>([_fifo, _average, _short, _kit]);
                await In<InventoryAdjustmentService, InventoryAdjustment?>(s => s.CountAsync(new InventoryCountCommand(date, [new CountedItem(item.Id, random.Next(0, 12))], warehouse)));
                return "count";
            }
            default:
                return "nothing";
        }
    }
}
