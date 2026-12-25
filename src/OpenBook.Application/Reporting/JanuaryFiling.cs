using OpenBook.Application.Payroll;
using OpenBook.Application.Purchases;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Payroll;
using OpenBook.Domain.Purchases;

namespace OpenBook.Application.Reporting;

/// <summary>Something to send or file after the year ends, and the page it's done on.</summary>
/// <param name="FiledOn">When it was marked filed; null while it's still to do.</param>
public sealed record JanuaryDate(DateOnly Due, string What, string Page, string? Note = null, DateOnly? FiledOn = null);

/// <summary>A detail a form needs that isn't there yet, and the page it's put right on.</summary>
public sealed record JanuaryGap(string Who, string What, string Page);

/// <param name="W2">The year's W-2s; null when they weren't looked at (no payroll, or whoever's asking can't open it).</param>
/// <param name="Withheld1099">Backup withholding taken from vendors in the year, which Form 945 reports.</param>
public sealed record JanuaryFiling(
    int Year, int Nec, int Misc, int? W2, decimal Withheld1099, DateOnly CopiesDue, IReadOnlyList<JanuaryDate> Dates, IReadOnlyList<JanuaryGap> Missing)
{
    /// <summary>A business filing this many information returns or more, of every kind together, must file them electronically.</summary>
    public const int ElectronicFrom = 10;

    public int Forms => Nec + Misc + (W2 ?? 0);

    /// <summary>Under ten forms in all: paper is allowed. Only as sure as the count, which holds what OpenBook knows of.</summary>
    public bool PaperAllowed => Forms < ElectronicFrom;
}

/// <summary>
/// What a business has to send and file once a year ends, on one page: how many 1099s and W-2s it has, whether paper is
/// allowed, when each thing is due and what's still missing. It reads what the 1099, payroll and sales tax pages know and
/// keeps nothing of its own.
/// </summary>
public sealed class JanuaryService(Filing1099Service filing, PayrollQuarterService quarters, PayrollYearService years, SalesTaxPaymentService salesTax)
{
    /// <summary>The year to show: from November on the one that's ending, before that the last.</summary>
    public static int YearFor(DateOnly today) => today.Month >= 11 ? today.Year : today.Year - 1;

    /// <summary>1099-NEC to the IRS, and every 1099 to the vendor: January 31, moved past a weekend or holiday.</summary>
    public static DateOnly Due1099(int year) => PayrollCalendar.OnOrAfter(new DateOnly(year + 1, 1, 31), HolidayCalendar.DistrictOfColumbia);

    /// <summary>1099-MISC to the IRS: February 28 on paper, March 31 electronically.</summary>
    public static DateOnly DueMisc(int year, bool paper) =>
        PayrollCalendar.OnOrAfter(paper ? new DateOnly(year + 1, 2, 28) : new DateOnly(year + 1, 3, 31), HolidayCalendar.DistrictOfColumbia);

    /// <param name="year">The tax year.</param>
    /// <param name="today">The company's date.</param>
    /// <param name="withPayroll">Whether payroll is on and may be shown to whoever's asking.</param>
    /// <param name="withSalesTax">Whether sales tax may be shown to them.</param>
    /// <param name="ct">Cancels it.</param>
    public async Task<JanuaryFiling> ForAsync(int year, DateOnly today, bool withPayroll, bool withSalesTax, CancellationToken ct = default)
    {
        var review = await filing.IrisReviewAsync(year, ct: ct);
        var filed = await filing.FiledAsync(year, ct);
        int nec = review.Of(IrisFile.Nec).Count, misc = review.Of(IrisFile.Misc).Count;
        var payroll = withPayroll ? await years.YearAsync(year, ct) : null;
        var w2 = payroll?.W2s.Count;
        var paper = nec + misc + (w2 ?? 0) < JanuaryFiling.ElectronicFrom;
        var withheld = review.Rows.Sum(r => r.Return.Withheld);
        var copies = Due1099(year);

        // Filed when every form of the kind is marked: a vendor added since is still to do.
        DateOnly? FiledOn(string form) => review.Of(form) is { Count: > 0 } rows && rows.All(r => filed.ContainsKey(r.Due.Vendor.Id))
            ? rows.Max(r => filed[r.Due.Vendor.Id].FiledOn) : null;

        var dates = new List<JanuaryDate>();
        if (nec + misc > 0)
            dates.Add(new(copies, nec + misc == 1 ? "The vendor's copy of their 1099" : "Vendors' copies of their 1099s", $"/reports/1099?year={year}", "Print them or email them. An extension to file with the IRS doesn't move this date."));
        if (nec > 0)
            dates.Add(new(copies, "1099-NEC to the IRS", $"/reports/1099/file?year={year}", "On paper or electronically.", FiledOn(IrisFile.Nec)));
        if (misc > 0)
        {
            dates.Add(paper
                ? new(DueMisc(year, paper: true), "1099-MISC to the IRS, on paper", $"/reports/1099/file?year={year}", "March 31 instead if you file electronically.", FiledOn(IrisFile.Misc))
                : new(DueMisc(year, paper: false), "1099-MISC to the IRS", $"/reports/1099/file?year={year}", "Electronically.", FiledOn(IrisFile.Misc)));
        }

        if (withheld > 0m)
            dates.Add(new(copies, "Form 945, for the tax you withheld from vendors", $"/reports/1099?year={year}", "OpenBook doesn't fill in this form: get it on irs.gov."));

        // As if the year were over, so that December already shows what January brings.
        var newYear = new DateOnly(year + 1, 1, 1);
        var asOf = today < newYear ? newYear : today;
        var last = DueMisc(year, paper: false);
        if (payroll is { Paychecks: > 0 })
        {
            dates.Add(new(payroll.DueW2, "Employees' copies of their W-2s", $"/payroll/years/{year}"));
            dates.AddRange((await quarters.ReturnsDueAsync(asOf, ct)).Where(r => r.Year == year && (r.Quarter is 0 or 4))
                .Select(r => new JanuaryDate(r.Due, r.Quarter == 0 ? PayrollFiling.FormLabel(r.Form) : $"{PayrollFiling.FormLabel(r.Form)} for quarter {r.Quarter}", r.Page)));
        }

        if (withSalesTax)
        {
            dates.AddRange((await salesTax.ReturnsDueAsync(asOf, ct)).Where(r => r.To < newYear && r.DueOn <= last)
                .Select(r => new JanuaryDate(r.DueOn, $"Sales tax return to {r.Agency.Name}", "/sales-tax", $"For {r.From:MMMM d} to {r.To:MMMM d}.")));
        }

        var missing = new List<JanuaryGap>();
        if (nec + misc > 0)
        {
            missing.AddRange(review.PayerProblems.Select(p => new JanuaryGap("Your business", p, "/settings/company")));
            if (review.Rows[0].Return.Payer.Phone.Length == 0)
                missing.Add(new("Your business", "There's no phone number. Vendors' copies have to show one.", "/settings/company"));
        }

        foreach (var row in review.Rows)
        {
            var page = $"/vendors/{row.Due.Vendor.Id}";
            if (row.NoTaxId)
                missing.Add(new(row.Due.Vendor.DisplayName, "There's no tax ID. Ask them for a W-9.", page));
            missing.AddRange(row.Problems.Select(p => new JanuaryGap(row.Due.Vendor.DisplayName, p, page)));
        }

        if (payroll is { W2s.Count: > 0 })
            missing.AddRange(payroll.FileProblems.Select(p => new JanuaryGap("W-2s", p, $"/payroll/years/{year}")));

        return new JanuaryFiling(year, nec, misc, w2, withheld, copies, [.. dates.OrderBy(d => d.Due)], missing);
    }
}
