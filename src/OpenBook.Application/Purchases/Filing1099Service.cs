using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Application.Forms;
using OpenBook.Application.Reporting;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Companies;
using OpenBook.Domain.Email;
using OpenBook.Domain.Purchases;

namespace OpenBook.Application.Purchases;

/// <summary>What happened with a year's copies: sent, and the vendors with no email address or whose send failed.</summary>
public sealed record Copies1099Run(int Sent, IReadOnlyList<string> NoEmail, IReadOnlyList<string> Failed);

/// <summary>Who pays or is paid, as a 1099's Copy B shows them: the recipient's tax ID with only its last four digits.</summary>
public sealed record Party1099(string Name, string Street, string City, string State, string Zip, string? Tin, string? Phone = null);

/// <summary>One recipient's Copy B.</summary>
public sealed record Copy1099(int Year, Party1099 Payer, Party1099 Recipient, Form1099Box Box, decimal Amount, decimal Withheld);

/// <summary>Fills the IRS's own 1099 forms for the recipients.</summary>
public interface IForm1099Filler
{
    /// <summary>Whether OpenBook has the IRS's 1099 forms for payments made in that year.</summary>
    bool Has1099For(int year);

    /// <summary>Copy B for each recipient, each with the form's instructions for them behind it.</summary>
    byte[] Fill1099(IReadOnlyList<Copy1099> copies);
}

/// <summary>A text file to download.</summary>
public sealed record ExportText(string FileName, string Text);

/// <summary>A vendor due a 1099, as the IRS's file would have them.</summary>
/// <param name="Due">The vendor and the year's figures.</param>
/// <param name="Return">The row in the file.</param>
/// <param name="Problems">What has to be put right on the vendor first; the file isn't made while there are any.</param>
public sealed record IrisRow(Vendor1099 Due, IrisReturn Return, IReadOnlyList<string> Problems)
{
    /// <summary>No tax ID: it can go in without one, once the business says so.</summary>
    public bool NoTaxId => Return.Recipient.Tin.Length == 0;

    public string Form => IrisFile.FormOf(Return.Box);
}

/// <summary>What the IRS's 1099 file would hold for a year, and what's in the way.</summary>
/// <param name="Year">The tax year.</param>
/// <param name="Rows">Each vendor due a 1099, by name.</param>
/// <param name="PayerProblems">What's missing or wrong under Company details.</param>
public sealed record IrisReview(int Year, IReadOnlyList<IrisRow> Rows, IReadOnlyList<string> PayerProblems)
{
    public bool Blocked => PayerProblems.Count > 0 || Rows.Any(r => r.Problems.Count > 0);

    /// <summary>The columns OpenBook has are this year's; any other year needs the template from the portal.</summary>
    public bool HasLayout => Year == IrisFile.LayoutYear;

    public IReadOnlyList<IrisRow> Of(string form) => [.. Rows.Where(r => r.Form == form)];

    /// <summary>How many files a form needs: the portal takes <see cref="IrisFile.MaxReturns"/> forms in one.</summary>
    public int Files(string form) => (Of(form).Count + IrisFile.MaxReturns - 1) / IrisFile.MaxReturns;
}

/// <summary>
/// The work around filing 1099s that isn't the filing itself: the IRS portal's file, the copies vendors are owed, asking
/// for a W-9, and a note of what was filed. OpenBook doesn't file with the IRS.
/// </summary>
public sealed class Filing1099Service(
    IPurchasesStore store,
    ICompanyStore companies,
    PayablesService payables,
    FormDesignService designs,
    IFormRenderer renderer,
    IForm1099Filler forms,
    EmailService email,
    IClock clock,
    ICurrentUser user)
{
    private const string EntityType = "filing_1099";

    /// <summary>Vendors over the threshold for the year, with what's been filed for each.</summary>
    public async Task<IReadOnlyDictionary<Guid, Filing1099>> FiledAsync(int year, CancellationToken ct = default) =>
        (await store.ListFilings1099Async(year, ct)).ToDictionary(f => f.VendorId);

    /// <summary>Who needs a 1099 for the year and has no tax ID on file.</summary>
    public async Task<IReadOnlyDictionary<Guid, Prior1099Payment>> PriorAsync(int year, CancellationToken ct = default) =>
        (await store.ListPrior1099Async(year, ct)).ToDictionary(p => p.VendorId);

    /// <summary>
    /// Sets what a vendor was paid in the year before OpenBook (by check or bank, not card); zero or null removes it.
    /// Audited on the vendor.
    /// </summary>
    public async Task SetPriorAsync(Guid vendorId, int year, decimal? amount, string? note, CancellationToken ct = default)
    {
        var vendor = await store.GetVendorAsync(vendorId, ct) ?? throw new EntityNotFoundException("vendor", vendorId);
        var existing = (await store.ListPrior1099Async(year, ct)).FirstOrDefault(p => p.VendorId == vendor.Id);
        var before = existing is null ? null : JsonSerializer.Serialize(new { PaidBeforeOpenBook = new { Year = year, existing.Amount, existing.Note } });
        if (amount is null or 0m)
        {
            if (existing is null)
                return;
            store.Remove(existing);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "vendor", vendor.Id, before, JsonSerializer.Serialize(new { PaidBeforeOpenBook = (object?)null })));
        }
        else
        {
            if (existing is null)
                store.Add(existing = Prior1099Payment.Create(year, vendor.Id, amount.Value, note, clock.UtcNow, user.Actor));
            else
                existing.Change(amount.Value, note, clock.UtcNow, user.Actor);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "vendor", vendor.Id, before,
                JsonSerializer.Serialize(new { PaidBeforeOpenBook = new { Year = year, existing.Amount, existing.Note } })));
        }

        await store.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<Vendor>> MissingTaxIdsAsync(int year, CancellationToken ct = default) =>
        (await payables.Report1099Async(year, null, ct)).Vendors.Where(v => v.MeetsThreshold && v.Vendor.TaxId is null).Select(v => v.Vendor).ToList();

    /// <summary>One vendor's copy, or all of them for the year in one PDF to print.</summary>
    public async Task<RenderedForm> CopiesAsync(int year, decimal? threshold = null, Guid? vendorId = null, CancellationToken ct = default)
    {
        var due = await DueAsync(year, threshold, ct);
        if (vendorId is { } id)
            due = due.Where(v => v.Vendor.Id == id).ToList();
        if (due.Count == 0)
            throw new DomainException("filing1099.none_due", $"No vendor needs a 1099 for {year}.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        using var region = CompanyRegion.Use(company);
        byte[] pdf;
        if (forms.Has1099For(year))
        {
            if (company.TaxId is null)
                throw new DomainException("filing1099.no_payer_tax_id", "The IRS's form needs your employer ID. Add it under Company details.");
            var payer = PartyOf(company.LegalName ?? company.Name, company.Address, company.TaxId, company.Phone);
            pdf = forms.Fill1099([.. due.Select(v => new Copy1099(year, payer,
                PartyOf(v.Vendor.CompanyName ?? v.Vendor.DisplayName, v.Vendor.Address, Shortened(v.Vendor.TaxId), null), v.Vendor.Form1099Box, v.Total, v.Withheld))]);
        }
        else
        {
            var style = await designs.DefaultStyleAsync(ct);
            pdf = renderer.Render(due.Select(v => Letter(company, v, year, style)).ToList());
        }

        var name = due.Count == 1 ? due[0].Vendor.DisplayName : string.Empty;
        return new RenderedForm(FormService.FileName(company, $"1099 {year}", name), pdf, Guid.Empty, $"1099 copies {year}");
    }

    /// <summary>The year's 1099s as the IRS's file would have them, with what has to be put right first.</summary>
    public async Task<IrisReview> IrisReviewAsync(int year, decimal? threshold = null, CancellationToken ct = default)
    {
        var due = await DueAsync(year, threshold, ct);
        var company = await companies.GetRequiredCompanyAsync(ct);
        List<string> wrong = [];
        var payer = IrisParty.Read(company.LegalName ?? company.Name, null, company.TaxId, company.Address, company.Phone, wrong);
        if (company.TaxId is null)
            wrong.Insert(0, "There's no employer ID.");
        var rows = due.Select(v =>
        {
            List<string> problems = [];
            var recipient = IrisParty.Read(v.Vendor.DisplayName, v.Vendor.CompanyName, v.Vendor.TaxId, v.Vendor.Address, null, problems);
            return new IrisRow(v, new IrisReturn(year, payer, recipient, v.Vendor.Form1099Box, v.Total, v.Withheld), problems);
        }).ToList();
        return new IrisReview(year, rows, wrong);
    }

    /// <summary>
    /// One form's file for the IRS's IRIS portal: OpenBook's own columns for the year it has them, otherwise the portal's
    /// template filled in. Holds full tax IDs, so it's audited.
    /// </summary>
    /// <param name="year">The tax year.</param>
    /// <param name="form">"1099-NEC" or "1099-MISC".</param>
    /// <param name="part">Which file, from 1, when there are more than <see cref="IrisFile.MaxReturns"/> forms.</param>
    /// <param name="threshold">The reporting threshold, as in the report.</param>
    /// <param name="withoutTaxIds">Vendors with no tax ID go in without one, instead of refusing the file.</param>
    /// <param name="template">The template downloaded from the portal; null for OpenBook's own columns.</param>
    /// <param name="ct">Cancels it.</param>
    public async Task<ExportText> IrisFileAsync(int year, string form, int part = 1, decimal? threshold = null, bool withoutTaxIds = false, string? template = null, CancellationToken ct = default)
    {
        var review = await IrisReviewAsync(year, threshold, ct);
        if (review.Blocked)
        {
            var first = review.PayerProblems.Count > 0 ? $"Company details: {review.PayerProblems[0]}" : review.Rows.Where(r => r.Problems.Count > 0).Select(r => $"{r.Due.Vendor.DisplayName}: {r.Problems[0]}").First();
            throw new DomainException("iris.not_ready", $"The file can't be made yet. {first}");
        }

        var rows = review.Of(form);
        if (rows.Count == 0)
            throw new DomainException("filing1099.none_due", $"No vendor needs a {form} for {year}.");
        if (!withoutTaxIds && rows.FirstOrDefault(r => r.NoTaxId) is { } missing)
            throw new DomainException("iris.no_tax_id", $"{missing.Due.Vendor.DisplayName} has no tax ID. Ask for a W-9, or choose to send the form without one.");
        if (template is null && !review.HasLayout)
            throw new DomainException("iris.template_needed", $"The IRS's columns for {year} aren't in this version of OpenBook. Choose the template you downloaded from the portal.");
        var files = review.Files(form);
        if (part < 1 || part > files)
            throw new DomainException("iris.part", $"There {(files == 1 ? "is 1 file" : $"are {files} files")} for this form.");

        List<IrisReturn> returns = [.. rows.Skip((part - 1) * IrisFile.MaxReturns).Take(IrisFile.MaxReturns).Select(r => r.Return)];
        var text = template is null ? IrisFile.Write(form, returns) : IrisFile.Fill(template, form, returns);
        var company = await companies.GetRequiredCompanyAsync(ct);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Exported, EntityType, company.Id, null,
            JsonSerializer.Serialize(new { Exported = "IRIS file", Year = year, Form = form, Forms = returns.Count })));
        await store.SaveChangesAsync(ct);
        return new ExportText($"{form} {year}{(files > 1 ? $" part {part} of {files}" : "")} for IRIS.csv", text);
    }

    /// <summary>Emails each vendor due a copy that has an address. Each is saved on its own; a failure doesn't stop the rest.</summary>
    public async Task<Copies1099Run> EmailCopiesAsync(int year, decimal? threshold = null, CancellationToken ct = default)
    {
        var due = await DueAsync(year, threshold, ct);
        var company = await companies.GetRequiredCompanyAsync(ct);
        var filed = await FiledAsync(year, ct);
        List<string> noEmail = [], failed = [];
        var sent = 0;
        foreach (var vendor in due)
        {
            if (vendor.Vendor.Email is not { } address)
            {
                noEmail.Add(vendor.Vendor.DisplayName);
                continue;
            }

            try
            {
                var copy = await CopiesAsync(year, threshold, vendor.Vendor.Id, ct);
                await email.SendWordedAsync(EmailKind.Form1099Copy, address, Values(company, vendor.Vendor, year),
                    [new EmailAttachment(copy.FileName, "application/pdf", copy.Pdf)], null, "vendor", vendor.Vendor.Id, ct);
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Emailed, "vendor", vendor.Vendor.Id, null,
                    JsonSerializer.Serialize(new { Emailed = "1099 copy", Year = year })));
                if (filed.GetValueOrDefault(vendor.Vendor.Id) is { } filing)
                    (await store.GetFiling1099Async(filing.Id, ct))?.MarkCopySent(clock.UtcNow);
                await store.SaveChangesAsync(ct);
                sent++;
            }
            catch (DomainException ex) when (ex.Code != "email.not_configured")
            {
                failed.Add($"{vendor.Vendor.DisplayName}: {ex.Message}");
            }
        }

        return new Copies1099Run(sent, noEmail, failed);
    }

    /// <summary>Asks a vendor for a W-9 by email, with the IRS's form linked.</summary>
    public async Task RequestW9Async(Guid vendorId, CancellationToken ct = default)
    {
        var vendor = await store.GetVendorAsync(vendorId, ct) ?? throw new EntityNotFoundException("vendor", vendorId);
        var address = vendor.Email ?? throw new DomainException("filing1099.no_email", $"{vendor.DisplayName} has no email address.");
        var company = await companies.GetRequiredCompanyAsync(ct);
        await email.SendWordedAsync(EmailKind.W9Request, address, Values(company, vendor, CompanyTime.Today.Year), [], null, "vendor", vendor.Id, ct);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Emailed, "vendor", vendor.Id, null,
            JsonSerializer.Serialize(new { Emailed = "W-9 request" })));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>Notes that the year's forms were filed: a row for each vendor due one that hasn't one.</summary>
    public async Task<int> MarkFiledAsync(int year, DateOnly filedOn, decimal? threshold = null, CancellationToken ct = default)
    {
        var due = await DueAsync(year, threshold, ct);
        var filed = await FiledAsync(year, ct);
        var added = 0;
        foreach (var vendor in due.Where(v => !filed.ContainsKey(v.Vendor.Id)))
        {
            store.Add(Filing1099.Create(year, vendor.Vendor.Id, vendor.Vendor.Form1099Box, vendor.Total, filedOn, user.Actor));
            added++;
        }

        if (added > 0)
        {
            var company = await companies.GetRequiredCompanyAsync(ct);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, EntityType, company.Id, null,
                JsonSerializer.Serialize(new { Year = year, FiledOn = filedOn, Forms = added })));
            await store.SaveChangesAsync(ct);
        }

        return added;
    }

    /// <summary>Takes back a year's note of filing, marked by mistake or to be marked again.</summary>
    public async Task ClearFiledAsync(int year, CancellationToken ct = default)
    {
        var filed = await store.ListFilings1099Async(year, ct);
        if (filed.Count == 0)
            return;
        var company = await companies.GetRequiredCompanyAsync(ct);
        foreach (var filing in filed)
            store.Remove(filing);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Deleted, EntityType, company.Id,
            JsonSerializer.Serialize(new { Year = year, Forms = filed.Count }), null));
        await store.SaveChangesAsync(ct);
    }

    private async Task<IReadOnlyList<Vendor1099>> DueAsync(int year, decimal? threshold, CancellationToken ct) =>
        (await payables.Report1099Async(year, threshold, ct)).Vendors.Where(v => v.MeetsThreshold).OrderBy(v => v.Vendor.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

    private static Party1099 PartyOf(string name, string? address, string? tin, string? phone)
    {
        var parts = AddressParts.Parse(address);
        return new Party1099(name, parts.Street, parts.City, parts.State, parts.Zip, tin, phone);
    }

    /// <summary>All but the last four digits hidden, as the IRS allows on a recipient's copy: XXX-XX-6789 or XX-XXX6789.</summary>
    private static string? Shortened(string? taxId) => taxId is null ? null : new string([.. taxId.Select((c, i) => char.IsAsciiDigit(c) && i < taxId.Length - 4 ? 'X' : c)]);

    private static Dictionary<string, string> Values(Company company, Vendor vendor, int year) => new()
    {
        ["vendor"] = vendor.DisplayName,
        ["year"] = year.ToString(CultureInfo.InvariantCulture),
        ["company"] = company.LegalName ?? company.Name,
    };

    // For a year whose IRS form OpenBook doesn't have: a statement with the same figures, the recipient's number masked.
    private static DonorLetter Letter(Company company, Vendor1099 due, int year, FormStyle style)
    {
        var vendor = due.Vendor;
        var (form, box) = AccountantPackageService.FormAndBox(vendor.Form1099Box);
        List<string> paragraphs =
        [
            $"Payer: {company.LegalName ?? company.Name}. Payer's TIN: {company.TaxId ?? "not on file"}.",
            $"Recipient: {vendor.CompanyName ?? vendor.DisplayName}. Recipient's TIN: {vendor.MaskedTaxId ?? "not on file"}.",
            .. (due.Withheld > 0m ? new[] { $"Box 4: Federal income tax withheld (backup withholding), {due.Withheld.ToString("N2", CultureInfo.CurrentCulture)}. It's part of the amount above." } : Array.Empty<string>()),
            "This is important tax information and is being furnished to the IRS. If you're required to file a return, a penalty may be imposed on you if this income is taxable and the IRS determines that it hasn't been reported.",
        ];
        return new DonorLetter(
            new FormParty(company.LegalName ?? company.Name, company.Address, company.Email, company.Phone),
            new FormParty(vendor.CompanyName ?? vendor.DisplayName, vendor.Address, vendor.Email, vendor.Phone),
            $"Form {form} recipient statement {year}",
            new DateOnly(year, 12, 31),
            $"Here is what we paid you in {year}, as reported on Form {form}.",
            [new DonorLetterGift(new DateOnly(year, 12, 31), $"Box {box}: {AccountantPackageService.BoxName(vendor.Form1099Box)}", due.Total)],
            paragraphs,
            null,
            null,
            company.HomeCurrency.Code,
            style) { GiftHeading = "Box", RecipientHeading = "RECIPIENT", Closing = null };
    }
}
