using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;

namespace OpenBook.Domain.Tests;

/// <summary>The IRS portal's 1099 file: what its formatting guidelines for 2025 allow, and filling a template with other columns.</summary>
public sealed class IrisFileTests
{
    private static readonly IrisParty Payer = Read("Studio & Co.", null, "98-7654321", "5 Elm Rd\nDover, DE 19901", "(302) 555-0100").Party;

    private static (IrisParty Party, List<string> Problems) Read(string name, string? company, string? tin, string? address, string? phone = null)
    {
        List<string> problems = [];
        return (IrisParty.Read(name, company, tin, address, phone, problems), problems);
    }

    private static IrisReturn Row(IrisParty to, Form1099Box box = Form1099Box.NecNonemployeeCompensation, decimal amount = 5_000m, decimal withheld = 0m, int year = 2025) =>
        new(year, Payer, to, box, amount, withheld);

    private static IrisParty Dana => Read("Dana Ruiz", null, "123-45-6789", "1 Main St.\nSuite #4\nSt. Louis, MO 63101-1234").Party;

    [Fact]
    public void The_file_has_the_guidelines_columns_and_only_what_the_portal_takes()
    {
        var lines = IrisFile.Write(IrisFile.Nec, [Row(Dana, withheld: 1_200m)]).Split("\r\n");
        var cells = lines[1].Split(',');

        // Columns A to BB, 54 of them; AL is box 1 and AO box 4 (guidelines for tax year 2025).
        Assert.Equal(54, cells.Length);
        Assert.StartsWith("Form Type,Tax Year,Payer TIN Type,Payer Taxpayer ID Number,Payer Name Type,", lines[0], StringComparison.Ordinal);
        Assert.Equal(["1099-NEC", "2025", "EIN", "98-7654321", "B", "Studio & Co", "", "", "", "", "", "US", "5 Elm Rd", "", "Dover", "DE", "19901", "D", "3025550100"], cells[..19]);
        Assert.Equal(["SSN", "123-45-6789", "I", "", "", "Dana", "", "Ruiz", "", "US", "1 Main St", "Suite 4", "St Louis", "MO", "631011234", "", ""], cells[19..36]);
        Assert.Equal(["N", "5000.00", "N", "", "1200.00", ""], cells[36..42]);
        Assert.All(cells[42..], c => Assert.Equal("", c));
    }

    [Theory]
    [InlineData(Form1099Box.MiscRents, 38)] // AM
    [InlineData(Form1099Box.MiscOtherIncome, 40)] // AO
    [InlineData(Form1099Box.MiscMedical, 43)] // AR
    [InlineData(Form1099Box.MiscAttorney, 47)] // AV
    public void Each_1099_MISC_amount_is_in_its_own_column(Form1099Box box, int column)
    {
        var cells = IrisFile.Write(IrisFile.Misc, [Row(Dana, box, 700.5m)]).Split("\r\n")[1].Split(',');
        Assert.Equal(64, cells.Length); // A to BL
        Assert.Equal("700.50", cells[column]);
        Assert.Equal("700.50", Assert.Single(cells, c => c.Contains('.', StringComparison.Ordinal)));
        Assert.Equal(("N", "N", "N"), (cells[36], cells[37], cells[44]));
    }

    [Theory]
    [InlineData("Ana M. Ruiz Jr.", "Ana", "M", "Ruiz", "Jr")]
    [InlineData("Ruiz, Ana Maria", "Ana", "Maria", "Ruiz", "")]
    [InlineData("Ana Ruiz, Jr.", "Ana", "", "Ruiz", "Jr")]
    [InlineData("José de la Cruz", "Jose", "", "de la Cruz", "")]
    [InlineData("Al Smith-Jones", "Al", "", "Smith-Jones", "")]
    [InlineData("Pat O’Neil", "Pat", "", "ONeil", "")]
    public void Someone_with_a_Social_Security_number_goes_in_by_first_and_last_name(string name, string first, string middle, string last, string suffix)
    {
        var (to, problems) = Read(name, null, "123-45-6789", "1 Main St\nDover, DE 19901");
        Assert.Empty(problems);
        Assert.Equal((true, first, middle, last, suffix, ""), (to.IsPerson, to.First, to.Middle, to.Last, to.Suffix, to.Name1));
    }

    [Theory]
    [InlineData("Ruiz", "123-45-6789", "Ruiz")]
    [InlineData("Ruiz & Sons", "123-45-6789", "Ruiz & Sons")]
    [InlineData("Dana Ruiz", "12-3456789", "Dana Ruiz")]
    [InlineData("Dana Ruiz", null, "Dana Ruiz")]
    public void Anyone_else_goes_in_as_a_business(string name, string? tin, string shown)
    {
        var (to, _) = Read(name, null, tin, "1 Main St\nDover, DE 19901");
        Assert.Equal((false, shown), (to.IsPerson, to.ShownName));
    }

    [Fact]
    public void Long_names_and_streets_go_on_two_lines_and_no_more()
    {
        var (to, problems) = Read("The Extraordinarily Long Named Landscaping Company of Northern Georgia", null, "12-3456789",
            "12345 Old Peachtree Industrial Boulevard Northeast, Building 7\nRoswell, GA 30075");
        Assert.Empty(problems);
        Assert.Equal(("The Extraordinarily Long Named", "Landscaping Company of Northern Georgia"), (to.Name1, to.Name2));
        Assert.Equal(("12345 Old Peachtree Industrial", "Boulevard Northeast Building 7"), (to.Address1, to.Address2));
        Assert.Contains(Read("X", null, null, $"{new string('a', 30)} {new string('b', 30)} {new string('c', 30)}\nRoswell, GA 30075").Problems, p => p.Contains("too long", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "no address")]
    [InlineData("1 Main St", "last line")]
    [InlineData("1 Rue de Paris\nParis, FR 75001", "last line")]
    [InlineData("Dover, DE 19901", "no street")]
    public void An_address_the_portal_would_refuse_is_named(string? address, string says) =>
        Assert.Contains(says, Assert.Single(Read("Dana Ruiz", null, null, address).Problems), StringComparison.Ordinal);

    /// <summary>What a later year's template may look like: other order, renamed box, new columns, an example row under a note.</summary>
    private const string Template = "Fill in below,,\r\nForm Type,Tax Year*,Recipient Taxpayer ID Number,Recipient TIN Type,Recipient Name Type*,Recipient First Name,Recipient Last Name (Surname),"
        + "Recipient Country*,Recipient Address Line 1*,Recipient Address Line 2,Recipient City/Town*,Recipient State/Province/Territory*,Recipient ZIP/Postal Code*,"
        + "Payer TIN Type*,Payer Taxpayer ID Number*,Payer Name Type*,Payer Business or Entity Name Line 1,Payer Country*,Payer Address Line 1*,Payer City/Town*,"
        + "Payer State/Province/Territory*,\"Payer ZIP/Postal\nCode*\",Payer Phone Type,Payer Phone,2nd TIN Notice,Box 1a - Nonemployee Compensation,Box 1b - Cash tips,Box 4 - Federal income tax withheld\r\n1099-NEC,2026,example\r\n";

    [Fact]
    public void A_later_years_template_is_filled_by_its_own_headings()
    {
        var file = IrisFile.Fill('\uFEFF' + Template, IrisFile.Nec, [Row(Dana, amount: 2_500m, withheld: 600m, year: 2026)]);
        Assert.StartsWith(Template[..Template.IndexOf("\r\n1099-NEC", StringComparison.Ordinal)] + "\r\n", file, StringComparison.Ordinal);
        Assert.DoesNotContain("example", file, StringComparison.Ordinal);
        var row = file.Split("\r\n")[^2].Split(',');
        Assert.Equal(["1099-NEC", "2026", "123-45-6789", "SSN", "I", "Dana", "Ruiz", "US", "1 Main St", "Suite 4", "St Louis", "MO", "631011234"], row[..13]);
        Assert.Equal(["N", "2500.00", "", "600.00"], row[^4..]);
    }

    [Fact]
    public void A_template_that_cant_be_filled_says_why()
    {
        string Refused(string template, string form = IrisFile.Nec, decimal withheld = 0m) =>
            Assert.Throws<DomainException>(() => IrisFile.Fill(template, form, [Row(Dana, form == IrisFile.Nec ? Form1099Box.NecNonemployeeCompensation : Form1099Box.MiscRents, withheld: withheld)])).Code;

        Assert.Equal("iris.template_invalid", Refused("name,amount\r\nDana,5"));
        Assert.Equal("iris.template_invalid", Refused(""));
        Assert.Equal("iris.template_form", Refused(Template, IrisFile.Misc));
        var noBox4 = Template.Replace(",Box 4 - Federal income tax withheld", "", StringComparison.Ordinal);
        Assert.Equal("iris.template_column", Refused(noBox4, withheld: 10m));
        // Nothing withheld from anyone: a missing box 4 doesn't matter.
        Assert.Contains("5000.00", IrisFile.Fill(noBox4, IrisFile.Nec, [Row(Dana)]), StringComparison.Ordinal);
        // Dana's street has a second line, so the column for it is needed.
        Assert.Equal("iris.template_column", Refused(Template.Replace("Recipient Address Line 2,", "", StringComparison.Ordinal)));
    }

    [Fact]
    public void One_file_holds_250_of_one_form()
    {
        Assert.Equal("iris.count", Assert.Throws<DomainException>(() => IrisFile.Write(IrisFile.Nec, [.. Enumerable.Repeat(Row(Dana), 251)])).Code);
        Assert.Equal("iris.form", Assert.Throws<DomainException>(() => IrisFile.Write(IrisFile.Nec, [Row(Dana, Form1099Box.MiscRents)])).Code);
        Assert.Equal(252, IrisFile.Write(IrisFile.Nec, [.. Enumerable.Repeat(Row(Dana), 250)]).Split("\r\n").Length);
    }
}
