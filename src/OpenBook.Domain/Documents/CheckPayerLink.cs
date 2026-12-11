namespace OpenBook.Domain.Documents;

/// <summary>
/// A payer's bank account known to belong to a customer (L21 K2): saved when a person confirms who sent a check that
/// carries the account's keyed hash (<see cref="PayerAccounts.Hash"/>), so the next check from that account suggests the
/// customer first. One account may pay for several customers (a parent paying for two children's accounts), so it's
/// one row per account and customer. The full account number is never kept here either; the hash is left out of the
/// audit log, the API and the data export.
/// </summary>
public sealed class CheckPayerLink
{
    private CheckPayerLink()
    {
        AccountHash = string.Empty;
    }

    public Guid Id { get; private set; }

    /// <summary>HMAC-SHA256 of the routing and account numbers, lower-case hex, as on <see cref="CapturedDocument.PayerAccountHash"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string AccountHash { get; private set; }

    /// <summary>The account's last four digits, to show which account it is.</summary>
    public string? AccountLast4 { get; private set; }

    public Guid CustomerId { get; private set; }

    /// <summary>The check whose confirmation made the link.</summary>
    public Guid? DocumentId { get; private set; }

    public DateTimeOffset ConfirmedAt { get; private set; }

    public string? ConfirmedBy { get; private set; }

    public static CheckPayerLink Create(string accountHash, string? accountLast4, Guid customerId, Guid? documentId, DateTimeOffset now, string? confirmedBy)
    {
        if (!PayerAccounts.IsHash(accountHash))
            throw new ArgumentException("Not an account hash.", nameof(accountHash));
        if (customerId == Guid.Empty)
            throw new ArgumentException("A customer is needed.", nameof(customerId));
        return new CheckPayerLink
        {
            Id = Guid.CreateVersion7(),
            AccountHash = accountHash,
            AccountLast4 = accountLast4 is { Length: 4 } last4 && last4.All(char.IsAsciiDigit) ? last4 : null,
            CustomerId = customerId,
            DocumentId = documentId,
            ConfirmedAt = now.ToUniversalTime(),
            ConfirmedBy = confirmedBy is { Length: > 200 } ? confirmedBy[..200] : confirmedBy,
        };
    }
}
