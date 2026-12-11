using System.Globalization;
using OpenBook.Domain.Common;

namespace OpenBook.Domain.Companies;

/// <summary>Which customers a permission set reaches in the sales area: every one, or only the person's own.</summary>
public enum CustomerScope
{
    /// <summary>Every customer, as with the built-in roles.</summary>
    All = 0,

    /// <summary>
    /// Only customers whose responsible person (their own, else the nearest up the tree) is the worker linked to the
    /// person signing in (<c>Worker.Username</c>). Someone with no linked worker reaches none.
    /// </summary>
    Own = 1,
}

/// <summary>
/// A named set of permissions finer than the four roles: a level for each area of the books (the API scope areas,
/// <see cref="ApiScopes.Areas"/>), none, view-only, standard or accountant. A user is given a set in place of a
/// built-in role. Admin things (users, backups, export, webhooks, add-ins, system settings) need the admin role,
/// so no set reaches them. Deactivated, never deleted; names unique ignoring case.
/// </summary>
public sealed class PermissionSet
{
    public const int MaxNameLength = 60;

    private PermissionSet()
    {
        Name = string.Empty;
        Levels = string.Empty;
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; }
    public string? Description { get; private set; }

    /// <summary>"area:Role" pairs, comma-separated, in area order; areas left out are none.</summary>
    public string Levels { get; private set; }

    /// <summary>Which customers the set reaches; <see cref="CustomerScope.All"/> unless chosen.</summary>
    public CustomerScope CustomerScope { get; private set; }

    /// <summary>
    /// Leaves out what items cost (purchase, average and FIFO cost, stock value, margins, landed costs) on pages, reports
    /// and API answers (L22 S5). For any set, such as a salesperson's or a warehouse clerk's.
    /// </summary>
    public bool HideCost { get; private set; }

    /// <summary>
    /// Leaves out items' own (list) prices: the item page, the item center, the line picker without a customer, the item
    /// API and the product list's price column (L22 S4). Documents still price lines from the customer's price list, then
    /// level and rules, then the item's price, so the price a customer pays shows on their documents. For any set.
    /// </summary>
    public bool HideListPrice { get; private set; }

    /// <summary>
    /// How far, in percent, the person may price a line below the customer's own price (price list, then level, then the
    /// item's price) without approval, the document's discount included (L22 S6); null for no limit. A quote or sales order
    /// past it waits for approval, and an invoice or sales receipt past it is refused.
    /// </summary>
    public decimal? MaxDiscountPercent { get; private set; }

    public bool IsActive { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    public static PermissionSet Create(string name, string? description, IReadOnlyDictionary<string, UserRole> levels, DateTimeOffset now,
        CustomerScope customerScope = CustomerScope.All, bool hideCost = false)
    {
        var set = new PermissionSet { Id = Guid.CreateVersion7(), IsActive = true, CreatedAt = now.ToUniversalTime(), HideCost = hideCost };
        set.Update(name, description, levels);
        set.SetCustomerScope(customerScope);
        return set;
    }

    public void SetHideCost(bool hide) => HideCost = hide;

    public void SetHideListPrice(bool hide) => HideListPrice = hide;

    /// <param name="percent">0 to 100 with at most two decimals; null for no limit.</param>
    public void SetMaxDiscount(decimal? percent)
    {
        if (percent is { } p && (p < 0m || p > 100m || decimal.Round(p, 2) != p))
            throw new DomainException("permission_set.discount_invalid", "The discount limit is a percentage from 0 to 100, with at most two decimals.");
        MaxDiscountPercent = percent;
    }

    public void SetCustomerScope(CustomerScope scope)
    {
        if (!Enum.IsDefined(scope))
            throw new DomainException("permission_set.customer_scope_invalid", "Customers are all of them, or only the person's own.");
        CustomerScope = scope;
    }

    public void Update(string name, string? description, IReadOnlyDictionary<string, UserRole> levels)
    {
        Name = Text.Optional(name, MaxNameLength, "permission_set.name_too_long", "Name")
            ?? throw new DomainException("permission_set.name_required", "Give the permission set a name.");
        Description = Text.Optional(description, 200, "permission_set.description_too_long", "Description");
        Levels = Format(levels);
    }

    public void Deactivate() => IsActive = false;

    public void Reactivate() => IsActive = true;

    /// <summary>Each area's level; areas left out have none.</summary>
    public IReadOnlyDictionary<string, UserRole> LevelMap => Parse(Levels);

    /// <summary>The highest level in the set: the role it counts as where a role is asked (two-factor requirement, labels).</summary>
    public UserRole Highest => LevelMap.Values.DefaultIfEmpty(UserRole.ViewOnly).Max();

    public static string Format(IReadOnlyDictionary<string, UserRole> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        foreach (var (area, level) in levels)
        {
            if (!ApiScopes.Areas.ContainsKey(area))
                throw new DomainException("permission_set.area_invalid", $"'{area}' isn't an area. Areas: {string.Join(", ", ApiScopes.Areas.Keys)}.");
            if (level is not (UserRole.ViewOnly or UserRole.Standard or UserRole.Accountant))
                throw new DomainException("permission_set.level_invalid", "An area's level is view-only, standard or accountant; admin things need the admin role.");
        }

        if (levels.Count == 0)
            throw new DomainException("permission_set.empty", "Give the set at least one area.");
        return string.Join(',', ApiScopes.Areas.Keys.Where(levels.ContainsKey).Select(a => $"{a}:{levels[a]}"));
    }

    public static IReadOnlyDictionary<string, UserRole> Parse(string? levels) =>
        (levels ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split(':'))
            .Where(p => p.Length == 2 && Enum.TryParse<UserRole>(p[1], out _))
            .ToDictionary(p => p[0], p => Enum.Parse<UserRole>(p[1]), StringComparer.Ordinal);

    public static string Describe(UserRole? level) => level switch
    {
        null => "none",
        UserRole.ViewOnly => "view",
        UserRole.Standard => "standard",
        UserRole.Accountant => "accountant",
        _ => level.Value.ToString().ToLower(CultureInfo.InvariantCulture),
    };
}
