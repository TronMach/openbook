using System.Text.RegularExpressions;
using OpenBook.Application.Reporting;
using OpenBook.Application.Sales;

namespace OpenBook.Web.Security;

/// <summary>
/// Applies the customer filter (L22) to a signed-in request of someone with a permission set, before any page or
/// endpoint reads: a set limited to its people's own customers leaves everyone else's out of every query, so a record
/// out of reach answers "not found" as a missing one does. <see cref="Operations"/> does the same for each interactive action.
/// The built-in roles always reach every customer, so their requests skip the lookup.
/// </summary>
/// <remarks>
/// A backstop as well: an address that names a customer or a sales record by id (<c>/sales/invoices/{id}/…</c>,
/// <c>/api/customers/{id}/emails</c>) answers 404 when that record is out of reach, before the page or endpoint runs, so
/// what hangs off a record (its emails, links, schedules) can't be read through it even where its own query isn't filtered.
/// </remarks>
public sealed partial class CustomerScopeMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated == true && http.User.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim)
            && !AccessRules.OpenWithCostHidden(http.Request.Path)
            && await http.RequestServices.GetRequiredService<CustomerAccess>().HideCostAsync(http.RequestAborted))
        {
            // What is about cost (S5), for any session, as for the whole business below.
            if (http.Request.Path.StartsWithSegments("/api"))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { code = CostHiddenReports.RefusedCode, message = CostHiddenReports.RefusedMessage });
            }
            else
            {
                http.Response.Redirect("/access-denied?reason=hide-cost");
            }

            return;
        }

        if (http.User.Identity?.IsAuthenticated == true && http.User.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim)
            && !AccessRules.OpenWithListPriceHidden(http.Request.Path)
            && await http.RequestServices.GetRequiredService<CustomerAccess>().HideListPriceAsync(http.RequestAborted))
        {
            // What shows or sets list prices (S4), for any session, from the database as above.
            if (http.Request.Path.StartsWithSegments("/api"))
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                await http.Response.WriteAsJsonAsync(new { code = ListPriceHiddenReports.RefusedCode, message = ListPriceHiddenReports.RefusedMessage });
            }
            else
            {
                http.Response.Redirect("/access-denied?reason=hide-list-price");
            }

            return;
        }

        if (http.User.Identity?.IsAuthenticated == true && http.User.HasClaim(c => c.Type == WebSecurity.PermissionSetClaim)
            && !(await http.RequestServices.GetRequiredService<CustomerAccess>().ApplyAsync(http.RequestAborted)).All)
        {
            // Reports about the whole business (S3); the sign-in's claim hides them from menus, this holds for any session.
            if (!AccessRules.OpenToOwnCustomers(http.Request.Path))
            {
                if (http.Request.Path.StartsWithSegments("/api"))
                {
                    http.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await http.Response.WriteAsJsonAsync(new { code = CustomerScopedReports.RefusedCode, message = CustomerScopedReports.RefusedMessage });
                }
                else
                {
                    http.Response.Redirect("/access-denied?reason=own-customers");
                }

                return;
            }

            if (RecordOf(http.Request.Path.Value) is var (type, id)
                && !await http.RequestServices.GetRequiredService<ICustomerFilter>().InReachAsync(type, id, http.RequestAborted))
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
        }

        await next(http);
    }

    /// <summary>The customer or sales record a path names, by its audit entity type.</summary>
    public static (string Type, Guid Id)? RecordOf(string? path)
    {
        if (path is null || Record().Match(path) is not { Success: true } m)
            return null;
        var sales = m.Groups["sales"].Success;
        string? type = m.Groups["kind"].Value switch
        {
            "customers" => "customer",
            "invoices" => "invoice",
            "estimates" => "estimate",
            "orders" => "sales_order",
            "receipts" => "sales_receipt",
            "credit-memos" => "credit_memo",
            "payments" => "payment",
            "refunds" => "refund",
            "retainers" => "retainer",
            "write-offs" => "write_off",
            "recurring-invoices" => "recurring_invoice",
            "recurring" when sales => "recurring_invoice",
            "returns" when sales => "return_authorization",
            _ => null,
        };
        return type is null ? null : (type, Guid.Parse(m.Groups["id"].Value));
    }

    [GeneratedRegex("^(?:/api)?(?<sales>/sales)?/(?<kind>[a-z-]+)/(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})(?:/|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Record();
}
