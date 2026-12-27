namespace OpenBook.Application.Companies;

/// <summary>
/// The access area of a kind of record, by the entity type the audit log names it with: what's kept with a record
/// (its files) and lists of records from several areas follow this, as search results do.
/// </summary>
public static class RecordAreas
{
    /// <summary>Payroll's records: what each person is paid, so whoever lists records of several kinds leaves these out for people without payroll access (<see cref="AuthClaims.SeesPayroll"/>).</summary>
    public static readonly IReadOnlyCollection<string> PayrollTypes =
        ["employee", "employee_benefit", "paycheck", "payroll_settings", "pay_run", "payroll_payment", "payroll_filing", "payroll_deposit_file", "pay_register_import", "time_off_policy"];

    public static string Of(string entityType) => entityType switch
    {
        "invoice" or "payment" or "sales_receipt" or "estimate" or "credit_memo" or "refund" or "write_off" or "sales_order" or "retainer"
            or "sales_tax_payment" or "customer" or "item" => "sales",
        "bill" or "bill_payment" or "vendor_credit" or "vendor_refund" or "purchase_order" or "receipt" or "vendor" => "purchases",
        "captured_document" => "documents",
        "bank_transaction" or "deposit" or "reconciliation" => "banking",
        "journal_entry" or "account" => "ledger",
        "inventory_adjustment" or "assembly_build" or "landed_cost" or "stock_transfer" => "inventory",
        "fixed_asset" or "loan" => "assets",
        "grant" or "donation" or "pledge" or "household" => "nonprofit",
        "project" or "expense_claim" => "projects",
        _ when PayrollTypes.Contains(entityType) => "payroll",
        "settlement" or "truck_receipt" or "owner_operator" or "truck" or "owner_charge" or "owner_settlement" or "load" => "settlements",
        "report_subscription" => "reports",
        _ => "data",
    };
}
