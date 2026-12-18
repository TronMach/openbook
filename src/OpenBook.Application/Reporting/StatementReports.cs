using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Reporting;
using OpenBook.Domain.Segments;

namespace OpenBook.Application.Reporting;

/// <param name="Amount">The cash effect: positive when the change brought cash in.</param>
public sealed record CashFlowLine(Guid AccountId, string Label, decimal Amount);

/// <summary>Indirect method: net income adjusted by the change in every balance sheet account except cash.</summary>
public sealed record CashFlowStatement(
    DateOnly From,
    DateOnly To,
    ReportBasis Basis,
    decimal NetIncome,
    IReadOnlyList<CashFlowLine> Operating,
    IReadOnlyList<CashFlowLine> Investing,
    IReadOnlyList<CashFlowLine> Financing,
    decimal CashAtStart,
    decimal CashAtEnd)
{
    public decimal NetOperating => NetIncome + Operating.Sum(l => l.Amount);
    public decimal NetInvesting => Investing.Sum(l => l.Amount);
    public decimal NetFinancing => Financing.Sum(l => l.Amount);
    public decimal NetChange => NetOperating + NetInvesting + NetFinancing;
}

/// <param name="Amount">Income credit-positive, deductions debit-positive.</param>
public sealed record TaxSummaryAccount(Guid AccountId, string Name, decimal Amount);

/// <param name="Line">Null for accounts not assigned to a tax line.</param>
public sealed record TaxSummaryLine(TaxLine? Line, IReadOnlyList<TaxSummaryAccount> Accounts)
{
    public decimal Total => Accounts.Sum(a => a.Amount);
}

public sealed record TaxSummary(DateOnly From, DateOnly To, ReportBasis Basis, TaxForm Form, IReadOnlyList<TaxSummaryLine> Lines, TaxSummaryLine Unassigned)
{
    /// <summary>Page 1 income: Schedule K items aside.</summary>
    public decimal Income => Lines.Where(l => l.Line!.IsIncome && !l.Line.SeparatelyStated).Sum(l => l.Total);

    /// <summary>Page 1 deductions, meals in full (the summary takes half off): Schedule K items and what isn't deductible aside.</summary>
    public decimal Deductions => Lines.Where(l => !l.Line!.IsIncome && !l.Line.SeparatelyStated && l.Line.Key != TaxLines.NonDeductibleKey).Sum(l => l.Total);
}

/// <summary>Statements beyond <see cref="FinancialReports"/>: comparisons, cash flow, budget vs. actual and the tax summary.</summary>
public sealed class StatementReports(ReportLedger ledger, AccountService accounts, ICompanyStore companies, IReportingStore store, Projects.IProjectStore projects)
{
    public async Task<ReportTable> ProfitAndLossAsync(
        DateOnly from, DateOnly to, ReportBasis? basis = null, Comparison comparison = Comparison.None, SegmentFilter? filter = null, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reportBasis = basis ?? company.DefaultReportBasis;
        var chart = await accounts.GetChartAsync(ct);
        var periods = Comparisons.Columns(from, to, comparison);
        // Only sums by account and date are needed: on accrual the database adds them up (S1-3).
        var lines = await ledger.PeriodTotalsAsync(reportBasis, periods.Min(p => p.From), periods.Max(p => p.To), filter, ct);
        var segments = await ledger.DescribeAsync(filter, ct);

        var amounts = periods.Select(p => FinancialReports.Sum(lines.Where(l => l.Date >= p.From && l.Date <= p.To))).ToList();
        var show = Active(amounts);
        var columns = periods.Select((p, i) => new StatementColumn<ProfitAndLoss>(
            p.Label, FinancialReports.BuildProfitAndLoss(p.From, p.To, reportBasis, chart, amounts[i], show), p.From, p.To)).ToList();
        var derived = DerivedColumn.For(comparison);

        return new ReportTable(
            "Profit and loss",
            [company.Name, $"{Comparisons.Describe(from, to)} · {Describe(reportBasis)}" + (segments is null ? "" : $" · {segments}")],
            StatementTables.Columns("", columns, derived),
            StatementTables.ProfitAndLoss(columns, derived),
            reportBasis);
    }

    /// <summary>
    /// The profit and loss with a column for each class (or location) that has income or expenses in the period,
    /// one for lines without one, and the total. Subsegments have columns of their own.
    /// </summary>
    public async Task<ReportTable> ProfitAndLossBySegmentAsync(DateOnly from, DateOnly to, SegmentKind kind, ReportBasis? basis = null, CancellationToken ct = default)
    {
        if (kind == SegmentKind.Tag)
            throw new DomainException("report.segment_kind", "Tags filter reports; they don't split them.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reportBasis = basis ?? company.DefaultReportBasis;
        var chart = await accounts.GetChartAsync(ct);
        var lines = (await ledger.LinesAsync(reportBasis, from, to, ct)).Where(l => !chart.Get(l.AccountId).Type.IsBalanceSheet()).ToList();
        // Guid.Empty stands for lines without one.
        Guid Of(LedgerLine l) => (kind == SegmentKind.Class ? l.ClassId : l.LocationId) ?? Guid.Empty;

        var names = await ledger.SegmentNamesAsync(ct);
        var groups = lines.GroupBy(Of).ToDictionary(g => g.Key, g => FinancialReports.Sum(g));
        var keys = groups.Keys.Where(k => k != Guid.Empty).OrderBy(k => names.GetValueOrDefault(k), StringComparer.CurrentCultureIgnoreCase).ToList();
        if (groups.ContainsKey(Guid.Empty))
            keys.Add(Guid.Empty);
        var total = FinancialReports.Sum(lines);
        var show = Active([.. groups.Values, total]);
        var columns = keys
            .Select(k => new StatementColumn<ProfitAndLoss>(
                k != Guid.Empty ? names.GetValueOrDefault(k) ?? "?" : SegmentRules.NotSpecified,
                FinancialReports.BuildProfitAndLoss(from, to, reportBasis, chart, groups[k], show), from, to, Drill: false))
            .Append(new StatementColumn<ProfitAndLoss>("Total", FinancialReports.BuildProfitAndLoss(from, to, reportBasis, chart, total, show), from, to))
            .ToList();
        var what = kind == SegmentKind.Class ? "class" : company.LocationLabel.ToLowerInvariant();

        return new ReportTable(
            $"Profit and loss by {what}",
            [company.Name, $"{Comparisons.Describe(from, to)} · {Describe(reportBasis)}"],
            StatementTables.Columns("", columns, []),
            StatementTables.ProfitAndLoss(columns, []),
            reportBasis,
            $"Each column is the {what} on the line, including its own subsegments as columns of their own. Account names in the Total column open the general ledger.");
    }

    public async Task<ReportTable> BalanceSheetAsync(DateOnly asOf, ReportBasis? basis = null, Comparison comparison = Comparison.None, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reportBasis = basis ?? company.DefaultReportBasis;
        var chart = await accounts.GetChartAsync(ct);
        static DateOnly MonthEnd(DateOnly d) => new DateOnly(d.Year, d.Month, 1).AddMonths(1).AddDays(-1);
        var isMonthEnd = asOf == MonthEnd(asOf);
        DateOnly[] dates = comparison switch
        {
            Comparison.None => [asOf],
            Comparison.PreviousPeriod => [asOf, isMonthEnd ? MonthEnd(asOf.AddMonths(-1)) : asOf.AddMonths(-1)],
            Comparison.PreviousYear => [asOf, isMonthEnd ? MonthEnd(asOf.AddYears(-1)) : asOf.AddYears(-1)],
            _ => throw new DomainException("report.compare_invalid", "The balance sheet compares with the previous month or year."),
        };

        // A balance sheet needs totals only (before each date's fiscal year, and in it): on the accrual basis the
        // database adds them up per column; on cash, one read serves every column.
        var columnLines = new List<IReadOnlyList<LedgerLine>>();
        if (reportBasis == ReportBasis.Accrual)
        {
            foreach (var d in dates)
                columnLines.Add(await ledger.TotalsAsync(reportBasis, company.FiscalYearStart(d), d, ct));
        }
        else
        {
            var lines = await ledger.LinesSinceAsync(reportBasis, dates.Min(d => company.FiscalYearStart(d)), asOf, ct: ct);
            columnLines.AddRange(dates.Select(d => lines.Where(l => l.Date <= d).ToList()));
        }
        var show = Active(columnLines.Select(FinancialReports.Sum).ToList());
        var columns = dates.Select((d, i) => new StatementColumn<BalanceSheet>(
            $"{d:MMM d, yyyy}", FinancialReports.BuildBalanceSheet(d, reportBasis, company.FiscalYearStart(d), chart, columnLines[i], show), null, d)).ToList();
        var derived = DerivedColumn.For(comparison);

        return new ReportTable(
            "Balance sheet",
            [company.Name, $"As of {asOf:MMM d, yyyy} · {Describe(reportBasis)}"],
            StatementTables.Columns("", columns, derived),
            StatementTables.BalanceSheet(columns, derived),
            reportBasis,
            "Retained earnings is net income from before each date's fiscal year; net income is that fiscal year's so far.");
    }

    /// <summary>
    /// Cash is the Bank accounts. Operating: net income plus the change in A/R, other current assets, A/P,
    /// credit cards and other current liabilities. Investing: fixed and other assets. Financing: long-term
    /// liabilities and equity.
    /// </summary>
    public async Task<CashFlowStatement> CashFlowAsync(DateOnly from, DateOnly to, ReportBasis? basis = null, CancellationToken ct = default)
    {
        if (to < from)
            throw new DomainException("report.range_invalid", "The start date is after the end date.");
        var reportBasis = basis ?? (await companies.GetRequiredCompanyAsync(ct)).DefaultReportBasis;
        var chart = await accounts.GetChartAsync(ct);
        var lines = await ledger.LinesSinceAsync(reportBasis, from, to, ct: ct);
        var period = FinancialReports.Sum(lines.Where(l => l.Date >= from));

        var operating = new List<CashFlowLine>();
        var investing = new List<CashFlowLine>();
        var financing = new List<CashFlowLine>();
        var netIncome = 0m;
        foreach (var (account, _) in chart.Ordered())
        {
            var change = period.GetValueOrDefault(account.Id);
            if (change == 0m)
                continue;
            if (!account.Type.IsBalanceSheet())
            {
                netIncome -= change;
                continue;
            }

            var target = account.Type switch
            {
                AccountType.Bank => null,
                AccountType.FixedAsset or AccountType.OtherAsset => investing,
                AccountType.LongTermLiability or AccountType.Equity => financing,
                _ => operating,
            };
            target?.Add(new CashFlowLine(account.Id, chart.FullName(account.Id), -change));
        }

        var bank = chart.All.Where(a => a.Type == AccountType.Bank).Select(a => a.Id).ToHashSet();
        var cashAtStart = lines.Where(l => l.Date < from && bank.Contains(l.AccountId)).Sum(l => l.Amount);
        var cashAtEnd = lines.Where(l => bank.Contains(l.AccountId)).Sum(l => l.Amount);
        return new CashFlowStatement(from, to, reportBasis, netIncome, operating, investing, financing, cashAtStart, cashAtEnd);
    }

    public async Task<ReportTable> CashFlowTableAsync(DateOnly from, DateOnly to, ReportBasis? basis = null, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var cf = await CashFlowAsync(from, to, basis, ct);
        var rows = new List<ReportTableRow>();
        ReportTableRow Line(CashFlowLine l) =>
            new([new ReportCell(l.Label, new ReportLink("account", l.AccountId) { From = from, To = to }), l.Amount], 1);

        rows.Add(Row.Section("Operating activities", 2));
        rows.Add(new ReportTableRow(["Net income", cf.NetIncome], 1));
        if (cf.Operating.Count > 0)
        {
            rows.Add(new ReportTableRow(["Adjustments to reconcile net income to net cash from operations", ReportCell.Empty], 1));
            rows.AddRange(cf.Operating.Select(l => Line(l) with { Depth = 2 }));
        }

        rows.Add(new ReportTableRow(["Net cash provided by operating activities", cf.NetOperating], 0, ReportRowStyle.Subtotal));
        foreach (var (title, items, total) in new[] { ("Investing activities", cf.Investing, cf.NetInvesting), ("Financing activities", cf.Financing, cf.NetFinancing) })
        {
            if (items.Count == 0)
                continue;
            rows.Add(Row.Section(title, 2));
            rows.AddRange(items.Select(Line));
            rows.Add(new ReportTableRow([$"Net cash provided by {title.ToLowerInvariant()}", total], 0, ReportRowStyle.Subtotal));
        }

        rows.Add(new ReportTableRow(["Net change in cash", cf.NetChange], 0, ReportRowStyle.Total));
        rows.Add(Row.Of("Cash at beginning of period", cf.CashAtStart));
        rows.Add(new ReportTableRow(["Cash at end of period", cf.CashAtEnd], 0, ReportRowStyle.Total));

        return new ReportTable(
            "Statement of cash flows",
            [company.Name, $"{Comparisons.Describe(from, to)} · {Describe(cf.Basis)}"],
            [new(""), new("Amount", ColumnFormat.Money)],
            rows,
            cf.Basis,
            "Cash is the balance of Bank accounts. Increases in assets use cash; increases in liabilities and equity provide it.");
    }

    /// <param name="fromPeriod">First month of the budget's fiscal year to include (1–12).</param>
    public async Task<ReportTable> BudgetVsActualAsync(Guid budgetId, int fromPeriod = 1, int toPeriod = Budget.Periods, ReportBasis? basis = null, CancellationToken ct = default)
    {
        var budget = await store.GetBudgetAsync(budgetId, ct) ?? throw new EntityNotFoundException("budget", budgetId);
        if (fromPeriod < 1 || toPeriod > Budget.Periods || fromPeriod > toPeriod)
            throw new DomainException("budget.period_invalid", "Choose months within the budget's year, first to last.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reportBasis = basis ?? company.DefaultReportBasis;
        var chart = await accounts.GetChartAsync(ct);
        var from = budget.PeriodStart(fromPeriod);
        var to = budget.PeriodStart(toPeriod).AddMonths(1).AddDays(-1);

        var filter = new SegmentFilter(budget.ClassId, budget.LocationId);
        var actual = FinancialReports.Sum(await ledger.LinesAsync(reportBasis, from, to, filter, ct));
        var segments = await ledger.DescribeAsync(filter, ct);
        var budgeted = budget.Lines
            .Where(l => l.Period >= fromPeriod && l.Period <= toPeriod && chart.Find(l.AccountId) is not null)
            .GroupBy(l => l.AccountId)
            .ToDictionary(g => g.Key, g => (chart.Get(g.Key).Type.IsDebitNormal() ? 1m : -1m) * g.Sum(l => l.Amount));
        var show = Active([actual, budgeted]);
        List<StatementColumn<ProfitAndLoss>> columns =
        [
            new("Actual", FinancialReports.BuildProfitAndLoss(from, to, reportBasis, chart, actual, show), from, to),
            new("Budget", FinancialReports.BuildProfitAndLoss(from, to, reportBasis, chart, budgeted, show), from, to, Drill: false),
        ];
        List<DerivedColumn> derived = [DerivedColumn.Change("Over budget"), DerivedColumn.PercentOf("% of budget")];

        return new ReportTable(
            "Budget vs. actual",
            [company.Name, $"{budget.Name} · {Comparisons.Describe(from, to)} · {Describe(reportBasis)}" + (segments is null ? "" : $" · {segments}")],
            StatementTables.Columns("", columns, derived),
            StatementTables.ProfitAndLoss(columns, derived),
            reportBasis,
            "Over budget is actual less budget: for income, a positive figure is good news; for expenses, it's overspending.");
    }

    /// <summary>
    /// The board's page: each class with a budget for the fiscal year holding the date, side by side, year to date against
    /// budget, then those totalled, the year's budget and what's left of it. Budget to date counts whole months.
    /// </summary>
    public async Task<ReportTable> BudgetByClassAsync(DateOnly asOf, ReportBasis? basis = null, CancellationToken ct = default)
    {
        var budgets = (await store.ListBudgetsAsync(ct))
            .Where(b => b.ClassId is not null && b.LocationId is null && b.FiscalYearStart <= asOf && asOf <= b.FiscalYearEnd)
            .OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reportBasis = basis ?? company.DefaultReportBasis;
        if (budgets.Count == 0)
            return new ReportTable("Budget by program", [company.Name], [new("")], [new(["No budget for this fiscal year is for a class. Make one for each program under Budgets."])], reportBasis);
        var chart = await accounts.GetChartAsync(ct);
        var from = budgets.Min(b => b.FiscalYearStart);

        Dictionary<Guid, decimal> Budgeted(Budget budget, int through) => budget.Lines
            .Where(l => l.Period <= through && chart.Find(l.AccountId) is not null)
            .GroupBy(l => l.AccountId)
            .ToDictionary(g => g.Key, g => (chart.Get(g.Key).Type.IsDebitNormal() ? 1m : -1m) * g.Sum(l => l.Amount));
        static void Add(Dictionary<Guid, decimal> total, IReadOnlyDictionary<Guid, decimal> part)
        {
            foreach (var (account, amount) in part)
                total[account] = total.GetValueOrDefault(account) + amount;
        }

        var parts = new List<(string Label, IReadOnlyDictionary<Guid, decimal> Amounts, bool Drill)>();
        Dictionary<Guid, decimal> allActual = [], allBudget = [], allYear = [];
        // A class counts once in the total, though it has two budgets or its parent has one as well.
        var counted = new HashSet<Guid?>();
        foreach (var budget in budgets)
        {
            var months = (asOf.Year - budget.FiscalYearStart.Year) * 12 + asOf.Month - budget.FiscalYearStart.Month + 1;
            var lines = await ledger.LinesAsync(reportBasis, budget.FiscalYearStart, asOf, new SegmentFilter(budget.ClassId), ct);
            var actual = FinancialReports.Sum(lines);
            var toDate = Budgeted(budget, months);
            parts.Add(($"{budget.Name}: actual", actual, false));
            parts.Add(($"{budget.Name}: budget", toDate, false));
            Add(allActual, FinancialReports.Sum(lines.Where(l => !counted.Contains(l.ClassId))));
            counted.UnionWith(lines.Select(l => l.ClassId));
            Add(allBudget, toDate);
            Add(allYear, Budgeted(budget, Budget.Periods));
        }

        parts.Add(("Total actual", allActual, false));
        parts.Add(("Total budget to date", allBudget, false));
        parts.Add(("Budget for the year", allYear, false));
        var show = Active([.. parts.Select(p => p.Amounts)]);
        var columns = parts.Select(p => new StatementColumn<ProfitAndLoss>(p.Label, FinancialReports.BuildProfitAndLoss(from, asOf, reportBasis, chart, p.Amounts, show), from, asOf, Drill: p.Drill)).ToList();
        List<DerivedColumn> derived = [new(new ReportColumn("Left of the year", ColumnFormat.Money), a => (a[^1] ?? 0m) - (a[^3] ?? 0m))];

        return new ReportTable(
            "Budget by program",
            [company.Name, $"{Comparisons.Describe(from, asOf)} · {Describe(reportBasis)}"],
            StatementTables.Columns("", columns, derived),
            StatementTables.ProfitAndLoss(columns, derived),
            reportBasis,
            "Each column is a budget for one class, with that class and its subclasses' actual figures. A class with no budget isn't here, so the totals are the budgeted programs'; a class under two budgets counts once in the total actual.");
    }

    /// <summary>
    /// Profit and loss amounts totalled by tax return line. A subaccount without a line of its own goes on its
    /// nearest parent's line.
    /// </summary>
    public async Task<TaxSummary> TaxSummaryAsync(DateOnly from, DateOnly to, ReportBasis? basis = null, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var reportBasis = basis ?? company.DefaultReportBasis;
        var chart = await accounts.GetChartAsync(ct);
        var amounts = FinancialReports.Sum(await ledger.LinesAsync(reportBasis, from, to, ct));

        TaxLine? LineOf(Account a) => TaxLines.Find(a.TaxLineKey) ?? (a.ParentId is { } p && chart.Find(p) is { } parent ? LineOf(parent) : null);
        var mapped = new Dictionary<string, List<TaxSummaryAccount>>();
        var unassigned = new List<TaxSummaryAccount>();
        foreach (var (account, _) in chart.Ordered())
        {
            var amount = amounts.GetValueOrDefault(account.Id);
            if (amount == 0m || account.Type.IsBalanceSheet())
                continue;
            var line = LineOf(account);
            var credit = line?.IsIncome ?? !account.Type.IsDebitNormal();
            var row = new TaxSummaryAccount(account.Id, chart.FullName(account.Id), credit ? -amount : amount);
            if (line is null)
                unassigned.Add(row);
            else
                (mapped.TryGetValue(line.Key, out var list) ? list : mapped[line.Key] = []).Add(row);
        }

        var lines = TaxLines.All
            .Where(l => mapped.ContainsKey(l.Key))
            .OrderBy(l => l.Key == TaxLines.NonDeductibleKey)
            .ThenBy(l => !l.IsIncome)
            .Select(l => new TaxSummaryLine(l, mapped[l.Key]))
            .ToList();
        return new TaxSummary(from, to, reportBasis, TaxLines.FormFor(company.BusinessType), lines, new TaxSummaryLine(null, unassigned));
    }

    /// <summary>
    /// A worksheet for an owner's estimated tax: for each of the IRS's four payment periods of the year, the net profit in
    /// it, a set-aside at <paramref name="percent"/> of that, and what was paid for it (debits to equity accounts named for
    /// estimated tax, dated after the due date before and up to its own: the fourth runs into January). A rough guide: the real figure
    /// depends on the owner's whole return.
    /// </summary>
    public async Task<ReportTable> EstimatedTaxAsync(int year, decimal percent = 25m, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var chart = await accounts.GetChartAsync(ct);
        var paidInto = chart.All.Where(a => a.Type == AccountType.Equity && chart.FullName(a.Id).Contains("Estimated Tax", StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Id).ToHashSet();
        (string Label, DateOnly From, DateOnly To, DateOnly Due)[] periods =
        [
            ("January to March", new(year, 1, 1), new(year, 3, 31), new(year, 4, 15)),
            ("April to May", new(year, 4, 1), new(year, 5, 31), new(year, 6, 15)),
            ("June to August", new(year, 6, 1), new(year, 8, 31), new(year, 9, 15)),
            ("September to December", new(year, 9, 1), new(year, 12, 31), new(year + 1, 1, 15)),
        ];
        // Due on a weekend, a payment is in time on the Monday.
        static DateOnly InTime(DateOnly due) => due.DayOfWeek switch { DayOfWeek.Saturday => due.AddDays(2), DayOfWeek.Sunday => due.AddDays(1), _ => due };
        var lines = await ledger.LinesAsync(company.DefaultReportBasis, periods[0].From, InTime(periods[^1].Due), ct);
        var rows = new List<ReportTableRow>();
        decimal totalProfit = 0m, totalAside = 0m, totalPaid = 0m;
        var paidAfter = InTime(new DateOnly(year, 1, 15));
        foreach (var (label, from, to, due) in periods)
        {
            var inPeriod = lines.Where(l => l.Date >= from && l.Date <= to).ToList();
            var profit = -inPeriod.Where(l => chart.Find(l.AccountId) is { } a && !a.Type.IsBalanceSheet()).Sum(l => l.Amount);
            var aside = decimal.Round(Math.Max(0m, profit) * percent / 100m, 2, MidpointRounding.AwayFromZero);
            var paid = lines.Where(l => l.Date > paidAfter && l.Date <= InTime(due) && paidInto.Contains(l.AccountId)).Sum(l => l.Amount);
            paidAfter = InTime(due);
            rows.Add(new ReportTableRow([label, InTime(due).ToString("d", System.Globalization.CultureInfo.CurrentCulture), profit, aside, paid, aside - paid]));
            (totalProfit, totalAside, totalPaid) = (totalProfit + profit, totalAside + aside, totalPaid + paid);
        }

        rows.Add(new ReportTableRow(["Year", null, totalProfit, totalAside, totalPaid, totalAside - totalPaid], 0, ReportRowStyle.Total));
        return new ReportTable(
            "Estimated tax worksheet",
            [company.Name, $"{year} · set aside at {percent:0.##}% of net profit"],
            [new("Period"), new("Payment due"), new("Net profit", ColumnFormat.Money), new("Set aside", ColumnFormat.Money), new("Paid", ColumnFormat.Money), new("Still to pay", ColumnFormat.Money)],
            rows,
            Note: "A rough guide, not a tax calculation: what the owner owes depends on their whole return. A payment counts for the period whose due date it was made by (from the day after the one before), so the fourth includes the first half of January. Payments count when recorded to an equity account named for estimated tax (the sole proprietor chart has Owner's Equity:Estimated Tax Payments), never as a business expense.");
    }

    public async Task<ReportTable> TaxSummaryTableAsync(DateOnly from, DateOnly to, ReportBasis? basis = null, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var summary = await TaxSummaryAsync(from, to, basis, ct);
        var rows = new List<ReportTableRow>();
        void Group(string title, TaxSummaryLine line, string? link = null)
        {
            rows.Add(Row.Section(title, 2));
            rows.AddRange(line.Accounts.Select(a => new ReportTableRow(
                [new ReportCell(a.Name, new ReportLink("account", a.AccountId) { From = from, To = to }), a.Amount], 1)));
            rows.Add(new ReportTableRow([$"Total {link ?? title}", line.Total], 0, ReportRowStyle.Subtotal));
        }

        foreach (var line in summary.Lines)
        {
            var form = line.Line!.Key == TaxLines.NonDeductibleKey ? "" : TaxLines.Describe(line.Line.Form) + " ";
            Group($"{form}{line.Line.Label}", line, line.Line.Line.Length > 0 ? $"line {line.Line.Line}" : line.Line.Name.ToLowerInvariant());
        }

        rows.Add(new ReportTableRow(["Income on tax lines", summary.Income], 0, ReportRowStyle.Total));
        rows.Add(new ReportTableRow(["Deductions on tax lines", summary.Deductions], 0, ReportRowStyle.Total));
        // Business meals are generally deductible at half; the account holds what was spent.
        var meals = summary.Lines.Where(l => l.Line!.HalfDeductible || (l.Line.Form == TaxForm.ScheduleC && l.Line.Line == "24b")).Sum(l => l.Total);
        var mealsLimit = decimal.Round(meals / 2m, 2, MidpointRounding.AwayFromZero);
        if (mealsLimit != 0m)
            rows.Add(new ReportTableRow([summary.Form == TaxForm.ScheduleC ? "Less half of meals (line 24b allows 50% of most business meals)" : "Less half of meals (50% of most business meals is deductible)", -mealsLimit], 0, ReportRowStyle.Subtotal));
        var ordinary = summary.Income - summary.Deductions + mealsLimit;
        rows.Add(new ReportTableRow([summary.Form switch
        {
            TaxForm.ScheduleC => "Net profit on tax lines (line 31)",
            TaxForm.Form1065 or TaxForm.Form1120S => "Ordinary business income on tax lines (page 1)",
            _ => "Net income on tax lines",
        }, ordinary], 0, ReportRowStyle.Total));

        // Books to return (Schedule M-1), for the forms that have one: what the books say, and what makes the difference.
        if (summary.Form is TaxForm.Form1065 or TaxForm.Form1120S or TaxForm.Form1120)
        {
            var separateIncome = summary.Lines.Where(l => l.Line!.SeparatelyStated && l.Line.IsIncome).Sum(l => l.Total);
            var separateDeductions = summary.Lines.Where(l => l.Line!.SeparatelyStated && !l.Line.IsIncome).Sum(l => l.Total);
            var nonDeductible = summary.Lines.Where(l => l.Line!.Key == TaxLines.NonDeductibleKey).Sum(l => l.Total);
            // Not on a tax line: income adds to the books' net income, expenses take from it.
            var chart = await accounts.GetChartAsync(ct);
            var unassigned = summary.Unassigned.Accounts.Sum(a => chart.Find(a.AccountId)?.Type.IsDebitNormal() == true ? -a.Amount : a.Amount);
            var books = summary.Income + separateIncome - summary.Deductions - separateDeductions - nonDeductible + unassigned;
            rows.Add(Row.Section("Books to return (a Schedule M-1 worksheet)", 2));
            rows.Add(new ReportTableRow(["Net income per books (accounts on tax lines and not)", books], 1));
            if (nonDeductible != 0m)
                rows.Add(new ReportTableRow(["Plus expenses not deductible", nonDeductible], 1));
            if (mealsLimit != 0m)
                rows.Add(new ReportTableRow(["Plus the half of meals not deductible", mealsLimit], 1));
            if (separateIncome != 0m)
                rows.Add(new ReportTableRow(["Less income stated apart on Schedule K", -separateIncome], 1));
            if (separateDeductions != 0m)
                rows.Add(new ReportTableRow(["Plus deductions stated apart on Schedule K", separateDeductions], 1));
            if (unassigned != 0m)
                rows.Add(new ReportTableRow(["Less accounts not on a tax line (map them, or adjust by hand)", -unassigned], 1));
            rows.Add(new ReportTableRow(["Income per return (page 1)", ordinary], 0, ReportRowStyle.Subtotal));
        }

        // What the books don't hold: the standard mileage deduction, worked out from the mileage log.
        if (summary.Form == TaxForm.ScheduleC)
        {
            var trips = await projects.ListMileageAsync(from, to, null, ct);
            if (trips.Count > 0)
            {
                var rates = new SortedDictionary<int, decimal>(Domain.Projects.MileageRate.Standard.ToDictionary(kv => kv.Key, kv => kv.Value));
                foreach (var r in await projects.ListMileageRatesAsync(ct))
                    rates[r.Year] = r.Rate;
                decimal RateFor(int year) => rates.TryGetValue(year, out var rate) ? rate : rates.Where(kv => kv.Key <= year).Select(kv => kv.Value).LastOrDefault();
                var miles = trips.Sum(t => t.Miles);
                var value = trips.Sum(t => decimal.Round(t.Miles * RateFor(t.Date.Year), 2, MidpointRounding.AwayFromZero));
                rows.Add(Row.Section("Not in the books", 2));
                rows.Add(new ReportTableRow([$"Standard mileage: {miles:N1} business miles from the mileage log", value], 1));
                rows.Add(new ReportTableRow(["For line 9 if you take the standard mileage rate instead of actual car costs", null], 1));
            }
        }
        if (summary.Unassigned.Accounts.Count > 0)
            Group("Not assigned to a tax line", summary.Unassigned, "not assigned");

        return new ReportTable(
            "Tax summary",
            [company.Name, $"{TaxLines.Describe(summary.Form)} · {Comparisons.Describe(from, to)} · {Describe(summary.Basis)}"],
            [new(""), new("Amount", ColumnFormat.Money)],
            rows,
            summary.Basis,
            "Income is shown as a positive figure and deductions as positive costs. Assign accounts to tax lines under Reports › Tax lines. " +
            "This is a worksheet for your return, not tax advice.");
    }

    internal static string Describe(ReportBasis basis) => basis == ReportBasis.Cash ? "Cash basis" : "Accrual basis";

    private static HashSet<Guid> Active(IEnumerable<IReadOnlyDictionary<Guid, decimal>> columns) =>
        columns.SelectMany(c => c.Where(kv => kv.Value != 0m).Select(kv => kv.Key)).ToHashSet();
}
