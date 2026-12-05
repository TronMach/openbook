using Microsoft.AspNetCore.Components.Authorization;
using OpenBook.Application.Companies;

namespace OpenBook.Web.Security;

/// <summary>For pages: whether the person's permission set hides what items cost (L22 S5, <see cref="AuthClaims.HideCost"/>).</summary>
public static class CostVisibility
{
    public static async Task<bool> HidesCostAsync(this Task<AuthenticationState>? state) =>
        state is not null && AuthClaims.HidesCost((await state).User);
}
