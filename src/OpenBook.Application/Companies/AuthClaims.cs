using System.Security.Claims;
using OpenBook.Domain.Companies;

namespace OpenBook.Application.Companies;

/// <summary>
/// The claims that carry a permission set on a signed-in principal (cookie or API key), shared by the web host,
/// which issues and checks them, and the API, which filters results by them.
/// </summary>
public static class AuthClaims
{
    /// <summary>On the principal of a user with a permission set; their levels are <see cref="Area"/>s ("sales:Standard").</summary>
    public const string PermissionSet = "openbook:permission-set";
    public const string Area = "openbook:area";

    /// <summary>
    /// On the principal of a user whose permission set reaches only their own customers (L22): menus and links leave out
    /// what covers the whole business. What they reach is worked out from the database each request, not from this.
    /// </summary>
    public const string OwnCustomers = "openbook:own-customers";

    /// <summary>On the principal of a user whose permission set hides what items cost (L22 S5), for pages and menus.</summary>
    public const string HideCost = "openbook:hide-cost";

    /// <summary>Whether what items cost is left out for this principal (L22 S5).</summary>
    public static bool HidesCost(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(c => c.Type == HideCost);
    }

    /// <summary>On the principal of a user whose permission set hides items' own (list) prices (L22 S4), for pages.</summary>
    public const string HideListPrice = "openbook:hide-list-price";

    /// <summary>Whether items' own (list) prices are left out for this principal (L22 S4).</summary>
    public static bool HidesListPrice(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(c => c.Type == HideListPrice);
    }

    /// <summary>On the principal of someone who sees only their own pay (<see cref="User.OwnPayOnly"/>): every path but a short list is refused.</summary>
    public const string OwnPayOnly = "openbook:own-pay-only";

    /// <summary>On the principal of a user an admin said is an employee, so menus offer their own pay. Whose it is comes from the database each time.</summary>
    public const string HasOwnPay = "openbook:has-own-pay";

    public static bool SeesOnlyOwnPay(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(c => c.Type == OwnPayOnly);
    }

    /// <summary>On a principal signed in with a key limited to some areas; the areas are <see cref="Scope"/>s.</summary>
    public const string Scoped = "obk:scoped";
    public const string Scope = "obk:scope";

    /// <summary>
    /// Whether the user may enter records in an area, for an endpoint that reaches several: their level, and a limited
    /// key's scope. Paths are checked by AccessRules; this is for what crosses areas behind one path.
    /// </summary>
    public static bool MayWrite(ClaimsPrincipal user, string area) =>
        LevelIn(user, area) >= UserRole.Standard
        && (!user.HasClaim(Scoped, "true") || user.HasClaim(Scope, $"{area}:write"));

    /// <summary>The same for reading: any level in the area, and for a limited key a scope in it.</summary>
    public static bool MayRead(ClaimsPrincipal user, string area) =>
        LevelIn(user, area) is not null
        && (!user.HasClaim(Scoped, "true") || user.HasClaim(Scope, $"{area}:read") || user.HasClaim(Scope, $"{area}:write"));

    /// <summary>Whether the user may read a record of this kind (by its audit entity type): its area, <see cref="RecordAreas.Of"/>. What's kept with a record (files, notes) follows this.</summary>
    public static bool MayReadRecord(ClaimsPrincipal user, string? entityType) =>
        RecordAreas.Of(entityType ?? string.Empty) is var area && (area == "payroll" ? SeesPayroll(user) : MayRead(user, area));

    /// <summary>Whether the user may see what people are paid: accountant level in payroll, as the payroll pages themselves ask.</summary>
    public static bool SeesPayroll(ClaimsPrincipal user) => LevelIn(user, "payroll") >= UserRole.Accountant && MayRead(user, "payroll");

    public static bool HasPermissionSet(ClaimsPrincipal user) => user?.HasClaim(c => c.Type == PermissionSet) == true;

    /// <summary>A permission set's level in an area (null: none); for users with a built-in role, their role.</summary>
    public static UserRole? LevelIn(ClaimsPrincipal user, string area)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!HasPermissionSet(user))
            return Enum.TryParse<UserRole>(user.FindFirst(ClaimTypes.Role)?.Value, out var role) ? role : null;
        var prefix = area + ":";
        return user.FindAll(Area).Select(c => c.Value).FirstOrDefault(v => v.StartsWith(prefix, StringComparison.Ordinal)) is { } claim
            && Enum.TryParse<UserRole>(claim[prefix.Length..], out var level) ? level : null;
    }
}
