using System.Collections;
using System.Reflection;

namespace OpenBook.Web.Components;

/// <summary>
/// The forms that keep saved drafts (L20 E6), by the key <see cref="FormDraft{T}"/> gives: what to call a draft of each
/// on lists, and whether it belongs on the Sales or Purchases "Unfinished" tab.
/// </summary>
public static class DraftForms
{
    public enum Area { Sales, Purchases, Other }

    // Each label is written out so the string catalog finds it.
    public static (string Label, Area Area) Of(string formKey) => formKey switch
    {
        "invoice-new" => ("Invoice", Area.Sales),
        "receipt-new" => ("Sales receipt", Area.Sales),
        "estimate-new" => ("Estimate", Area.Sales),
        "credit-memo-new" => ("Credit memo", Area.Sales),
        "sales-order-new" => ("Sales order", Area.Sales),
        "payment-new" => ("Customer payment", Area.Sales),
        "bill-new" => ("Bill", Area.Purchases),
        "vendor-credit-new" => ("Vendor credit", Area.Purchases),
        "purchase-order-new" => ("Purchase order", Area.Purchases),
        "deposit-new" => ("Deposit", Area.Other),
        "journal-new" => ("Journal entry", Area.Other),
        "load-new" => ("Load", Area.Other),
        "owner-run" => ("Owner-operator settlements", Area.Other),
        "gift-batch" => ("Batch of gifts", Area.Other),
        "settlement-new" => ("Settlement", Area.Other),
        _ when formKey.StartsWith("bank-spend-", StringComparison.Ordinal) => ("Expense", Area.Purchases),
        _ when formKey.StartsWith("bank-receive-", StringComparison.Ordinal) => ("Money received", Area.Other),
        _ when formKey.StartsWith("bank-", StringComparison.Ordinal) => ("Bank entry", Area.Other),
        _ => ("Draft", Area.Other),
    };

    private static readonly string[] PartyNames = ["CustomerId", "VendorId", "DonorId", "CarrierId", "PayeeId"];

    /// <summary>
    /// The customer or vendor a form's draft names, how many lines it has (blank ones not counted), and its amount before
    /// tax: the lines' amounts (or quantity times rate), else the form's own amount.
    /// </summary>
    public static (Guid? PartyId, int Lines, decimal? Amount) Summary(object draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var type = draft.GetType();
        Guid? party = null;
        foreach (var name in PartyNames)
        {
            if (Read(draft, name) is Guid id && id != Guid.Empty)
            {
                party = id;
                break;
            }
        }

        var lines = 0;
        decimal? amount = null;
        if (Read(draft, "Lines") is IEnumerable list)
        {
            foreach (var line in list)
            {
                if (line is null || Read(line, "IsBlank") is true)
                    continue;
                lines++;
                var lineAmount = Read(line, "Amount") as decimal?
                    ?? (Read(line, "Quantity") is decimal quantity && Read(line, "Rate") is decimal rate ? quantity * rate : null);
                if (lineAmount is { } value)
                    amount = (amount ?? 0m) + value;
            }
        }

        amount ??= Read(draft, "Amount") as decimal?;
        if (amount is { } total && Math.Abs(total) > OpenBook.Domain.Common.Money.MaxAmount)
            amount = null;
        return (party, lines, amount);
    }

    private static object? Read(object target, string name)
    {
        try
        {
            return target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is { CanRead: true } property
                && property.GetIndexParameters().Length == 0 ? property.GetValue(target) : null;
        }
        catch (Exception ex) when (ex is TargetInvocationException or OverflowException)
        {
            return null;
        }
    }
}
