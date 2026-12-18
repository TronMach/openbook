using Microsoft.Extensions.DependencyInjection;
using OpenBook.Application.Accounts;
using OpenBook.Application.Inventory;
using OpenBook.Application.Projects;
using OpenBook.Application.Sales;
using OpenBook.Domain.Accounts;
using OpenBook.Domain.Common;
using OpenBook.Domain.Sales;
using Xunit.Abstractions;

namespace OpenBook.Integration.Tests;

/// <summary>
/// Audit 2026-12-18 (F1-08): a name made only of control characters is no name, so a required name stays required.
/// </summary>
public sealed class BlankNameTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly LedgerDatabase _db = new();

    public Task InitializeAsync() => _db.InitializeAsync();

    public Task DisposeAsync() => _db.DisposeAsync();

    [Theory]
    [InlineData("\u0001")]
    [InlineData("\u0001 \u0002")]
    [InlineData(" \u0000\t")]
    public async Task A_name_of_only_control_characters_is_refused_like_an_empty_one(string name)
    {
        var error = await Record.ExceptionAsync(() => _db.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails(name))));
        var customers = await _db.InScope(sp => sp.GetRequiredService<CustomerService>().ListAsync(new DateOnly(2026, 1, 1)));
        output.WriteLine($"{error?.GetType().Name}; names: {string.Join("|", customers.Select(c => $"[{c.Customer.DisplayName}]"))}");
        var refused = Assert.IsType<DomainException>(error);
        Assert.Equal("customer.name_required", refused.Code);
        Assert.Empty(customers);
    }

    [Fact]
    public async Task Control_characters_inside_a_name_are_still_cleaned_out()
    {
        var customer = await _db.InScope(sp => sp.GetRequiredService<CustomerService>().CreateAsync(new CustomerDetails(" Ac\u0001me ")));
        Assert.Equal("Acme", customer.DisplayName);
    }

    [Fact]
    public async Task A_person_of_only_control_characters_in_the_people_file_is_an_error_row()
    {
        var preview = await _db.InScope(sp => sp.GetRequiredService<ProjectImportService>().PreviewAsync(ProjectImportKind.People, "Name,Role\n\u0001,Staff\nDana,Partner\n"));
        output.WriteLine(string.Join("\n", preview.Rows.Select(r => $"{r.Line} {r.Status} {r.Message}")));
        Assert.Equal(1, preview.NewCount);
        Assert.Equal(1, preview.ErrorCount);
    }
}
