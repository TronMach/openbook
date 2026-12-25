using System.Reflection;
using System.Runtime.CompilerServices;

namespace OpenBook.Integration.Tests;

/// <summary>
/// One process opens the install's companies in turn (L19), so nothing one company set may stay behind in a static field for the
/// next. Each static field that can change is listed here with why it's safe; a new one needs a look and a line.
/// </summary>
public sealed class CompanyStateTests
{
    // Type.Field: why the next company may see it.
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.Ordinal)
    {
        ["OpenBook.Api.NullItems.Properties"] = "which properties each request type has, the same for every company",
        ["OpenBook.Application.Companies.AuthService.s_dummyHash"] = "a hash of nothing, to time a wrong user name like a wrong password",
        ["OpenBook.Application.CompanyTime._zone"] = "set again as each company opens (CompanyRun.ResetForNextCompany, then the company's settings)",
        ["OpenBook.Application.Ledger.ClosingPasswordGuesses.Tries"] = "wrong closing passwords by user for 15 minutes; carrying them over only slows guessing",
        ["OpenBook.Infrastructure.Forms.BundledFonts.Files"] = "the fonts that ship with OpenBook, read once",
        ["OpenBook.Infrastructure.Forms.FormFontRegistry.Fonts"] = "uploaded fonts by a name that includes a hash of the font, so one company's never stands in for another's",
        ["OpenBook.Web.Hosting.DesktopHost._instance"] = "the install's one-copy-at-a-time lock, held for the whole process",
    };

    // A read-only field still keeps what's added to a cache it holds (the plain collections in read-only fields are tables
    // filled once, where they're declared).
    private static bool Keeps(Type type) =>
        type.Namespace is "System.Collections.Concurrent"
        || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ConditionalWeakTable<,>));

    [Fact]
    public void Nothing_one_company_set_stays_in_a_static_field_for_the_next()
    {
        Assembly[] assemblies =
        [
            typeof(OpenBook.Domain.Common.Money).Assembly,
            typeof(OpenBook.Application.CompanyTime).Assembly,
            typeof(OpenBook.Infrastructure.Persistence.OpenBookDbContext).Assembly,
            typeof(OpenBook.Api.ApiVersions).Assembly,
            typeof(OpenBook.Web.Hosting.CompanySwitch).Assembly,
        ];
        const BindingFlags statics = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        var found = assemblies.SelectMany(a => a.GetTypes())
            .Where(t => !t.IsDefined(typeof(CompilerGeneratedAttribute), false))
            .SelectMany(t => t.GetFields(statics).Select(f => (Type: t, Field: f)))
            .Where(x => !x.Field.IsLiteral && !x.Field.IsDefined(typeof(CompilerGeneratedAttribute), false)
                && !x.Type.Namespace!.StartsWith("Microsoft.", StringComparison.Ordinal)
                && (!x.Field.IsInitOnly || Keeps(x.Field.FieldType)))
            .Select(x => $"{x.Type.FullName}.{x.Field.Name}")
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Empty(found.Except(Allowed.Keys));
        Assert.All(Allowed.Keys, a => Assert.Contains(a, found));
    }
}
