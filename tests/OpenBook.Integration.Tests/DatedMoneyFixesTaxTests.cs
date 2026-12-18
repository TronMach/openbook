using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Ledger;
using OpenBook.Application.Sales;
using OpenBook.Application.SalesTax;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Integration.Tests;

/// <summary>A return gives back the tax its invoice charged (2026-12-18 audit, B1-4).</summary>
public sealed class DatedMoneyFixesTaxTests : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    private Task<T> In<TService, T>(Func<TService, Task<T>> work) where TService : notnull =>
        _db.InScope(sp => work(sp.GetRequiredService<TService>()));

    [Fact]
    public async Task A_return_received_after_a_rate_rise_credits_the_tax_the_invoice_charged()
    {
        var income = await _db.CreateAccount("Product Sales", AccountType.Income, "4100");
        var gizmo = await In<ItemService, Item>(s => s.CreateAsync(new ItemDetails("Gizmo", ItemType.NonInventory, income.Id, 100m)));
        var acme = await In<CustomerService, Customer>(s => s.CreateAsync(new CustomerDetails("Acme")));
        var agency = await In<SalesTaxService, TaxAgency>(s => s.CreateAgencyAsync(new TaxAgencyDetails("State DOR")));
        var rate = await In<SalesTaxService, TaxRate>(s => s.CreateRateAsync(new TaxRateDetails("State", agency.Id, 8m), createCode: false));
        var code = await In<SalesTaxService, TaxCode>(s => s.CreateCodeAsync(new TaxCodeDetails("State only", [rate.Id])));
        await In<SalesTaxService, TaxRate>(s => s.SetRateChangeAsync(rate.Id, new DateOnly(2026, 4, 1), 9m));

        var invoice = await In<InvoiceService, Invoice>(s => s.CreateAsync(new CreateInvoiceCommand(acme.Id, new DateOnly(2026, 3, 20),
            [new SalesLineDraft(gizmo.Id, null, 2m, 100m)], TaxCodeId: code.Id)));
        var charged = invoice.Lines.Where(l => l.Kind == SalesLineKind.Tax).Sum(l => l.Amount);
        Assert.Equal(16m, charged);

        var returnable = (await In<ReturnService, IReadOnlyList<ReturnableLine>>(s => s.ReturnableAsync(invoice.Id))).Where(r => r.Returnable > 0m).ToList();
        var authorization = await In<ReturnService, ReturnAuthorization>(s => s.CreateAsync(new SaveReturnCommand(acme.Id, new DateOnly(2026, 4, 10),
            returnable.Select(r => r.Line.ToDraft() with { Quantity = 1m }).ToList(), "Broken", invoice.Id)));
        var memo = await In<ReturnService, CreditMemo>(s => s.ReceiveAsync(authorization.Id, new ReceiveReturnCommand(new DateOnly(2026, 4, 10))));

        // Half the goods back: half the 16.00 the invoice charged, not 9% of 100.
        Assert.Equal(8m, memo.Lines.Where(l => l.Kind == SalesLineKind.Tax).Sum(l => l.Amount));
    }
}
