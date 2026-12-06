using System.Globalization;
using OpenBook.Application.Accounts;
using OpenBook.Application.Companies;
using OpenBook.Application.Documents;
using OpenBook.Application.Forms;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;

namespace OpenBook.Application.Sales;

/// <summary>
/// A deposit slip to take to the bank with a deposit (L21 K5), through the form renderer in the company's default design:
/// each item with its check number and who it's from, the cash, check and other totals, fees and other money, and the
/// total. A check scanned in OpenBook gives its number when the payment has no reference. OpenBook sends nothing to the bank.
/// </summary>
public sealed class DepositSlips(
    DepositService deposits, AccountService accounts, CustomerService customers, DocumentCaptureService documents, ICompanyStore companies,
    FormDesignService designs, IFormRenderer renderer)
{
    public async Task<RenderedForm> RenderAsync(Guid depositId, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        // Dates and amounts in the company's region, whoever prints it, down to the renderer.
        using var region = CompanyRegion.Use(company);
        var form = await FormAsync(depositId, ct);
        var date = form.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new RenderedForm(FormService.FileName(company, "Deposit slip", date), renderer.Render(form), Guid.Empty, $"Deposit slip {date}");
    }

    /// <summary>The slip's contents, as <see cref="RenderAsync"/> prints them (in the region in force).</summary>
    public async Task<DepositSlipForm> FormAsync(Guid depositId, CancellationToken ct = default)
    {
        var company = await companies.GetRequiredCompanyAsync(ct);
        var deposit = await deposits.GetAsync(depositId, ct) ?? throw new EntityNotFoundException("deposit", depositId);
        var chart = await accounts.GetChartAsync(ct);
        var names = await customers.FullNamesAsync(ct);
        var items = await deposits.ContentsAsync(deposit, ct);
        var scanned = await documents.ChecksInAsync(items, ct);
        var lines = items.Select(item => new DepositSlipLine(
            item.Reference ?? scanned.GetValueOrDefault((item.Kind, item.Id))?.Number,
            item.CustomerId is { } c ? names.GetValueOrDefault(c) ?? item.Label : item.Label,
            PaymentMethods.Label(item.Method) is { Length: > 0 } m ? m : "",
            item.Amount)).ToList();

        decimal Sum(Func<UndepositedItem, bool> which) => items.Where(which).Sum(i => i.Amount);
        var checks = items.Count(i => i.Method == PaymentMethod.Check);
        var totals = new List<(string, decimal)>
        {
            ("Cash", Sum(i => i.Method == PaymentMethod.Cash)),
            ($"Checks ({checks})", Sum(i => i.Method == PaymentMethod.Check)),
        };
        if (Sum(i => i.Method is not (PaymentMethod.Cash or PaymentMethod.Check)) is not 0m and var other)
            totals.Add(("Other (card, transfer, not given)", other));
        foreach (var extra in deposit.Extras)
            totals.Add(($"{(extra.Amount < 0m ? "Less" : "Plus")} {extra.Memo ?? chart.FullName(extra.AccountId)}", extra.Amount));

        var bank = chart.Find(deposit.BankAccountId);
        var account = bank is null ? "" : $"{chart.FullName(bank.Id)}{(bank.Number is { } n ? $" ({n})" : "")}";
        return new DepositSlipForm(
            FormService.CompanyParty(company), account, deposit.Date, lines, totals, deposit.Total, company.HomeCurrency.Code,
            await designs.DefaultStyleAsync(ct),
            deposit.Status == DocumentStatus.Voided ? "This deposit is voided." : deposit.Memo);
    }
}
