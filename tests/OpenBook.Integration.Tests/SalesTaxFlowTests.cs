using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Ledger;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Ledger;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Integration.Tests;

/// <summary>V1.5: tax agencies, rates and codes; tax on sales documents; exemptions; the liability report; tax payments.</summary>
public sealed class SalesTaxFlowTests : IAsyncLifetime
{
    private static readonly DateOnly Mar1 = new(2026, 3, 1);

    private readonly LedgerDatabase _db = new();
    private Account _checking = null!;
    private Account _sales = null!;
    private Account _penalties = null!;
    private TaxAgency _stateDor = null!;
    private TaxAgency _city = null!;
    private TaxRate _state = null!;
    private TaxRate _cityRate = null!;
    private TaxCode _springfield = null!;
    private Item _widget = null!;
    private Item _labor = null!;
    private Customer _acme = null!;
    private Customer _reseller = null!;

    public async Task InitializeAsync()
    {
        await _db.InitializeAsync();
        _checking = await _db.CreateAccount("Checking", AccountType.Bank, "1000");
        _sales = await _db.CreateAccount("Sales", AccountType.Income, "4000");
        _penalties = await _db.CreateAccount("Penalties", AccountType.Expense, "6900");

        _stateDor = await Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("State Department of Revenue", FilingFrequency.Monthly, "ST-1")));
        _city = await Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("City of Springfield")));
        _state = await Tax(s => s.CreateRateAsync(new TaxRateDetails("State", _stateDor.Id, 6.25m)));
        _cityRate = await Tax(s => s.CreateRateAsync(new TaxRateDetails("Springfield city", _city.Id, 2m), createCode: false));
        _springfield = await Tax(s => s.CreateCodeAsync(new TaxCodeDetails("Springfield", [_state.Id, _cityRate.Id], "State + city")));

        _widget = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Widget", ItemType.NonInventory, _sales.Id, 100m)));
        _labor = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Labor", ItemType.Service, _sales.Id, 50m, Taxable: false)));
        _acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme", TaxCodeId: _springfield.Id)));
        _reseller = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Reseller", TaxCodeId: _springfield.Id,
            ExemptionCertificate: "R-123", ExemptionReason: ExemptionReason.Resale, ExemptionExpiresOn: new DateOnly(2026, 3, 31))));
    }

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    private Task<T> Tax<T>(Func<SalesTaxService, Task<T>> work) => In(work);

    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAsync<DomainException>(action)).Code;

    private SalesLineDraft Widgets(decimal qty, bool? taxable = null) => new(_widget.Id, null, qty, 100m, Taxable: taxable);

    private SalesLineDraft Labor(decimal hours) => new(_labor.Id, null, hours, 50m);

    private Task<Invoice> Invoice(Customer customer, DateOnly date, Guid? taxCode, params SalesLineDraft[] lines) =>
        In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(customer.Id, date, lines, TaxCodeId: taxCode)));

    private async Task<decimal> Balance(Guid accountId, ReportBasis basis = ReportBasis.Accrual)
    {
        var tb = await _db.InScope(sp => sp.GetRequiredService<TrialBalanceQuery>().RunAsync(new DateOnly(2026, 12, 31), basis));
        Assert.True(tb.IsBalanced);
        var line = tb.Lines.SingleOrDefault(l => l.AccountId == accountId);
        return line is null ? 0m : line.Debit.Amount - line.Credit.Amount;
    }

    [Fact]
    public async Task Sales_by_state_meet_the_thresholds_kept_and_flag_states_without_an_agency()
    {
        var texan = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Lone Star Co", ShippingAddress: "9 Elm St\nAustin, TX 78701")));
        var ohioan = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Buckeye Co", BillingAddress: "1 Oak Ave\nColumbus OH 43004")));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(texan.Id, Mar1, [new SalesLineDraft(_labor.Id, null, 40m, 50m)])));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(texan.Id, Mar1, [new SalesLineDraft(_labor.Id, null, 20m, 50m)])));
        await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(ohioan.Id, Mar1, [new SalesLineDraft(_labor.Id, null, 2m, 50m)])));
        await In<NexusService, NexusThreshold>(s => s.SaveAsync("tx", 2_500m, null));
        await In<NexusService, NexusThreshold>(s => s.SaveAsync("OH", 100_000m, 200));
        Assert.Equal("nexus.amount_invalid", (await Assert.ThrowsAsync<DomainException>(() => In<NexusService, NexusThreshold>(s => s.SaveAsync("CA", 0m, null)))).Code);

        var report = await In<NexusService, SalesByState>(s => s.SalesByStateAsync(Mar1, new DateOnly(2026, 12, 31)));
        var tx = report.States.Single(s => s.Region == "TX");
        Assert.Equal((3_000m, 2, true, false), (tx.Sales, tx.Transactions, tx.OverThreshold, tx.HasAgency));
        Assert.False(report.States.Single(s => s.Region == "OH").OverThreshold);
        Assert.Equal("TX", Assert.Single(await In<NexusService, IReadOnlyList<StateSales>>(s => s.UnregisteredAsync(new DateOnly(2026, 6, 1)))).Region);

        // An agency for Texas settles it.
        await Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("Texas Comptroller", Region: "TX")));
        Assert.Empty(await In<NexusService, IReadOnlyList<StateSales>>(s => s.UnregisteredAsync(new DateOnly(2026, 6, 1))));
    }

    [Fact]
    public async Task On_the_cash_basis_tax_counts_as_invoices_are_paid()
    {
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [new SalesLineDraft(_widget.Id, null, 10m, 100m)])));
        Assert.Equal(1_082.50m, invoice.Total);
        var half = invoice.Total / 2m;
        await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(_acme.Id, Mar1.AddDays(9), _checking.Id, [new ApplyToInvoice(invoice.Id, half)])));
        await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(_acme.Id, new DateOnly(2026, 4, 10), _checking.Id, [new ApplyToInvoice(invoice.Id, half)])));

        Task<TaxLiabilityReport> Report(DateOnly from, DateOnly to, ReportBasis basis) => In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(from, to, basis));
        decimal StateTax(TaxLiabilityReport r) => r.Agencies.Single(a => a.Agency.Id == _stateDor.Id).Tax;
        var march = new DateOnly(2026, 3, 31);
        Assert.Equal(62.50m, StateTax(await Report(Mar1, march, ReportBasis.Accrual)));
        var cash = await Report(Mar1, march, ReportBasis.Cash);
        Assert.Equal((31.25m, ReportBasis.Cash), (StateTax(cash), cash.Basis));
        Assert.Equal(500m, cash.Agencies.Single(a => a.Agency.Id == _stateDor.Id).Rates.Single().Taxable);
        Assert.Equal(31.25m, StateTax(await Report(new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30), ReportBasis.Cash)));
        // What's owed at the end of March on the cash basis is what was collected by then.
        Assert.Equal(31.25m, cash.Agencies.Single(a => a.Agency.Id == _stateDor.Id).OwedAtEnd);
    }

    [Fact]
    public async Task Agencies_get_their_own_liability_account_under_sales_tax_payable()
    {
        var accounts = await _db.InDb(db => db.Accounts.AsNoTracking().ToListAsync());
        var parent = accounts.Single(a => a.Name == SalesTaxService.LiabilityParentName);
        var state = accounts.Single(a => a.Id == _stateDor.LiabilityAccountId);

        Assert.Equal(AccountType.OtherCurrentLiability, state.Type);
        Assert.Equal(parent.Id, state.ParentId);
        Assert.Equal("State Department of Revenue", state.Name);
        Assert.Equal("tax.agency_name_taken", await Refused(() => Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("city of springfield")))));

        // Creating a rate made a one-rate code of the same name; the city rate asked not to.
        var codes = await Tax(s => s.ListCodesAsync());
        Assert.Equal(["Springfield", "State"], codes.Select(c => c.Name));
    }

    [Fact]
    public async Task Invoices_charge_the_customers_tax_code_on_taxable_lines()
    {
        var invoice = await Invoice(_acme, Mar1, null, Widgets(2), Labor(1));

        Assert.Equal(_springfield.Id, invoice.TaxCodeId);
        Assert.Equal(250m, invoice.Subtotal);
        Assert.Equal(16.50m, invoice.TaxTotal);
        Assert.Equal(266.50m, invoice.Total);
        Assert.Equal([12.50m, 4.00m], invoice.Lines.Where(l => l.Kind == SalesLineKind.Tax).Select(l => l.Amount));
        Assert.Equal(-12.50m, await Balance(_stateDor.LiabilityAccountId));
        Assert.Equal(-4.00m, await Balance(_city.LiabilityAccountId));
        Assert.Equal(-250m, await Balance(_sales.Id));
    }

    [Fact]
    public async Task A_document_can_use_another_code_or_none()
    {
        var stateOnly = (await Tax(s => s.ListCodesAsync())).Single(c => c.Name == "State");
        var invoice = await Invoice(_acme, Mar1, stateOnly.Id, Widgets(1), Widgets(1, taxable: false));
        Assert.Equal(6.25m, invoice.TaxTotal);

        var untaxed = await Invoice(_acme, Mar1, Guid.Empty, Widgets(1));
        Assert.Null(untaxed.TaxCodeId);
        Assert.Equal(100m, untaxed.Total);
        Assert.DoesNotContain(untaxed.Lines, l => l.Kind == SalesLineKind.Tax);
    }

    [Fact]
    public async Task Exempt_customers_are_charged_nothing_until_the_certificate_expires()
    {
        var exempt = await Invoice(_reseller, Mar1, null, Widgets(1));
        Assert.Equal("Resale, certificate R-123", exempt.TaxExemption);
        Assert.Equal(100m, exempt.Total);
        Assert.Equal([0m, 0m], exempt.Lines.Where(l => l.Kind == SalesLineKind.Tax).Select(l => l.Amount));

        var expired = await Invoice(_reseller, new DateOnly(2026, 4, 1), null, Widgets(1));
        Assert.Null(expired.TaxExemption);
        Assert.Equal(108.25m, expired.Total);
    }

    [Fact]
    public async Task Credit_memos_and_receipts_carry_tax_too()
    {
        var credit = await In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(_acme.Id, Mar1, [Widgets(1)])));
        Assert.Equal(108.25m, credit.Total);
        Assert.Equal(6.25m, await Balance(_stateDor.LiabilityAccountId));

        var receipt = await In<SalesReceiptService, SalesReceipt>(s => s.CreateAsync(
            new CreateSalesReceiptCommand(null, Mar1, _checking.Id, [Widgets(1)], TaxCodeId: _springfield.Id)));
        Assert.Equal(108.25m, receipt.Total);
        Assert.Equal(0m, await Balance(_stateDor.LiabilityAccountId));
        Assert.Equal(0m, await Balance(_city.LiabilityAccountId));
    }

    [Fact]
    public async Task Estimates_keep_their_tax_code_when_invoiced()
    {
        var estimate = await In<EstimateService, Estimate>(s => s.CreateAsync(new SaveEstimateCommand(_acme.Id, Mar1, [Widgets(1, taxable: false), Widgets(1)])));
        Assert.Equal(8.25m, estimate.TaxTotal);

        var invoice = await In<EstimateService, Invoice>(s => s.ConvertToInvoiceAsync(estimate.Id, Mar1));
        Assert.Equal(_springfield.Id, invoice.TaxCodeId);
        Assert.Equal([false, true], invoice.Lines.Where(l => l.Kind == SalesLineKind.Item).Select(l => l.Taxable));
        Assert.Equal(208.25m, invoice.Total);

        var untaxed = await In<EstimateService, Estimate>(s => s.CreateAsync(new SaveEstimateCommand(_acme.Id, Mar1, [Widgets(1)], TaxCodeId: Guid.Empty)));
        var untaxedInvoice = await In<EstimateService, Invoice>(s => s.ConvertToInvoiceAsync(untaxed.Id, Mar1));
        Assert.Null(untaxedInvoice.TaxCodeId);
    }

    private async Task RetireSpringfieldAsync()
    {
        await In<CustomerService, Customer>(s => s.UpdateAsync(_acme.Id, new CustomerDetails("Acme")));
        await In<CustomerService, Customer>(s => s.UpdateAsync(_reseller.Id, new CustomerDetails("Reseller")));
        await Tax(s => s.SetCodeActiveAsync(_springfield.Id, false));
    }

    private Task<Invoice> Corrected(Invoice invoice, IReadOnlyList<SalesLineDraft>? lines = null, Guid? taxCode = null) =>
        In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(
            invoice.Date, lines ?? SalesLine.Drafts(invoice.Lines), "Corrected", Memo: "A new memo", TaxCodeId: taxCode)));

    private static decimal TotalOf(Invoice invoice) => invoice.Lines.Sum(l => l.Amount);

    [Fact]
    public async Task A_correction_keeps_the_rates_the_document_was_charged()
    {
        var invoice = await Invoice(_acme, Mar1, null, Widgets(10)); // 1,000 at 6.25% + 2%
        await Tax(s => s.UpdateRateAsync(_state.Id, new TaxRateDetails("State", _stateDor.Id, 7m)));

        var memoOnly = await Corrected(invoice);
        Assert.Equal(1_082.50m, TotalOf(memoOnly));
        Assert.Equal([6.25m, 2m], memoOnly.Lines.Where(l => l.Kind == SalesLineKind.Tax).OrderBy(l => l.LineNumber).Select(l => l.Rate));
        Assert.Equal(TotalOf(invoice), TotalOf(memoOnly));

        var moreLines = await Corrected(memoOnly, [Widgets(20)]);
        Assert.Equal(2_165m, TotalOf(moreLines)); // the tax follows the lines, at the same rates

        var fresh = await Invoice(_acme, Mar1, null, Widgets(10));
        Assert.Equal(1_090m, TotalOf(fresh)); // new documents take the new rate
    }

    [Fact]
    public async Task A_correction_keeps_the_exemption_the_document_had()
    {
        var invoice = await Invoice(_reseller, Mar1, null, Widgets(10));
        Assert.Equal(1_000m, TotalOf(invoice));
        await In<CustomerService, Customer>(s => s.UpdateAsync(_reseller.Id, new CustomerDetails("Reseller", TaxCodeId: _springfield.Id))); // the certificate's gone since

        var corrected = await In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(
            new DateOnly(2026, 3, 2), SalesLine.Drafts(invoice.Lines), "Corrected")));

        Assert.Equal(1_000m, TotalOf(corrected));
        Assert.Equal(invoice.TaxExemption, corrected.TaxExemption);
    }

    [Fact]
    public async Task A_document_under_a_retired_code_can_still_be_corrected()
    {
        var invoice = await Invoice(_acme, Mar1, null, Widgets(10));
        await RetireSpringfieldAsync();

        var kept = await Corrected(invoice, taxCode: _springfield.Id);
        Assert.Equal((1_082.50m, _springfield.Id), (TotalOf(kept), kept.TaxCodeId));
        Assert.Equal(1_082.50m, TotalOf(await Corrected(kept))); // leaving the code out keeps it too

        var choices = await Tax(s => s.ListChoicesForDocumentAsync(kept.TaxCodeId, kept.Lines));
        Assert.Equal(8.25m, Assert.Single(choices, c => c.Code.Id == _springfield.Id).CombinedPercent);
    }

    [Fact]
    public async Task Choosing_no_tax_or_another_code_on_a_correction_still_works()
    {
        var invoice = await Invoice(_acme, Mar1, null, Widgets(10));
        var other = await Tax(s => s.CreateCodeAsync(new TaxCodeDetails("State only", [_state.Id])));
        await Tax(s => s.UpdateRateAsync(_state.Id, new TaxRateDetails("State", _stateDor.Id, 7m)));

        Assert.Equal(1_070m, TotalOf(await Corrected(invoice, taxCode: other.Id))); // another code, as it stands today
        var untaxed = await Corrected((await In<InvoiceService, Invoice?>(s => s.GetAsync(invoice.Id)))!, taxCode: Guid.Empty);
        Assert.Equal((1_000m, (Guid?)null), (TotalOf(untaxed), untaxed.TaxCodeId));
    }

    [Fact]
    public async Task Inactive_codes_and_rates_are_refused()
    {
        Assert.Equal("tax.rate_in_code", await Refused(() => Tax(s => s.SetRateActiveAsync(_cityRate.Id, false))));
        Assert.Equal("tax.agency_has_rates", await Refused(() => Tax(s => s.SetAgencyActiveAsync(_city.Id, false))));

        Assert.Equal("tax.code_in_use", await Refused(() => Tax(s => s.SetCodeActiveAsync(_springfield.Id, false))));
        await RetireSpringfieldAsync();
        Assert.Equal("tax.code_inactive", await Refused(() => Invoice(_acme, Mar1, _springfield.Id, Widgets(1))));
        Assert.Equal("tax.code_inactive", await Refused(() => In<CustomerService, Customer>(s =>
            s.CreateAsync(new CustomerDetails("New", TaxCodeId: _springfield.Id)))));
        Assert.DoesNotContain(await Tax(s => s.ListChoicesAsync()), c => c.Code.Id == _springfield.Id);
    }

    [Fact]
    public async Task The_liability_report_breaks_sales_down_by_rate_and_agency()
    {
        await Invoice(_acme, Mar1, null, Widgets(2), Labor(1));                          // 250 sales, 200 taxable, 16.50 tax
        await Invoice(_reseller, Mar1, null, Widgets(1));                                 // 100 exempt
        await Invoice(_acme, Mar1, Guid.Empty, Widgets(1));                               // untaxed
        await In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(_acme.Id, Mar1, [Widgets(1)])));  // -100, -8.25
        await Invoice(_acme, new DateOnly(2026, 4, 1), null, Widgets(1));                 // next month: left out

        var report = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(Mar1, new DateOnly(2026, 3, 31)));

        Assert.Equal(100m, report.UntaxedSales);
        var state = report.Agencies.Single(a => a.Agency.Id == _stateDor.Id);
        var row = Assert.Single(state.Rates);
        Assert.Equal((250m, 50m, 100m, 100m, 6.25m), (row.TotalSales, row.NonTaxable, row.Exempt, row.Taxable, row.Tax));
        Assert.Equal(6.25m, state.OwedAtEnd);
        Assert.Equal(0m, state.OwedAtStart);
        Assert.Equal(2.00m, report.Agencies.Single(a => a.Agency.Id == _city.Id).Tax);
    }

    [Fact]
    public async Task Paying_tax_clears_the_agency_balance_and_can_be_voided()
    {
        await Invoice(_acme, Mar1, null, Widgets(2), Labor(1));

        Assert.Equal("taxpayment.adjustment_account_required", await Refused(() => In<SalesTaxPaymentService, SalesTaxPayment>(s =>
            s.PayAsync(new PaySalesTaxCommand(_stateDor.Id, Mar1, _checking.Id, 12m, 0.5m)))));
        Assert.Equal("sales.payment_account_type", await Refused(() => In<SalesTaxPaymentService, SalesTaxPayment>(s =>
            s.PayAsync(new PaySalesTaxCommand(_stateDor.Id, Mar1, _sales.Id, 12.50m)))));

        // 12.50 owed; a 0.50 penalty paid on top.
        var payment = await In<SalesTaxPaymentService, SalesTaxPayment>(s => s.PayAsync(
            new PaySalesTaxCommand(_stateDor.Id, new DateOnly(2026, 4, 20), _checking.Id, 13m, -0.5m, _penalties.Id, new DateOnly(2026, 3, 31))));

        Assert.Equal(0m, await Balance(_stateDor.LiabilityAccountId));
        Assert.Equal(0.5m, await Balance(_penalties.Id));
        var owed = await In<SalesTaxPaymentService, IReadOnlyDictionary<Guid, decimal>>(s => s.OwedAsync(new DateOnly(2026, 4, 30)));
        Assert.Equal(0m, owed[_stateDor.Id]);
        Assert.Equal(4m, owed[_city.Id]);

        var april = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(new DateOnly(2026, 4, 1), new DateOnly(2026, 4, 30)));
        var state = april.Agencies.Single(a => a.Agency.Id == _stateDor.Id);
        Assert.Equal((12.50m, 12.50m, 0m), (state.OwedAtStart, state.Paid, state.OwedAtEnd));

        await In<SalesTaxPaymentService, SalesTaxPayment>(s => s.VoidAsync(payment.Id, "Entered twice"));
        Assert.Equal(-12.50m, await Balance(_stateDor.LiabilityAccountId));
    }

    [Fact]
    public async Task Cash_basis_recognizes_tax_as_invoices_are_paid()
    {
        var invoice = await Invoice(_acme, Mar1, null, Widgets(2), Labor(1));
        await In<PaymentService, CustomerPayment>(s => s.ReceiveAsync(new ReceivePaymentCommand(
            _acme.Id, Mar1, _checking.Id, [new ApplyToInvoice(invoice.Id, 133.25m)])));

        Assert.Equal(-6.25m, await Balance(_stateDor.LiabilityAccountId, ReportBasis.Cash));
        Assert.Equal(-2.00m, await Balance(_city.LiabilityAccountId, ReportBasis.Cash));
        Assert.Equal(-12.50m, await Balance(_stateDor.LiabilityAccountId));
    }

    [Fact]
    public async Task The_liability_report_shows_the_percent_each_period_charged()
    {
        var stateOnly = await Tax(s => s.CreateCodeAsync(new TaxCodeDetails("State only", [_state.Id])));
        await Invoice(_acme, Mar1, stateOnly.Id, Widgets(1));
        await Tax(s => s.UpdateRateAsync(_state.Id, new TaxRateDetails("State", _stateDor.Id, 7m)));
        await Invoice(_acme, Mar1.AddDays(2), stateOnly.Id, Widgets(1));

        var report = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(Mar1, new DateOnly(2026, 3, 31)));

        Assert.Equal([6.25m, 7m], report.Agencies.Single(a => a.Agency.Id == _stateDor.Id).Rates.Select(r => r.Percent));
    }

    [Fact]
    public async Task A_rate_change_from_a_date_applies_to_documents_dated_from_then()
    {
        await Tax(s => s.SetRateChangeAsync(_state.Id, new DateOnly(2026, 4, 1), 7m));
        // Entered after the change, but dated before it: the old rate.
        var march = await Invoice(_acme, Mar1, null, Widgets(1));
        var april = await Invoice(_acme, new DateOnly(2026, 4, 2), null, Widgets(1));
        decimal StateTax(Invoice i) => i.Lines.Where(l => l.Kind == SalesLineKind.Tax && l.TaxRateId == _state.Id).Sum(l => l.Amount);
        Assert.Equal((6.25m, 7m), (StateTax(march), StateTax(april)));

        var rate = await Tax(s => s.SetRateChangeAsync(_state.Id, new DateOnly(2026, 4, 1), null));
        Assert.Empty(rate.Changes);
        Assert.Equal("tax.rate_change_missing", await Refused(() => Tax(s => s.SetRateChangeAsync(_state.Id, new DateOnly(2026, 4, 1), null))));
    }

    [Fact]
    public async Task A_certificate_exempts_only_from_the_day_it_takes_effect()
    {
        var shop = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("New reseller", TaxCodeId: _springfield.Id,
            ExemptionCertificate: "R-9", ExemptionReason: ExemptionReason.Resale, ExemptionStartsOn: new DateOnly(2026, 4, 1))));
        var march = await Invoice(shop, Mar1, null, Widgets(1));
        var april = await Invoice(shop, new DateOnly(2026, 4, 2), null, Widgets(1));
        Assert.True(march.Lines.Where(l => l.Kind == SalesLineKind.Tax).Sum(l => l.Amount) > 0m);
        Assert.Equal(0m, april.Lines.Where(l => l.Kind == SalesLineKind.Tax).Sum(l => l.Amount));
        Assert.Equal("customer.exemption_dates", await Refused(() => In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Odd dates", TaxCodeId: _springfield.Id,
            ExemptionCertificate: "R-10", ExemptionReason: ExemptionReason.Resale, ExemptionExpiresOn: Mar1, ExemptionStartsOn: new DateOnly(2026, 4, 1))))));
    }

    [Fact]
    public async Task A_certificate_for_some_states_exempts_only_their_tax()
    {
        var texas = await Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("Texas Comptroller", Region: "TX")));
        var oklahoma = await Tax(s => s.CreateAgencyAsync(new TaxAgencyDetails("Oklahoma Tax Commission", Region: "OK")));
        var texasRate = await Tax(s => s.CreateRateAsync(new TaxRateDetails("Texas", texas.Id, 6.25m), createCode: false));
        var oklahomaRate = await Tax(s => s.CreateRateAsync(new TaxRateDetails("Oklahoma", oklahoma.Id, 4.5m), createCode: false));
        var both = await Tax(s => s.CreateCodeAsync(new TaxCodeDetails("Texas and Oklahoma", [texasRate.Id, oklahomaRate.Id])));
        var shop = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Texas reseller", TaxCodeId: both.Id,
            ExemptionCertificate: "TX-1", ExemptionReason: ExemptionReason.Resale, ExemptionRegions: "tx")));

        var invoice = await Invoice(shop, Mar1, null, Widgets(10));
        Assert.Equal("Resale, certificate TX-1, for TX", invoice.TaxExemption);
        Assert.Equal([0m, 45m], invoice.Lines.Where(l => l.Kind == SalesLineKind.Tax).OrderBy(l => l.LineNumber).Select(l => l.Amount));
        Assert.Equal(0m, await Balance(texas.LiabilityAccountId));
        Assert.Equal(-45m, await Balance(oklahoma.LiabilityAccountId));

        // A correction keeps what the exemption covered, though the certificate has gone since.
        await In<CustomerService, Customer>(s => s.UpdateAsync(shop.Id, new CustomerDetails("Texas reseller", TaxCodeId: both.Id)));
        var corrected = await Corrected(invoice, [Widgets(20)]);
        Assert.Equal([0m, 90m], corrected.Lines.Where(l => l.Kind == SalesLineKind.Tax).OrderBy(l => l.LineNumber).Select(l => l.Amount));

        var report = await In<SalesTaxReports, TaxLiabilityReport>(s => s.LiabilityAsync(Mar1, new DateOnly(2026, 3, 31)));
        var texasRow = Assert.Single(report.Agencies.Single(a => a.Agency.Id == texas.Id).Rates);
        var oklahomaRow = Assert.Single(report.Agencies.Single(a => a.Agency.Id == oklahoma.Id).Rates);
        Assert.Equal((2_000m, 0m, 0m), (texasRow.Exempt, texasRow.Taxable, texasRow.Tax));
        Assert.Equal((0m, 2_000m, 90m), (oklahomaRow.Exempt, oklahomaRow.Taxable, oklahomaRow.Tax));
    }

    [Fact]
    public async Task A_typed_tax_amount_is_charged_and_kept_while_the_lines_are()
    {
        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [Widgets(10)], TaxAmount: 80m)));
        Assert.Equal(1_080m, TotalOf(invoice)); // 82.50 worked out
        Assert.Equal(80m, TaxCalculator.TypedTax(invoice.Lines, invoice.TaxExemption));
        Assert.Equal(-80m, await Balance(_stateDor.LiabilityAccountId) + await Balance(_city.LiabilityAccountId));

        var memoOnly = await Corrected(invoice);
        Assert.Equal(1_080m, TotalOf(memoOnly));
        var moreLines = await Corrected(memoOnly, [Widgets(20)]);
        Assert.Equal(2_165m, TotalOf(moreLines)); // what it was typed for changed: worked out again
        var typedAgain = await In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(Mar1, [Widgets(20)], "Typed", TaxAmount: 160m)));
        Assert.Equal(2_160m, TotalOf(typedAgain));
        var workedOut = await In<InvoiceService, Invoice>(s => s.ChangeAsync(invoice.Id, new ChangeInvoiceCommand(Mar1, [Widgets(20)], "Worked out", WorkOutTax: true)));
        Assert.Equal(2_165m, TotalOf(workedOut));

        var receipt = await In<SalesReceiptService, SalesReceipt>(s => s.CreateAsync(
            new CreateSalesReceiptCommand(null, Mar1, _checking.Id, [Widgets(1)], TaxCodeId: _springfield.Id, TaxAmount: 8m)));
        Assert.Equal(108m, receipt.Total);
        var credit = await In<CreditService, CreditMemo>(s => s.CreateCreditMemoAsync(new CreateCreditMemoCommand(_acme.Id, Mar1, [Widgets(1)], TaxAmount: 8.30m)));
        Assert.Equal(108.30m, credit.Total);

        Assert.Equal("tax.typed_without_code", await Refused(() => In<InvoiceService, Invoice>(s =>
            s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [Widgets(1)], TaxCodeId: Guid.Empty, TaxAmount: 5m)))));
        Assert.Equal("tax.typed_no_rate", await Refused(() => In<InvoiceService, Invoice>(s =>
            s.CreateAsync(new CreateInvoiceCommand(_reseller.Id, Mar1, [Widgets(1)], TaxAmount: 5m)))));
        Assert.Equal("tax.typed_out_of_range", await Refused(() => In<InvoiceService, Invoice>(s =>
            s.CreateAsync(new CreateInvoiceCommand(_acme.Id, Mar1, [Widgets(1), Labor(1)], TaxAmount: 101m)))));
    }

    [Fact]
    public async Task A_return_is_due_after_its_period_until_paid()
    {
        await Tax(s => s.UpdateAgencyAsync(_stateDor.Id, new TaxAgencyDetails("State Department of Revenue", FilingFrequency.Monthly, "ST-1", DueDays: 15)));
        await Invoice(_acme, Mar1, null, Widgets(1));
        var periodEnd = new DateOnly(2026, 3, 31);
        var today = new DateOnly(2026, 4, 3);

        var due = (await In<SalesTaxPaymentService, IReadOnlyList<ReturnDue>>(s => s.ReturnsDueAsync(today))).Single(r => r.Agency.Id == _stateDor.Id);
        Assert.Equal((periodEnd, new DateOnly(2026, 4, 15)), (due.To, due.DueOn));
        await In<SalesTaxPaymentService, SalesTaxPayment>(s => s.PayAsync(new PaySalesTaxCommand(_stateDor.Id, today, _checking.Id, due.Owed, PeriodEnd: periodEnd)));
        Assert.DoesNotContain(await In<SalesTaxPaymentService, IReadOnlyList<ReturnDue>>(s => s.ReturnsDueAsync(today)), r => r.Agency.Id == _stateDor.Id);
    }

    [Fact]
    public async Task A_return_recorded_as_filed_leaves_the_to_do_list()
    {
        await Tax(s => s.UpdateAgencyAsync(_stateDor.Id, new TaxAgencyDetails("State Department of Revenue", FilingFrequency.Monthly, "ST-1", DueDays: 15)));
        await Invoice(_acme, Mar1, null, Widgets(1));
        var today = new DateOnly(2026, 4, 3);
        var due = (await In<SalesTaxPaymentService, IReadOnlyList<ReturnDue>>(s => s.ReturnsDueAsync(today))).Single(r => r.Agency.Id == _stateDor.Id);

        var filing = await In<SalesTaxPaymentService, SalesTaxFiling>(s => s.RecordFilingAsync(new RecordFilingCommand(_stateDor.Id, new DateOnly(2026, 3, 15), today, due.Owed, "CONF-881")));
        Assert.Equal((Mar1, new DateOnly(2026, 3, 31), "CONF-881"), (filing.PeriodFrom, filing.PeriodTo, filing.Reference!));
        Assert.DoesNotContain(await In<SalesTaxPaymentService, IReadOnlyList<ReturnDue>>(s => s.ReturnsDueAsync(today)), r => r.Agency.Id == _stateDor.Id);
        Assert.Equal("taxfiling.already_filed", await Refused(() =>
            In<SalesTaxPaymentService, SalesTaxFiling>(s => s.RecordFilingAsync(new RecordFilingCommand(_stateDor.Id, new DateOnly(2026, 3, 31), today, 0m)))));

        await _db.InScope(async sp => { await sp.GetRequiredService<SalesTaxPaymentService>().RemoveFilingAsync(filing.Id); return true; });
        Assert.Contains(await In<SalesTaxPaymentService, IReadOnlyList<ReturnDue>>(s => s.ReturnsDueAsync(today)), r => r.Agency.Id == _stateDor.Id);
    }

    [Fact]
    public async Task A_paid_period_has_nothing_left_to_pay()
    {
        await Invoice(_acme, Mar1, null, Widgets(1));
        var periodEnd = new DateOnly(2026, 3, 31);
        var owed = (await In<SalesTaxPaymentService, IReadOnlyDictionary<Guid, decimal>>(s => s.OwedForPeriodAsync(periodEnd)))[_stateDor.Id];
        Assert.True(owed > 0m);

        await In<SalesTaxPaymentService, SalesTaxPayment>(s => s.PayAsync(new PaySalesTaxCommand(_stateDor.Id, periodEnd.AddDays(20), _checking.Id, owed, PeriodEnd: periodEnd)));

        Assert.Equal(0m, (await In<SalesTaxPaymentService, IReadOnlyDictionary<Guid, decimal>>(s => s.OwedForPeriodAsync(periodEnd)))[_stateDor.Id]);
    }

    private async Task<IReadOnlyList<ReturnDue>> DueOn(int year, int month, int day) =>
        [.. (await In<SalesTaxPaymentService, IReadOnlyList<ReturnDue>>(s => s.ReturnsDueAsync(new DateOnly(year, month, day)))).Where(r => r.Agency.Id == _stateDor.Id)];

    private Task<SalesTaxPayment> PayFor(DateOnly date, decimal amount, DateOnly? periodEnd) =>
        In<SalesTaxPaymentService, SalesTaxPayment>(s => s.PayAsync(new PaySalesTaxCommand(_stateDor.Id, date, _checking.Id, amount, PeriodEnd: periodEnd)));

    private static readonly DateOnly Mar31 = new(2026, 3, 31);
    private static readonly DateOnly Apr30 = new(2026, 4, 30);

    /// <summary>March's tax is for one widget and April's for two: each return keeps its own amount (NY7).</summary>
    private async Task<decimal> TwoUnfiledMonths()
    {
        await Tax(s => s.UpdateAgencyAsync(_stateDor.Id, new TaxAgencyDetails("State Department of Revenue", FilingFrequency.Monthly, "ST-1", DueDays: 15)));
        await Invoice(_acme, Mar1, null, Widgets(1));
        await Invoice(_acme, new DateOnly(2026, 4, 10), null, Widgets(2));
        return Assert.Single(await DueOn(2026, 4, 3)).Owed;
    }

    [Fact]
    public async Task A_return_nobody_filed_stays_due_when_the_next_period_ends()
    {
        var march = await TwoUnfiledMonths();

        Assert.Equal([(Mar31, march), (Apr30, 2m * march)], (await DueOn(2026, 5, 3)).Select(r => (r.To, r.Owed)));

        await In<SalesTaxPaymentService, SalesTaxFiling>(s => s.RecordFilingAsync(new RecordFilingCommand(_stateDor.Id, Mar31, new DateOnly(2026, 5, 3), march)));
        Assert.Equal([(Apr30, 2m * march)], (await DueOn(2026, 5, 3)).Select(r => (r.To, r.Owed)));
        // A year on, what's still not dealt with has left the list.
        Assert.Empty(await DueOn(2027, 6, 1));
    }

    [Fact]
    public async Task Paying_a_late_period_takes_only_that_one_off_the_list()
    {
        var march = await TwoUnfiledMonths();
        await PayFor(new DateOnly(2026, 5, 3), march, Mar31);

        Assert.Equal([(Apr30, 2m * march)], (await DueOn(2026, 5, 3)).Select(r => (r.To, r.Owed)));
        Assert.Equal(2m * march, (await In<SalesTaxPaymentService, IReadOnlyDictionary<Guid, decimal>>(s => s.OwedForPeriodAsync(Apr30)))[_stateDor.Id]);
    }

    [Fact]
    public async Task One_payment_for_both_periods_takes_both_off_the_list()
    {
        var march = await TwoUnfiledMonths();
        await PayFor(new DateOnly(2026, 5, 3), 3m * march, Apr30);
        Assert.Empty(await DueOn(2026, 5, 3));
    }

    [Fact]
    public async Task Tax_paid_without_the_pay_page_pays_the_oldest_period_first()
    {
        var march = await TwoUnfiledMonths();
        // As a journal entry, which doesn't say what it's for, dated in April like most payments of March's tax.
        var entry = await In<PostingEngine, JournalEntry>(s => s.PostAsync(new PostJournalEntryCommand(new DateOnly(2026, 4, 15),
            [JournalLineDraft.Dr(_stateDor.LiabilityAccountId, march), JournalLineDraft.Cr(_checking.Id, march)], "March sales tax")));
        Assert.Equal([(Apr30, 2m * march)], (await DueOn(2026, 5, 3)).Select(r => (r.To, r.Owed)));

        await In<PostingEngine, JournalEntry>(s => s.VoidAsync(entry.Id, "Entered twice"));
        Assert.Equal([Mar31, Apr30], (await DueOn(2026, 5, 3)).Select(r => r.To));
    }

    [Fact]
    public async Task A_period_paid_a_little_short_is_dealt_with_and_its_tax_is_still_what_the_return_reported()
    {
        var march = await TwoUnfiledMonths();
        await PayFor(new DateOnly(2026, 4, 15), march - 0.02m, Mar31);

        Assert.Equal([Apr30], (await DueOn(2026, 5, 3)).Select(r => r.To));
        var periods = (await In<SalesTaxPaymentService, IReadOnlyList<TaxPeriod>>(s => s.PeriodsAsync(new DateOnly(2026, 5, 3)))).Where(p => p.Agency.Id == _stateDor.Id).ToList();
        Assert.Equal(12, periods.Count);
        Assert.Equal((march, 0.02m, true), (periods[^2].Tax, periods[^2].Unpaid, periods[^2].Paid));
        Assert.Equal((2m * march, 2m * march, false), (periods[^1].Tax, periods[^1].Unpaid, periods[^1].Paid));
    }
}
