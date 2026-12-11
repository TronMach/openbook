using Microsoft.AspNetCore.Components.Authorization;
using OpenBook.Application.Companies;

namespace OpenBook.Web.Security;

/// <summary>For pages: whether the person's permission set hides what items cost (L22 S5, <see cref="AuthClaims.HideCost"/>).</summary>
public static class CostVisibility
{
    public static async Task<bool> HidesCostAsync(this Task<AuthenticationState>? state) =>
        state is not null && AuthClaims.HidesCost((await state).User);

    /// <summary>Whether the person's permission set hides items' own (list) prices (L22 S4, <see cref="AuthClaims.HideListPrice"/>).</summary>
    public static async Task<bool> HidesListPriceAsync(this Task<AuthenticationState>? state) =>
        state is not null && AuthClaims.HidesListPrice((await state).User);
}
