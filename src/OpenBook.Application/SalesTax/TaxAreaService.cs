using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenBook.Application.Companies;
using OpenBook.Application.Sales;
using OpenBook.Domain.Auditing;
using OpenBook.Domain.Common;
using OpenBook.Domain.Purchases;
using OpenBook.Domain.Sales;
using OpenBook.Domain.SalesTax;

namespace OpenBook.Application.SalesTax;

/// <summary>A state's files as brought in, without the rates themselves.</summary>
public sealed record TaxAreaFileInfo(Guid Id, string State, string RateFileName, string BoundaryFileName, DateOnly QuarterFrom, DateTimeOffset ImportedAt, string ImportedBy);

/// <summary>What bringing a state's files in found and changed.</summary>
/// <param name="ByAddress">Rows by street address, which weren't used.</param>
/// <param name="Changed">Your tax rates that got a dated change, each as "name: 3% from January 1, 2027".</param>
/// <param name="Gone">Your tax rates for a jurisdiction the files no longer have.</param>
public sealed record TaxAreaImport(string State, int Rates, int Zips, int Plus4Ranges, int ByAddress, IReadOnlyList<string> Changed, IReadOnlyList<string> Gone);

/// <summary>A customer in a state whose files are here, with the rate their address has and the one they're charged.</summary>
public sealed record TaxAreaCustomer(Guid Id, string Name, string Zip, string State, TaxAreaMatch? Match, TaxCode? Code, decimal? Charged, bool Exempt)
{
    /// <summary>Their tax code charges what their address has, to the same jurisdictions or by hand.</summary>
    public bool Agrees => Match is { } m && Charged == m.Total;

    /// <summary>Worth ticking to begin with: the address settles the rate, it isn't what they're charged, and they aren't exempt.</summary>
    public bool Suggested => Match is { NeedsPlus4: false, Areas.Count: > 0 } && !Agrees && !Exempt;
}

/// <summary>The last states' files looked at, unpacked: a lookup reads a big state in a second or two, and people look up several in a row.</summary>
public sealed class TaxAreaCache
{
    private const int Most = 2;
    private readonly Lock _lock = new();
    private readonly List<(Guid Id, DateTimeOffset At, TaxAreas Areas)> _recent = [];

    public TaxAreas? Get(Guid id, DateTimeOffset importedAt)
    {
        lock (_lock)
            return _recent.FirstOrDefault(r => r.Id == id && r.At == importedAt).Areas;
    }

    public void Keep(Guid id, DateTimeOffset importedAt, TaxAreas areas)
    {
        lock (_lock)
        {
            _recent.RemoveAll(r => r.Id == id);
            _recent.Insert(0, (id, importedAt, areas));
            if (_recent.Count > Most)
                _recent.RemoveRange(Most, _recent.Count - Most);
        }
    }
}

/// <summary>
/// Sales tax by address (2026-12-26): the user brings in a state's own rate and boundary files, and OpenBook finds what
/// applies at a customer's ZIP code, makes the tax rates and the code for it, and gives customers that code. The rates
/// made here remember their jurisdiction (<see cref="TaxRate.AreaKey"/>), so next quarter's files put dated changes on
/// them. It only charges tax in a state that has a tax agency here.
/// </summary>
public sealed class TaxAreaService(ISalesTaxStore store, ISalesStore sales, ICompanyStore companies, TaxAreaCache cache, IClock clock, ICurrentUser user)
{
    public const string FileEntity = "tax_area_file";

    /// <summary>The largest file taken, zipped or not, and the most a zip may hold.</summary>
    public const long MaxFileBytes = 200L * 1024 * 1024;
    public const long MaxUnzippedBytes = 4L * 1024 * 1024 * 1024;

    private DateOnly Today => CompanyTime.TodayAt(clock.UtcNow, CompanyTime.Zone);

    public Task<IReadOnlyList<TaxAreaFileInfo>> ListFilesAsync(CancellationToken ct = default) => store.ListTaxAreaFilesAsync(ct);

    /// <summary>The states whose files are from before this quarter: their rates may have changed.</summary>
    public async Task<IReadOnlyList<string>> OldAsync(CancellationToken ct = default)
    {
        var quarter = TaxAreaFile.QuarterStart(Today);
        return [.. (await store.ListTaxAreaFilesAsync(ct)).Where(f => f.QuarterFrom < quarter).Select(f => f.State)];
    }

    /// <summary>Brings in a state's two files (CSV, or the zip they come in), in place of that state's earlier ones.</summary>
    public async Task<TaxAreaImport> ImportAsync(Stream rates, string rateFileName, Stream boundaries, string boundaryFileName, CancellationToken ct = default)
    {
        var today = Today;
        TaxAreas areas;
        try
        {
            using var rateText = Open(rates, rateFileName);
            using var boundaryText = Open(boundaries, boundaryFileName);
            areas = TaxAreas.Read(rateText, boundaryText, new DateOnly(today.Year - 1, 1, 1));
        }
        catch (InvalidDataException)
        {
            throw new DomainException("tax_areas.zip_damaged", "One of the zip files can't be opened. Download it again.");
        }

        var file = await store.GetTaxAreaFileAsync(areas.State, ct);
        var before = file is null ? null : Snapshot(file);
        if (file is null)
        {
            file = TaxAreaFile.Create(areas.State);
            store.Add(file);
        }

        file.Replace(areas, rateFileName, boundaryFileName, today, clock.UtcNow, user.Actor);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, before is null ? AuditAction.Created : AuditAction.Updated, FileEntity, file.Id, before, Snapshot(file)));
        var (changed, gone) = await UpdateRatesAsync(areas, await IsHomeAsync(areas.State, ct), today, ct);
        await store.SaveChangesAsync(ct);
        cache.Keep(file.Id, file.ImportedAt, areas);
        return new TaxAreaImport(areas.State, areas.Rates.Count, areas.Zips, areas.Plus4Ranges, areas.ByAddress, changed, gone);
    }

    /// <summary>Takes a state's files out. The rates and codes made from them stay as they are.</summary>
    public async Task RemoveAsync(string state, CancellationToken ct = default)
    {
        var file = await store.GetTaxAreaFileAsync((state ?? "").Trim().ToUpperInvariant(), ct) ?? throw new DomainException("tax_areas.none", "There are no files for that state.");
        store.Remove(file);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Deleted, FileEntity, file.Id, Snapshot(file), null));
        await store.SaveChangesAsync(ct);
    }

    /// <summary>What applies at a ZIP code in a state on a day (null: today); null when its files aren't here or don't have the ZIP.</summary>
    public async Task<TaxAreaMatch?> FindAsync(string state, string zip, DateOnly? on = null, CancellationToken ct = default) =>
        await AreasAsync((state ?? "").Trim().ToUpperInvariant(), ct) is { } areas ? areas.Find(zip, on ?? Today, await IsHomeAsync(areas.State, ct)) : null;

    /// <summary>What applies at a ZIP code in whichever state's files have it.</summary>
    public async Task<TaxAreaMatch?> FindZipAsync(string? zip, CancellationToken ct = default)
    {
        foreach (var file in await store.ListTaxAreaFilesAsync(ct))
        {
            if (await FindAsync(file.State, zip ?? "", null, ct) is { } match)
                return match;
        }

        return null;
    }

    /// <summary>
    /// The tax code that charges what applies at an address: one that has exactly those rates already, or a new one, with a
    /// tax rate for each jurisdiction that doesn't have one yet. Saved.
    /// </summary>
    public async Task<TaxCode> CodeForAsync(TaxAreaMatch match, string? city, CancellationToken ct = default)
    {
        var code = await CodeAsync(match, city, ct);
        await store.SaveChangesAsync(ct);
        return code;
    }

    /// <summary>The active customers whose address is in a state with files here, by name.</summary>
    public async Task<IReadOnlyList<TaxAreaCustomer>> CustomersAsync(CancellationToken ct = default)
    {
        var states = (await store.ListTaxAreaFilesAsync(ct)).Select(f => f.State).ToHashSet(StringComparer.Ordinal);
        if (states.Count == 0)
            return [];
        var codes = (await store.ListCodesAsync(ct)).ToDictionary(c => c.Id);
        var rates = (await store.ListRatesAsync(ct)).ToDictionary(r => r.Id);
        var today = Today;
        var found = new List<TaxAreaCustomer>();
        // State by state, so a big one is unpacked once.
        foreach (var group in (await sales.ListCustomersAsync(ct)).Where(c => c.IsActive).Select(c => (Customer: c, Address: AddressOf(c)))
                     .Where(x => states.Contains(x.Address.State)).GroupBy(x => x.Address.State))
        {
            var areas = (await AreasAsync(group.Key, ct))!;
            var home = await IsHomeAsync(group.Key, ct);
            foreach (var (customer, address) in group)
            {
                var code = customer.TaxCodeId is { } id ? codes.GetValueOrDefault(id) : null;
                found.Add(new TaxAreaCustomer(customer.Id, customer.DisplayName, address.Zip, group.Key, areas.Find(address.Zip, today, home), code,
                    code?.RateIds.Sum(r => rates.TryGetValue(r, out var rate) ? rate.PercentOn(today) : 0m), customer.ExemptionOn(today) is not null));
            }
        }

        return [.. found.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Gives the chosen customers the tax code their address has.</summary>
    /// <returns>How many were changed.</returns>
    public async Task<int> ApplyAsync(IReadOnlyCollection<Guid> customerIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(customerIds);
        if (customerIds.Count == 0)
            throw new DomainException("tax_areas.no_customers", "Tick at least one customer.");
        var wanted = customerIds.ToHashSet();
        var changed = 0;
        foreach (var found in (await CustomersAsync(ct)).Where(c => wanted.Contains(c.Id) && c.Match is not null))
        {
            var customer = await sales.GetCustomerAsync(found.Id, ct) ?? throw new EntityNotFoundException("customer", found.Id);
            var code = await CodeAsync(found.Match!, AddressOf(customer).City, ct);
            if (customer.TaxCodeId == code.Id)
                continue;
            var before = JsonSerializer.Serialize(new { customer.DisplayName, TaxCode = found.Code?.Name });
            customer.SetTaxCode(code.Id);
            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, "customer", customer.Id, before, JsonSerializer.Serialize(new { customer.DisplayName, TaxCode = code.Name })));
            changed++;
        }

        await store.SaveChangesAsync(ct);
        return changed;
    }

    /// <summary>Where a customer's goods go: the shipping address, else the billing one, when it ends in a state and ZIP.</summary>
    public static AddressParts AddressOf(Customer customer)
    {
        ArgumentNullException.ThrowIfNull(customer);
        return AddressParts.Parse(customer.ShippingAddress) is { State.Length: > 0 } ship ? ship : AddressParts.Parse(customer.BillingAddress);
    }

    /// <summary>What a jurisdiction is called here until someone renames its rate: the files have codes, not names.</summary>
    public static string NameOf(TaxArea area, string state)
    {
        ArgumentNullException.ThrowIfNull(area);
        return area.Kind switch
        {
            TaxAreaKind.State => $"{state} state",
            TaxAreaKind.County => $"{state} county {area.Code}",
            TaxAreaKind.Place => $"{state} city or town {area.Code}",
            _ => $"{state} district {area.Code}",
        };
    }

    private async Task<TaxCode> CodeAsync(TaxAreaMatch match, string? city, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(match);
        var agency = (await store.ListAgenciesAsync(ct)).FirstOrDefault(a => a.IsActive && a.Region == match.State)
            ?? throw new DomainException("tax_areas.no_agency", $"There's no tax agency for {match.State} yet. Add the one you pay its sales tax to, with {match.State} as its state, once you're registered there.");
        if (match.Areas.Count == 0)
            throw new DomainException("tax_areas.no_tax", "No sales tax applies at that address, by the state's files.");
        if (match.Areas.Count > TaxCode.MaxRates)
            throw new DomainException("tax_areas.too_many", $"{match.Areas.Count} jurisdictions tax that address, and a tax code holds {TaxCode.MaxRates}. Make its code by hand.");
        var areas = (await AreasAsync(match.State, ct))!;
        var home = await IsHomeAsync(match.State, ct);
        var rates = (await store.ListRatesAsync(ct)).ToList();
        var ids = new List<Guid>();
        foreach (var (area, percent) in match.Areas)
        {
            var key = area.Key(match.State);
            var rate = rates.FirstOrDefault(r => r.AreaKey == key && r.IsActive && r.AgencyId == agency.Id);
            if (rate is null)
            {
                rate = TaxRate.Create(new TaxRateDetails(Free(NameOf(area, match.State), rates.Select(r => r.Name)), agency.Id, percent));
                rate.ForArea(key);
                foreach (var (from, coming) in areas.Coming(area, Today, home))
                    rate.SetChange(from, coming);
                store.Add(rate);
                store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, SalesTaxService.RateEntity, rate.Id, null, SalesTaxService.Snapshot(rate)));
                rates.Add(rate);
            }

            ids.Add(rate.Id);
        }

        var codes = await store.ListCodesAsync(ct);
        if (codes.FirstOrDefault(c => c.IsActive && c.RateIds.Count == ids.Count && c.RateIds.ToHashSet().SetEquals(ids)) is { } same)
            return same;
        var place = match.Areas.Any(a => a.Area.Kind == TaxAreaKind.Place) && !string.IsNullOrWhiteSpace(city) ? $"{city.Trim()}, {match.State}"
            : match.Areas.FirstOrDefault(a => a.Area.Kind == TaxAreaKind.County).Area is { } county ? NameOf(county, match.State) : $"{match.State} state";
        var code = TaxCode.Create(new TaxCodeDetails(Free(place, codes.Select(c => c.Name)), ids,
            $"From {match.State}'s rate files{(match.ReportingCode is { } reporting ? $"; reporting code {reporting}" : "")}"));
        store.Add(code);
        store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Created, SalesTaxService.CodeEntity, code.Id, null, SalesTaxService.Snapshot(code)));
        // So the next customer's lookup in this same save finds them.
        await store.SaveChangesAsync(ct);
        return code;
    }

    /// <summary>A name not taken yet, cut to fit.</summary>
    private static string Free(string name, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        name = name.Length > 90 ? name[..90] : name;
        return Enumerable.Range(1, 9_999).Select(n => n == 1 ? name : $"{name} {n}").First(n => !names.Contains(n));
    }

    /// <summary>Puts what the new files say on the rates made from this state's earlier ones: today's percent and those already announced.</summary>
    private async Task<(IReadOnlyList<string> Changed, IReadOnlyList<string> Gone)> UpdateRatesAsync(TaxAreas areas, bool home, DateOnly today, CancellationToken ct)
    {
        List<string> changed = [], gone = [];
        foreach (var rate in (await store.ListRatesAsync(ct)).Where(r => r.IsActive && r.AreaKey?.StartsWith($"{areas.State}:", StringComparison.Ordinal) == true).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (areas.Area(rate.AreaKey!) is not { } area)
            {
                gone.Add(rate.Name);
                continue;
            }

            var before = SalesTaxService.Snapshot(rate);
            var changes = new List<(DateOnly From, decimal Percent)>();
            if (areas.RateOn(area, today, home) is { } now && now.Percent != rate.PercentOn(today))
                changes.Add((now.From, now.Percent));
            changes.AddRange(areas.Coming(area, today, home).Where(c => c.Percent != rate.PercentOn(c.From)));
            if (changes.Count == 0)
                continue;
            foreach (var (from, percent) in changes)
            {
                rate.SetChange(from, percent);
                changed.Add($"{rate.Name}: {percent:0.####}% from {from:d}");
            }

            store.Add(AuditRecord.Create(clock.UtcNow, user.Actor, AuditAction.Updated, SalesTaxService.RateEntity, rate.Id, before, SalesTaxService.Snapshot(rate)));
        }

        return (changed, gone);
    }

    private async Task<TaxAreas?> AreasAsync(string state, CancellationToken ct)
    {
        if ((await store.ListTaxAreaFilesAsync(ct)).FirstOrDefault(f => f.State == state) is not { } info)
            return null;
        if (cache.Get(info.Id, info.ImportedAt) is { } kept)
            return kept;
        var file = await store.GetTaxAreaFileAsync(state, ct);
        if (file is null)
            return null;
        var areas = TaxAreas.Unpack(file.Packed);
        cache.Keep(file.Id, file.ImportedAt, areas);
        return areas;
    }

    /// <summary>The company's own address is in the state (or isn't known): the rate on sales from inside it applies.</summary>
    private async Task<bool> IsHomeAsync(string state, CancellationToken ct) =>
        AddressParts.Parse((await companies.GetCompanyAsync(ct))?.Address).State is var own && (own.Length == 0 || own == state);

    /// <summary>A file as text: itself, or the one CSV in its zip.</summary>
    private static StreamReader Open(Stream stream, string name)
    {
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return new StreamReader(stream, Encoding.UTF8);
        var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.Entries.Where(e => e.Length > 0 && Path.GetExtension(e.Name).ToUpperInvariant() is ".CSV" or ".TXT").MaxBy(e => e.Length)
            ?? throw new DomainException("tax_areas.zip_empty", $"There's no CSV file in {name}.");
        return entry.Length > MaxUnzippedBytes ? throw new DomainException("tax_areas.too_big", $"The file in {name} is bigger than any state's.") : new StreamReader(entry.Open(), Encoding.UTF8);
    }

    private static string Snapshot(TaxAreaFile f) => JsonSerializer.Serialize(new { f.State, f.RateFileName, f.BoundaryFileName, f.QuarterFrom });
}
