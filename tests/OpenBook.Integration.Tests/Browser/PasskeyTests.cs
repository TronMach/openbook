using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using OpenBook.Application.Companies;
using OpenBook.Domain.Common;
using OpenBook.Infrastructure.Persistence;

namespace OpenBook.Integration.Tests.Browser;

/// <summary>Passkeys through a real browser with a pretend security key: added, signed in with, and refused once removed.</summary>
[Collection(BrowserGroup.Name)]
public sealed class PasskeyTests(BrowserApp app)
{
    private static readonly float Slow = 20_000;

    // Passkeys need a named site: "localhost", not an address.
    private string Address => app.Address.Replace("127.0.0.1", "localhost", StringComparison.Ordinal);

    [BrowserFact]
    public async Task A_passkey_is_added_signs_in_and_stops_once_removed()
    {
        await using var page = await app.OpenAsync();
        var p = page.Page;
        var devTools = await page.Context.NewCDPSessionAsync(p);
        await devTools.SendAsync("WebAuthn.enable");
        await devTools.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
        {
            ["options"] = new Dictionary<string, object>
            {
                ["protocol"] = "ctap2", ["transport"] = "internal", ["hasResidentKey"] = true, ["hasUserVerification"] = true, ["isUserVerified"] = true, ["automaticPresenceSimulation"] = true,
            },
        });

        await SignInAsync(p);
        await p.GotoAsync($"{Address}/account/passkeys");
        var add = p.GetByRole(AriaRole.Button, new() { Name = "Add a passkey" });
        await p.GetByLabel("What is it on?").FillAsync("Test key");
        await p.GetByLabel("Your password").FillAsync("not the password");
        await add.ClickAsync();
        await Assertions.Expect(p.Locator(".alert.error").First).ToContainTextAsync("isn't your password", new() { Timeout = Slow });

        await p.GetByLabel("What is it on?").FillAsync("Test key");
        await p.GetByLabel("Your password").FillAsync(BrowserApp.Password);
        await add.ClickAsync();
        await Assertions.Expect(p.Locator(".alert.notice")).ToContainTextAsync("Passkey added", new() { Timeout = Slow });
        var stored = await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.AsNoTracking().SingleAsync());
        Assert.Equal(("Test key", "localhost"), (stored.Name, stored.Site));

        // Signed out, the passkey alone signs in, and its use is noted.
        await SignOutAsync(page);
        await p.GotoAsync($"{Address}/login?returnUrl=%2Faccount%2Fpasskeys");
        await p.GetByRole(AriaRole.Button, new() { Name = "Sign in with a passkey" }).ClickAsync();
        await p.WaitForURLAsync(new Regex("/account/passkeys$"), new() { Timeout = Slow });
        await Assertions.Expect(p.Locator("table.data tbody tr")).ToContainTextAsync("Test key");
        Assert.NotNull((await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.AsNoTracking().SingleAsync())).LastUsedAt);

        // Removed here, the key the device still holds is refused.
        p.Dialog += (_, dialog) => dialog.AcceptAsync();
        await p.GetByRole(AriaRole.Button, new() { Name = "Remove Test key" }).ClickAsync();
        await Assertions.Expect(p.Locator(".alert.notice")).ToContainTextAsync("Passkey removed", new() { Timeout = Slow });
        await SignOutAsync(page);
        await p.GotoAsync($"{Address}/login");
        await p.GetByRole(AriaRole.Button, new() { Name = "Sign in with a passkey" }).ClickAsync();
        await Assertions.Expect(p.Locator(".alert.error").First).ToContainTextAsync("can't sign in here", new() { Timeout = Slow });
        await page.AssertCleanAsync();
    }

    /// <summary>
    /// Trusted devices (2026-11-29): with approved devices needed everywhere, a password sign-in lands on the passkeys page,
    /// the passkey added there waits for an admin, and once approved the same browser goes on.
    /// </summary>
    [BrowserFact]
    public async Task Where_approved_devices_are_needed_a_new_passkey_waits_for_an_admin()
    {
        await SetRuleAsync(Domain.Companies.DeviceRule.Everywhere);
        try
        {
            await using var page = await app.OpenAsync();
            var p = page.Page;
            var devTools = await page.Context.NewCDPSessionAsync(p);
            await devTools.SendAsync("WebAuthn.enable");
            await devTools.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
            {
                ["options"] = new Dictionary<string, object>
                {
                    ["protocol"] = "ctap2", ["transport"] = "internal", ["hasResidentKey"] = true, ["hasUserVerification"] = true, ["isUserVerified"] = true, ["automaticPresenceSimulation"] = true,
                },
            });

            await SignInAsync(p);
            await p.GotoAsync($"{Address}/");
            await p.WaitForURLAsync(new Regex("/account/passkeys\\?device=required$"), new() { Timeout = Slow });
            await Assertions.Expect(p.Locator(".alert.error").First).ToContainTextAsync("only lets in devices an admin has approved");

            await p.GetByLabel("What is it on?").FillAsync("Laptop");
            await p.GetByLabel("Your password").FillAsync(BrowserApp.Password);
            await p.GetByRole(AriaRole.Button, new() { Name = "Add a passkey" }).ClickAsync();
            await Assertions.Expect(p.Locator(".alert.notice")).ToContainTextAsync("waits for an admin", new() { Timeout = Slow });
            await Assertions.Expect(p.Locator("table.data tbody tr")).ToContainTextAsync("Waiting for an admin");
            await Assertions.Expect(p.GetByRole(AriaRole.Button, new() { Name = "Remove Laptop" })).ToBeDisabledAsync();
            var waiting = await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.AsNoTracking().SingleAsync());
            Assert.False(waiting.IsApproved);
            // The session that made it goes on as on that device.
            Assert.Contains(waiting.Id, await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserSessions.AsNoTracking()
                .Where(s => s.EndedAt == null && s.PasskeyId != null).Select(s => s.PasskeyId!.Value).ToListAsync()));

            await p.GotoAsync($"{Address}/settings");
            await p.WaitForURLAsync(new Regex("/account/passkeys\\?device=required$"), new() { Timeout = Slow });

            await app.InScope(async sp => await sp.GetRequiredService<TrustedDeviceService>().ApproveAsync(waiting.UserId, waiting.Id));
            await p.GotoAsync($"{Address}/settings");
            await p.WaitForURLAsync(new Regex("/settings$"), new() { Timeout = Slow });

            // Signed in again with the password, it's held back; signing in with the approved passkey from there lets it in.
            await SignOutAsync(page);
            await SignInAsync(p);
            await p.GotoAsync($"{Address}/settings");
            await p.WaitForURLAsync(new Regex("/account/passkeys\\?device=required$"), new() { Timeout = Slow });
            await p.GotoAsync($"{Address}/login?returnUrl=%2Fsettings");
            await p.GetByRole(AriaRole.Button, new() { Name = "Sign in with a passkey" }).ClickAsync();
            await p.WaitForURLAsync(new Regex("/settings$"), new() { Timeout = Slow });
            await page.AssertCleanAsync();
        }
        finally
        {
            // The browser tests share one company: leave it as it was.
            await SetRuleAsync(Domain.Companies.DeviceRule.AnyDevice);
            await app.InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.ExecuteDeleteAsync());
        }
    }

    private Task<int> SetRuleAsync(Domain.Companies.DeviceRule rule) => app.InScope(async sp =>
    {
        var db = sp.GetRequiredService<OpenBookDbContext>();
        var settings = await db.SignInSettings.FirstOrDefaultAsync();
        if (settings is null)
            db.SignInSettings.Add(settings = Domain.Companies.SignInSettings.Create());
        settings.RequireDevices(rule, null);
        return await db.SaveChangesAsync();
    });

    [Fact]
    public void An_answer_for_another_site_challenge_or_key_is_refused()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var other = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var challenge = WebAuthn.Challenge();

        PasskeyAnswer Answer(string type = "webauthn.get", string? asked = null, string origin = "https://books.test", string site = "books.test", byte flags = 0x05,
            System.Security.Cryptography.ECDsa? signer = null)
        {
            var client = System.Text.Encoding.UTF8.GetBytes($$"""{"type":"{{type}}","challenge":"{{asked ?? challenge}}","origin":"{{origin}}"}""");
            byte[] data = [.. System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(site)), flags, 0, 0, 0, 7];
            var signature = (signer ?? key).SignData([.. data, .. System.Security.Cryptography.SHA256.HashData(client)], System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence);
            return new PasskeyAnswer("id", Convert.ToBase64String(client), Convert.ToBase64String(data), Convert.ToBase64String(signature));
        }

        long Check(PasskeyAnswer answer) => WebAuthn.Verify(answer, key.ExportSubjectPublicKeyInfo(), WebAuthn.Es256, challenge, "https://books.test", "books.test");
        Assert.Equal(7, Check(Answer()));
        foreach (var bad in new[]
                 {
                     Answer(type: "webauthn.create"), Answer(asked: WebAuthn.Challenge()), Answer(origin: "https://books.test.evil.example"), Answer(site: "evil.example"),
                     Answer(flags: 0x01), Answer(signer: other), new PasskeyAnswer("id", "!", "!", "!"), new PasskeyAnswer(null, null, null, null),
                 })
            Assert.Equal("passkey.refused", Assert.Throws<PasskeyRefusedException>(() => Check(bad)).Code);
        Assert.Throws<PasskeyRefusedException>(() => WebAuthn.Verify(Answer(), key.ExportSubjectPublicKeyInfo(), WebAuthn.Rs256, challenge, "https://books.test", "books.test"));
    }

    private async Task SignInAsync(IPage p)
    {
        await p.GotoAsync($"{Address}/login", new() { Timeout = 120_000 });
        await p.Locator("#username").FillAsync(BrowserApp.Username);
        await p.Locator("#password").FillAsync(BrowserApp.Password);
        await p.GetByRole(AriaRole.Button, new() { Name = "Sign in", Exact = true }).ClickAsync();
        await p.WaitForURLAsync(url => !url.Contains("/login", StringComparison.Ordinal), new() { Timeout = 120_000 });
    }

    private static Task SignOutAsync(BrowserPage page) => page.Context.ClearCookiesAsync();
}
