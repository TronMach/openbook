using System.Globalization;
using System.Text.Json;
using OpenBook.Application.Accounts;
using OpenBook.Application.Import;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Banking;
using OpenBook.Domain.Common;

namespace OpenBook.Application.Banking;

public enum AmountSign
{
    PositiveIsMoneyIn,
    PositiveIsMoneyOut,
}

/// <summary>Overrides for what <see cref="BankImportService"/> detects. Null means what was chosen for the account's last file of this shape, else auto.</summary>
/// <param name="Remembered">False reads the file as if nothing had been chosen before.</param>
public sealed record BankImportOptions(DateOrder? DateOrder = null, AmountSign? AmountSign = null, BankCsvColumns? Columns = null, bool Remembered = true);

/// <param name="Amount">Positive is money in (deposit, card credit); negative is money out.</param>
/// <param name="PossibleDuplicate">A transaction with the same date, amount and payee is already on the account, or a feed line with the same date and amount.</param>
/// <param name="FitId">The bank's transaction id, from OFX files.</param>
/// <param name="AlreadyImported">The same line is already in the bank feed: importing again skips it.</param>
public sealed record BankImportRow(
    int Line,
    DateOnly? Date,
    decimal? Amount,
    string? Payee,
    string? Reference,
    string? Memo,
    bool PossibleDuplicate,
    string? Error,
    string? FitId = null,
    bool AlreadyImported = false,
    int? Occurrence = null)
{
    public bool IsValid => Error is null;
}

/// <param name="Columns">Which column was read as what; null for a file that isn't a CSV.</param>
/// <param name="ColumnNames">What the file's columns are called, in order.</param>
/// <param name="Guessed">The file has no headings: the columns are what their contents look like.</param>
/// <param name="FromLastTime">Read as chosen for the account's last file of this shape.</param>
/// <param name="Notice">Something about the file as a whole worth a look before going on.</param>
public sealed record BankImportPreview(
    IReadOnlyList<BankImportRow> Rows,
    DateOrder DateOrder,
    bool DateOrderAmbiguous,
    bool HasDebitCreditColumns,
    IReadOnlyList<string> ColumnsUsed,
    BankCsvColumns? Columns = null,
    IReadOnlyList<string>? ColumnNames = null,
    AmountSign AmountSign = AmountSign.PositiveIsMoneyIn,
    bool Guessed = false,
    bool FromLastTime = false,
    string? Notice = null);

/// <summary>A CSV nobody could work out the columns of, for choosing them: what they're called and the first lines.</summary>
public sealed record BankCsvLook(IReadOnlyList<string> ColumnNames, bool HasHeader, IReadOnlyList<IReadOnlyList<string>> Sample);

/// <param name="Amount">Positive is money in, negative money out.</param>
public sealed record ImportBankRowCommand(DateOnly Date, decimal Amount, Guid CategoryAccountId, string? Payee, string? Reference, string? Memo);

/// <summary>
/// Imports a bank or card statement CSV. Each chosen row becomes a categorized spend or receive in one save.
/// Columns are found by <see cref="BankCsv"/>: a date, then either one amount or separate money-out/money-in
/// columns, plus optional payee/description, reference and memo; or as someone chose them for the account.
/// </summary>
public sealed class BankImportService(IBankingStore bank, AccountService accounts, BankingService banking, IClock clock, ICurrentUser user)
{
    public const int MaxRows = 5000;
    internal const string LayoutEntityType = "bank_csv_layout";

    /// <summary>From how many lines a file with nothing but money in is worth a word.</summary>
    private const int ManyRows = 3;

    public async Task<BankImportPreview> PreviewAsync(Guid accountId, string csv, BankImportOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        BankingRules.EnsureBankingAccount((await accounts.GetChartAsync(ct)).Get(accountId));

        var records = Csv.Parse(csv);
        var layout = options is { Columns: null, Remembered: true } ? await LayoutForAsync(accountId, records, ct) : null;
        var file = BankCsv.Read(records, options.Columns ?? layout?.Columns);
        var (body, columns) = (file.Body, file.Columns);
        if (body.Count == 0)
            throw new DomainException("import.empty", "The file needs a header row and at least one transaction.");
        if (body.Count > MaxRows)
            throw new DomainException("import.too_many_rows", $"Import at most {MaxRows} transactions at a time.");
        var useSplitColumns = columns.Amount is null;
        var sign = options.AmountSign ?? (layout?.PositiveIsMoneyOut == true ? AmountSign.PositiveIsMoneyOut : AmountSign.PositiveIsMoneyIn);

        var rawDates = body.Select(r => BankCsv.Field(r, columns.Date)).OfType<string>().ToList();
        var ambiguous = false;
        DateOrder? chosenOrder = options.DateOrder ?? (Enum.TryParse<DateOrder>(layout?.DateOrder, out var kept) ? kept : null);
        var order = chosenOrder ?? StatementValues.DetectDateOrder(rawDates, CultureInfo.CurrentCulture, out ambiguous);

        var rows = new List<BankImportRow>(body.Count);
        foreach (var record in body)
        {
            var payee = BankCsv.Field(record, columns.Payee);
            var reference = BankCsv.Field(record, columns.Reference);
            var memo = BankCsv.Field(record, columns.Memo);
            var dateText = BankCsv.Field(record, columns.Date);
            DateOnly? date = StatementValues.TryParseDate(dateText, order, out var d) ? d : null;

            decimal? amount = null;
            string? amountError = null;
            if (useSplitColumns)
            {
                var outText = BankCsv.Field(record, columns.MoneyOut);
                var inText = BankCsv.Field(record, columns.MoneyIn);
                var outOk = StatementValues.TryParseAmount(outText, out var outAmount) || outText is null;
                var inOk = StatementValues.TryParseAmount(inText, out var inAmount) || inText is null;
                if (!outOk || !inOk)
                    amountError = $"Couldn't read the amount '{(outOk ? inText : outText)}'.";
                else
                    amount = Math.Abs(inAmount) - Math.Abs(outAmount);
            }
            else
            {
                var text = BankCsv.Field(record, columns.Amount);
                if (BankCsv.TryReadAmount(text, out var value, out var marked))
                {
                    // "DR" after the amount, or a column saying debit or credit, settles it whatever the sign is taken for.
                    amount = marked ? value
                        : columns.Direction is { } says && BankCsv.IsOut(BankCsv.Field(record, says)) is { } isOut ? (isOut ? -Math.Abs(value) : Math.Abs(value))
                        : sign == AmountSign.PositiveIsMoneyIn ? value : -value;
                }
                else
                    amountError = text is null ? "The amount is missing." : $"Couldn't read the amount '{text}'.";
            }

            var error = date is null ? (dateText is null ? "The date is missing." : $"Couldn't read the date '{dateText}'.")
                : amountError
                ?? (amount == 0m ? "The amount is zero." : null);
            rows.Add(new BankImportRow(record.Line, date, amount, payee, reference, memo, PossibleDuplicate: false, error));
        }

        rows = await FlagDuplicatesAsync(accountId, rows, ct);

        string Name(int column) => column < file.Names.Count ? file.Names[column] : string.Create(CultureInfo.InvariantCulture, $"Column {column + 1}");
        var used = new List<string> { $"Date: {Name(columns.Date)}" };
        if (useSplitColumns)
            used.Add($"Money out: {Name(columns.MoneyOut!.Value)}, money in: {Name(columns.MoneyIn!.Value)}");
        else
            used.Add($"Amount: {Name(columns.Amount!.Value)}");
        if (columns.Direction is { } d2)
            used.Add($"Debit or credit: {Name(d2)}");
        if (columns.Payee is { } p)
            used.Add($"Payee: {Name(p)}");
        if (columns.Reference is { } rc)
            used.Add($"Reference: {Name(rc)}");
        if (columns.Memo is { } m)
            used.Add($"Memo: {Name(m)}");

        var notice = columns.Payee is null && columns.Memo is null
            ? "No column says what each line was for, so they come in without a description. If the file has one, choose it below."
            : !useSplitColumns && columns.Direction is null && options.AmountSign is null && layout is null
                && rows.Count(r => r.Amount > 0m) >= ManyRows && rows.All(r => r.Amount is null or > 0m)
                ? "Every amount in this file reads as money in. If some of it went out, choose the column that says debit or credit, or change what a positive amount means."
                : null;
        return new BankImportPreview(rows, order, ambiguous && chosenOrder is null, useSplitColumns, used, columns, file.Names, sign, file.Guessed, layout is not null, notice);
    }

    /// <summary>The columns of a CSV that couldn't be read, to choose from.</summary>
    public static BankCsvLook Look(string csv)
    {
        var (names, header, sample) = BankCsv.Look(Csv.Parse(csv));
        return new BankCsvLook(names, header, sample);
    }

    /// <summary>
    /// Keeps how a file was read for the account's next one of the same shape, or forgets it when nothing about it was chosen
    /// by hand.
    /// </summary>
    public async Task RememberAsync(Guid accountId, string csv, BankImportOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        BankingRules.EnsureBankingAccount((await accounts.GetChartAsync(ct)).Get(accountId));
        var records = Csv.Parse(csv);
        var before = await bank.GetCsvLayoutAsync(accountId, ct);
        var chosen = options.Columns is not null || options.AmountSign is not null || options.DateOrder is not null;
        if (!chosen)
        {
            // Read afresh, and that was right: what was chosen before for such a file goes.
            if (options.Remembered || before is null || before.Shape != BankCsv.Shape(records, before.HasHeader))
                return;
            bank.Remove(before);
            bank.Add(LayoutAudit(accountId, before, null));
            await bank.SaveChangesAsync(ct);
            return;
        }

        var last = options.Remembered ? await LayoutForAsync(accountId, records, ct) : null;
        var columns = options.Columns ?? last?.Columns ?? BankCsv.Read(records).Columns;
        var was = Snapshot(before);
        if (before is null)
            bank.Add(before = BankCsvLayout.For(accountId));
        before.Update(BankCsv.Shape(records, columns.HasHeader), columns,
            (options.AmountSign ?? (last?.PositiveIsMoneyOut == true ? AmountSign.PositiveIsMoneyOut : AmountSign.PositiveIsMoneyIn)) == AmountSign.PositiveIsMoneyOut,
            options.DateOrder?.ToString() ?? last?.DateOrder);
        if (Snapshot(before) == was)
            return;
        bank.Add(AuditRecord.Create(clock.UtcNow, user.Actor, was is null ? AuditAction.Created : AuditAction.Updated, LayoutEntityType, accountId, was, Snapshot(before)));
        await bank.SaveChangesAsync(ct);
    }

    private async Task<BankCsvLayout?> LayoutForAsync(Guid accountId, IReadOnlyList<CsvRecord> records, CancellationToken ct) =>
        records.Count > 0 && await bank.GetCsvLayoutAsync(accountId, ct) is { } layout && layout.Shape == BankCsv.Shape(records, layout.HasHeader) ? layout : null;

    private AuditRecord LayoutAudit(Guid accountId, BankCsvLayout? before, BankCsvLayout? after) =>
        AuditRecord.Create(clock.UtcNow, user.Actor, before is null ? AuditAction.Created : AuditAction.Updated, LayoutEntityType, accountId, Snapshot(before), Snapshot(after));

    private static string? Snapshot(BankCsvLayout? layout) => layout is null ? null
        : JsonSerializer.Serialize(new { layout.AccountId, layout.Shape, layout.Columns, layout.PositiveIsMoneyOut, layout.DateOrder });

    /// <summary>Records every row as a spend or receive, all in one save, or none if any row is invalid.</summary>
    /// <returns>How many transactions were created.</returns>
    public async Task<int> ImportAsync(Guid accountId, IReadOnlyCollection<ImportBankRowCommand> rows, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count == 0)
            throw new DomainException("import.nothing_selected", "Choose at least one transaction to import.");
        if (rows.Count > MaxRows)
            throw new DomainException("import.too_many_rows", $"Import at most {MaxRows} transactions at a time.");

        var batchId = Guid.CreateVersion7();
        foreach (var row in rows)
        {
            if (row.Amount == 0m)
                throw new DomainException("bank.split_zero", "Amounts can't be zero.");
            var kind = row.Amount > 0m ? BankTransactionKind.Receive : BankTransactionKind.Spend;
            await banking.StageAsync(
                new RecordBankTransactionCommand(kind, accountId, row.Date, [new BankSplit(row.CategoryAccountId, Math.Abs(row.Amount))], row.Payee, row.Reference, row.Memo),
                batchId,
                ct);
        }

        await bank.SaveChangesAsync(ct);
        return rows.Count;
    }

    internal async Task<List<BankImportRow>> FlagDuplicatesAsync(Guid accountId, List<BankImportRow> rows, CancellationToken ct)
    {
        var dated = rows.Where(r => r.Date is not null).ToList();
        if (dated.Count == 0)
            return rows;

        var existing = (await bank.ListTransactionsAsync(accountId, dated.Min(r => r.Date!.Value), dated.Max(r => r.Date!.Value), ct))
            .Where(t => t.Status == BankTransactionStatus.Posted)
            .Select(t => (t.Date, t.SignedAmount, Payee: Key(t.Payee)))
            .ToHashSet();

        return rows
            .Select(r => r.Date is { } date && r.Amount is { } amount && existing.Contains((date, amount, Key(r.Payee)))
                ? r with { PossibleDuplicate = true }
                : r)
            .ToList();
    }

    private static string Key(string? payee) => payee?.Trim().ToUpperInvariant() ?? string.Empty;
}
