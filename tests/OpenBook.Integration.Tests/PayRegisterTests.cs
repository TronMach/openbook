using OpenBook.Application.Payroll;
using OpenBook.Domain.Common;
using OpenBook.Domain.Payroll;

namespace OpenBook.Integration.Tests;

/// <summary>Reading a pay register from another service, whichever way round it's laid out. No database: <see cref="PayRegisterImportTests"/> brings them in.</summary>
public sealed class PayRegisterTests
{
    private static IReadOnlyList<RegisterPaycheck> Checks(string text)
    {
        var table = PayRegister.Read(text);
        return PayRegister.Paychecks(table, table.Guesses, out _);
    }

    [Theory]
    [InlineData("Employee Social Security Tax", PayRegisterField.SocialSecurity)]
    [InlineData("Social Security (Company)", PayRegisterField.EmployerSocialSecurity)]
    [InlineData("SS EE", PayRegisterField.SocialSecurity)]
    [InlineData("SS ER", PayRegisterField.EmployerSocialSecurity)]
    [InlineData("Social Security Wages", PayRegisterField.Ignore)]
    [InlineData("Social Security Number", PayRegisterField.Ignore)]
    [InlineData("Medicare Employee Addl Tax", PayRegisterField.AdditionalMedicare)]
    [InlineData("Federal Withholding", PayRegisterField.FederalIncomeTax)]
    [InlineData("FIT", PayRegisterField.FederalIncomeTax)]
    [InlineData("GA Withholding", PayRegisterField.StateIncomeTax)]
    [InlineData("GA - Unemployment Company", PayRegisterField.StateUnemployment)]
    [InlineData("Federal Unemployment", PayRegisterField.Futa)]
    [InlineData("401(k) Employee", PayRegisterField.Retirement401k)]
    [InlineData("401(k) Company Match", PayRegisterField.EmployerRetirement)]
    [InlineData("Child Support", PayRegisterField.Garnishment)]
    [InlineData("Hourly Rate", PayRegisterField.Ignore)]
    [InlineData("Overtime Hours", PayRegisterField.OvertimeHours)]
    [InlineData("Overtime Pay", PayRegisterField.OvertimePay)]
    [InlineData("Vacation Pay", PayRegisterField.RegularPay)]
    [InlineData("YTD Gross", PayRegisterField.Ignore)]
    [InlineData("Gross Pay", PayRegisterField.Gross)]
    [InlineData("Net Pay", PayRegisterField.Net)]
    [InlineData("Check Date", PayRegisterField.PayDate)]
    [InlineData("Pay Period Start", PayRegisterField.PeriodStart)]
    [InlineData("Department", PayRegisterField.Ignore)]
    public void A_heading_says_what_its_column_holds(string heading, PayRegisterField expected) => Assert.Equal(expected, PayRegister.Guess(heading));

    [Fact]
    public void A_row_for_each_paycheck_is_read_with_its_totals_and_repeated_headings_passed_over()
    {
        var checks = Checks("""
            Payroll Register,,,,,,,,
            Last Name,First Name,SSN,Pay Period Start,Pay Period End,Check Date,Regular Hours,Regular Earnings,Federal Income Tax,Social Security,Medicare,GA Income Tax,Net Pay
            Reyes,Dana,123-45-6789,12/01/2026,12/07/2026,12/11/2026,40,"1,000.00",61.00,62.00,14.50,38.00,824.50
            Reyes,Dana,123-45-6789,12/08/2026,12/14/2026,12/18/2026,38.5,962.50,56.00,59.68,13.96,36.00,796.86
            Totals,,,,,,78.5,"1,962.50",117.00,121.68,28.46,74.00,"1,621.36"
            """);
        Assert.Equal(2, checks.Count);
        var first = checks[0];
        Assert.Equal(("Dana Reyes", new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 11)), (first.Name, first.PeriodStart, first.PeriodEnd, first.PayDate));
        Assert.Equal((40m, 1000m, 61m, 62m, 14.50m, 38m, 824.50m), (first[PayRegisterField.RegularHours], first[PayRegisterField.RegularPay], first[PayRegisterField.FederalIncomeTax],
            first[PayRegisterField.SocialSecurity], first[PayRegisterField.Medicare], first[PayRegisterField.StateIncomeTax], first[PayRegisterField.Net]));
        Assert.Equal(38.5m, checks[1][PayRegisterField.RegularHours]);
        // The Social Security number is never kept, whatever column it's in.
        Assert.DoesNotContain("6789", string.Join(' ', checks), StringComparison.Ordinal);
    }

    [Fact]
    public void The_pay_date_over_the_table_is_used_and_what_was_taken_out_may_be_negative()
    {
        var check = Assert.Single(Checks("""
            "Pay period: 12/01/2026 - 12/15/2026",,,,,
            Pay date: 12/18/2026,,,,,
            Employee,Gross pay,Federal Income Tax,Social Security,Medicare,Net pay
            "Reyes, Dana",2000.00,-150.00,-124.00,-29.00,1697.00
            """));
        Assert.Equal((new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 18)), (check.PeriodStart, check.PeriodEnd, check.PayDate));
        Assert.Equal((2000m, 150m, 124m, 29m), (check[PayRegisterField.Gross], check[PayRegisterField.FederalIncomeTax], check[PayRegisterField.SocialSecurity], check[PayRegisterField.Medicare]));
    }

    [Fact]
    public void A_row_for_each_line_of_a_paycheck_is_put_together()
    {
        var checks = Checks("""
            Employee,Pay Date,Description,Hours,Amount
            Dana Reyes,12/11/2026,Regular,40,1000.00
            ,,Overtime,2,75.00
            ,,Federal Income Tax,,70.00
            ,,Social Security Employee,,66.65
            ,,Social Security Employer,,66.65
            ,,Total,,1075.00
            Bo Hale,12/11/2026,Salary,,2000.00
            ,,Federal Income Tax,,180.00
            """);
        Assert.Equal(["Dana Reyes", "Bo Hale"], checks.Select(c => c.Name));
        var dana = checks[0];
        Assert.Equal((40m, 2m, 1000m, 75m, 70m, 66.65m, 66.65m), (dana[PayRegisterField.RegularHours], dana[PayRegisterField.OvertimeHours], dana[PayRegisterField.RegularPay], dana[PayRegisterField.OvertimePay],
            dana[PayRegisterField.FederalIncomeTax], dana[PayRegisterField.SocialSecurity], dana[PayRegisterField.EmployerSocialSecurity]));
        Assert.Equal((2000m, 180m), (checks[1][PayRegisterField.RegularPay], checks[1][PayRegisterField.FederalIncomeTax]));
    }

    [Fact]
    public void A_payroll_summary_with_the_employees_across_the_top_is_turned_round()
    {
        var checks = Checks("""
            Peachtree Bakery,,,,,,,,,
            Payroll Summary,,,,,,,,,
            ,Dana Reyes,,,Bo Hale,,,TOTAL,,
            ,Hours,Rate,Amount,Hours,Rate,Amount,Hours,Rate,Amount
            Employee Wages,,,,,,,,,
            Hourly Rate,40,25.00,1000.00,38,20.00,760.00,78,,1760.00
            Overtime Rate,2,37.50,75.00,,,,2,,75.00
            Total Gross Pay,42,,1075.00,38,,760.00,80,,1835.00
            Taxes Withheld,,,,,,,,,
            Federal Withholding,,,-70.00,,,-40.00,,,-110.00
            Medicare Employee,,,-15.59,,,-11.02,,,-26.61
            Social Security Employee,,,-66.65,,,-47.12,,,-113.77
            Net Pay,42,,922.76,38,,661.86,80,,1584.62
            Employer Taxes and Contributions,,,,,,,,,
            Federal Unemployment,,,6.45,,,4.56,,,11.01
            Medicare Company,,,15.59,,,11.02,,,26.61
            Social Security Company,,,66.65,,,47.12,,,113.77
            """);
        Assert.Equal(["Dana Reyes", "Bo Hale"], checks.Select(c => c.Name));
        var dana = checks[0];
        Assert.Equal((40m, 2m, 1000m, 75m, 70m, 66.65m, 66.65m, 6.45m, 922.76m), (dana[PayRegisterField.RegularHours], dana[PayRegisterField.OvertimeHours], dana[PayRegisterField.RegularPay],
            dana[PayRegisterField.OvertimePay], dana[PayRegisterField.FederalIncomeTax], dana[PayRegisterField.SocialSecurity], dana[PayRegisterField.EmployerSocialSecurity], dana[PayRegisterField.Futa], dana[PayRegisterField.Net]));
        Assert.Equal(1075m, dana[PayRegisterField.Gross]);
    }

    [Theory]
    [InlineData("", "payregister.empty")]
    [InlineData("a,b\n1,2", "payregister.not_recognised")]
    [InlineData("Date,Description,Amount\n1/1/2026,Deposit,5.00\n1/2/2026,Coffee,-3.00", "payregister.not_recognised")]
    public void A_file_that_isnt_a_pay_register_says_so(string text, string code) =>
        Assert.Equal(code, Assert.Throws<DomainException>(() => PayRegister.Read(text)).Code);

    [Fact]
    public void A_cell_that_cant_be_read_is_named()
    {
        var check = Assert.Single(Checks("Employee,Pay Date,Gross Pay,Federal Income Tax\nDana Reyes,12/11/2026,1000.00,n/a"));
        Assert.Contains("n/a", check.Problem, StringComparison.Ordinal);
        Assert.Contains("Federal Income Tax", check.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_field_that_is_money_goes_on_a_line_of_the_paycheck_or_is_a_check()
    {
        foreach (var field in Enum.GetValues<PayRegisterField>().Where(f => f >= PayRegisterField.FederalIncomeTax))
        {
            Assert.True(PayRegister.LineFor(field, "GA") is not null, field.ToString());
            Assert.True(PayRegister.LineFor(field, "NC") is not null, field.ToString());
        }

        Assert.Equal(PayLineKind.GeorgiaIncomeTax, PayRegister.LineFor(PayRegisterField.StateIncomeTax, "GA"));
        Assert.Equal(PayLineKind.StateIncomeTax, PayRegister.LineFor(PayRegisterField.StateIncomeTax, "NC"));
    }
}
