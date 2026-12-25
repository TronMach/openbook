using OpenBook.Application.Companies;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Application.Payroll;

/// <summary>The payroll reports a period can be read through.</summary>
public enum PayrollReport
{
    /// <summary>Each approved paycheck: pay date, employee, gross, the taxes and deductions taken out, net and your own taxes.</summary>
    Register,

    /// <summary>Each employee's totals for the period.</summary>
    ByEmployee,

    /// <summary>Each pay line (earnings, taxes, deductions, your taxes and contributions) totalled for the period.</summary>
    ByItem,
}

/// <summary>
/// Payroll's own reports (L10, "still to do in P1 + P2"): the register, the summary by employee and by item, from
/// approved paychecks (from before OpenBook too) dated in the period. They stay under <c>/payroll</c>, so the payroll
/// access rule covers them (Accountant); they aren't in the report catalog, which wider roles can open.
/// </summary>
public sealed class PayrollReports(IPayrollStore store, ICompanyStore companies)
{
    public async Task<ReportTable> RunAsync(PayrollReport report, DateOnly from, DateOnly to, CancellationToken ct = default)
    {
        if ((await companies.GetCompanyAsync(ct))?.UsesPayroll != true)
            throw new DomainException("payroll.off", "Payroll is turned off. Turn it on from Payroll in the menu first.");
        if (to < from)
            throw new DomainException("report.dates", "The end date is before the start date.");
        var names = (await store.ListEmployeesAsync(ct)).ToDictionary(e => e.Id, e => e.SortName);
        var paychecks = (await store.ReadPaychecksAsync(new PaycheckFilter(Status: PaycheckStatus.Approved, PaidFrom: from, PaidTo: to), ct))
            .OrderBy(p => p.PayDate).ThenBy(p => names.GetValueOrDefault(p.EmployeeId), StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Number)
            .ToList();
        string Name(Guid id) => names.GetValueOrDefault(id) ?? "?";
        var subtitle = $"{from:d} to {to:d}";
        return report switch
        {
            PayrollReport.ByEmployee => ByEmployee(paychecks, Name, subtitle),
            PayrollReport.ByItem => ByItem(paychecks, subtitle),
            _ => Register(paychecks, Name, subtitle),
        };
    }

    private static IReadOnlyList<ReportColumn> Amounts(params string[] headers) => [.. headers.Select(h => new ReportColumn(h, ColumnFormat.Money))];

    private static decimal StateIncome(Paycheck p) => p.Amount(PayLineKind.GeorgiaIncomeTax) + p.Amount(PayLineKind.StateIncomeTax);

    private static decimal OtherEmployeeTaxes(Paycheck p) =>
        p.EmployeeTaxes - p.Amount(PayLineKind.FederalIncomeTax) - p.Amount(PayLineKind.SocialSecurity) - p.Amount(PayLineKind.Medicare)
        - p.Amount(PayLineKind.AdditionalMedicare) - StateIncome(p);

    /// <param name="shown">Every paycheck on the report: columns only some businesses need (cash tips, contributions) are there when one of them has an amount.</param>
    private static ReportCell[] Figures(IReadOnlyCollection<Paycheck> checks, IReadOnlyCollection<Paycheck> shown) =>
    [
        checks.Sum(p => p.Gross), checks.Sum(p => p.Amount(PayLineKind.FederalIncomeTax)),
        checks.Sum(p => p.Amount(PayLineKind.SocialSecurity)), checks.Sum(p => p.Amount(PayLineKind.Medicare) + p.Amount(PayLineKind.AdditionalMedicare)),
        checks.Sum(StateIncome), checks.Sum(OtherEmployeeTaxes), checks.Sum(p => p.Deductions),
        .. HasCashTips(shown) ? [checks.Sum(p => p.CashTips)] : Array.Empty<ReportCell>(), checks.Sum(p => p.Net), checks.Sum(p => p.EmployerTaxes),
        .. HasContributions(shown) ? [checks.Sum(p => p.EmployerContributions)] : Array.Empty<ReportCell>(),
    ];

    private static bool HasCashTips(IReadOnlyCollection<Paycheck> checks) => checks.Any(p => p.CashTips != 0m);

    private static bool HasContributions(IReadOnlyCollection<Paycheck> checks) => checks.Any(p => p.EmployerContributions != 0m);

    private static string[] FigureHeaders(IReadOnlyCollection<Paycheck> shown) =>
        ["Gross", "Federal income tax", "Social Security", "Medicare", "State income tax", "Other employee taxes", "Deductions",
            .. HasCashTips(shown) ? [CashTipsLabel] : Array.Empty<string>(), "Net pay", "Your payroll taxes", .. HasContributions(shown) ? ["Your contributions"] : Array.Empty<string>()];

    private const string CashTipsLabel = "Cash tips already received";

    private static ReportTable Register(List<Paycheck> checks, Func<Guid, string> name, string subtitle)
    {
        var rows = checks.Select(p => new ReportTableRow(
            [new ReportCell(p.PayDate), p.Number > 0 ? p.Number.ToString(System.Globalization.CultureInfo.CurrentCulture) : p.IsHistory ? "Before OpenBook" : "",
             name(p.EmployeeId), .. Figures([p], checks)])).ToList();
        rows.Add(new ReportTableRow([.. new ReportCell?[] { "Total", null, $"{checks.Count} paychecks" }, .. Figures(checks, checks)], style: ReportRowStyle.Total));
        return new ReportTable("Payroll register", [subtitle],
            [new("Pay date", ColumnFormat.Date), new("Number"), new("Employee"), .. Amounts(FigureHeaders(checks))], rows,
            Note: "Approved paychecks dated in the period, those from before OpenBook included; voided ones are left out.");
    }

    private static ReportTable ByEmployee(List<Paycheck> checks, Func<Guid, string> name, string subtitle)
    {
        var rows = checks.GroupBy(p => p.EmployeeId).OrderBy(g => name(g.Key), StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new ReportTableRow([name(g.Key), new ReportCell((decimal)g.Count()), .. Figures([.. g], checks)])).ToList();
        rows.Add(new ReportTableRow([.. new ReportCell?[] { "Total", new ReportCell((decimal)checks.Count) }, .. Figures(checks, checks)], style: ReportRowStyle.Total));
        return new ReportTable("Payroll summary by employee", [subtitle], [new("Employee"), new("Paychecks", ColumnFormat.Number), .. Amounts(FigureHeaders(checks))], rows);
    }

    private static ReportTable ByItem(List<Paycheck> checks, string subtitle)
    {
        var lines = checks.SelectMany(p => p.Lines).Where(l => l.Amount != 0m).GroupBy(l => l.Kind).ToDictionary(g => g.Key, g => g.Sum(l => l.Amount));
        var rows = new List<ReportTableRow>();
        void Section(string title, Func<PayLineKind, bool> which, string totalLabel)
        {
            var kinds = Enum.GetValues<PayLineKind>().Where(k => which(k) && lines.ContainsKey(k)).ToList();
            if (kinds.Count == 0)
                return;
            rows.Add(new ReportTableRow([title, null], style: ReportRowStyle.Section));
            rows.AddRange(kinds.Select(k => new ReportTableRow([PayLineKinds.Label(k), lines[k]], 1)));
            rows.Add(new ReportTableRow([totalLabel, kinds.Sum(k => lines[k])], style: ReportRowStyle.Subtotal));
        }

        Section("Earnings", PayLineKinds.IsEarning, "Gross pay");
        Section("Taxes withheld", PayLineKinds.IsEmployeeTax, "Total taxes withheld");
        Section("Deductions", PayLineKinds.IsDeduction, "Total deductions");
        Section("Your payroll taxes", PayLineKinds.IsEmployerTax, "Total payroll taxes");
        Section("Your contributions", PayLineKinds.IsEmployerContribution, "Total contributions");
        if (HasCashTips(checks))
            rows.Add(new ReportTableRow([CashTipsLabel, checks.Sum(p => p.CashTips)], style: ReportRowStyle.Subtotal));
        rows.Add(new ReportTableRow(["Net pay", checks.Sum(p => p.Net)], style: ReportRowStyle.Total));
        return new ReportTable("Payroll summary by item", [subtitle, $"{checks.Count} paychecks"], [new("Item"), new("Amount", ColumnFormat.Money)], rows);
    }
}
