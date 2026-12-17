using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace OpenBook.Web.Hosting;

/// <summary>
/// Opening another of the install's companies (L19, 2026-12-17). Made once per process, before the first company opens, and
/// kept while the companies are opened and closed in turn (<c>Program</c>'s loop): the open company is backed up, its
/// pages and jobs stop, and the same process opens the other one at the same address. What the next company needs to
/// know about the switch (who asked, to sign them in there) is kept here, in memory only, for a couple of minutes.
/// </summary>
public sealed class CompanySwitch
{
    /// <summary>How long the sign-in carried to the next company waits to be used.</summary>
    public static readonly TimeSpan HandoffLife = TimeSpan.FromMinutes(3);

    private readonly ConcurrentDictionary<string, Handoff> _handoffs = new(StringComparer.Ordinal);
    private Action? _stop;
    private CompanyEntry? _next;

    /// <param name="companies">Null for an install that keeps one company (Server: Docker, a server or <c>dotnet run</c>).</param>
    public CompanySwitch(CompanyList? companies) => Companies = companies;

    public CompanyList? Companies { get; }

    /// <summary>Whether this install can keep several companies (Desktop and Server for Windows, for now).</summary>
    public bool Available => Companies is not null;

    /// <summary>Set once a switch is asked for: the company to open when the open one has closed.</summary>
    public CompanyEntry? Next => Volatile.Read(ref _next);

    /// <summary>True between asking for a switch and the next company opening: the running file stays, since the address does.</summary>
    public bool Switching => Next is not null;

    /// <summary>Desktop: the next company opens a browser tab when it starts (a switch from the tray icon, where no page waits for it).</summary>
    public bool OpensBrowser => Volatile.Read(ref _opensBrowser);

    private bool _opensBrowser;

    /// <summary>A problem the last switch ran into that the next company's pages should say (a backup that couldn't be restored).</summary>
    public string? Problem { get; private set; }

    private string? _restoreFrom;

    /// <summary>A backup to put in place as the next company's file before it opens, when it was made from one; once.</summary>
    internal string? TakeRestore() => Interlocked.Exchange(ref _restoreFrom, null);

    /// <summary>Each company, once it's running: how to close it.</summary>
    internal void Attach(Action stop)
    {
        Volatile.Write(ref _stop, stop);
        Volatile.Write(ref _opensBrowser, false);
        Volatile.Write(ref _next, null);
    }

    /// <summary>The loop, once the next company is open: a problem to show there, and nothing more to do for the switch.</summary>
    internal void Opened(string? problem) => Problem = problem;

    /// <summary>
    /// Closes the open company (the caller backed it up) and opens <paramref name="target"/> in its place. Call once the answer
    /// to the person who asked has gone: the server stops taking requests at once.
    /// </summary>
    /// <param name="restoreFrom">A backup file to put in place as the new company's file first (a company started from a backup).</param>
    /// <param name="openBrowser">Open a browser tab at the next company once it's running (Desktop's tray icon).</param>
    public void Open(CompanyEntry target, string? restoreFrom = null, bool openBrowser = false)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Companies is null)
            throw new InvalidOperationException("This install keeps one company.");
        if (Interlocked.CompareExchange(ref _next, target, null) is not null)
            return;
        Volatile.Write(ref _restoreFrom, restoreFrom);
        Volatile.Write(ref _opensBrowser, openBrowser);
        Volatile.Read(ref _stop)?.Invoke();
    }

    /// <summary>
    /// Keeps the sign-in the switch asked for, for the next company to try once: a token the browser brings back
    /// (<see cref="Take"/>). The password is only in memory and only until then.
    /// </summary>
    /// <param name="companyId">The company being opened: the token is only taken once that company is the one open.</param>
    /// <param name="username">Who switched; signed in there when that company has the same user with the same password.</param>
    /// <param name="password">Typed to confirm the switch.</param>
    public string Hand(string companyId, string username, string password, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(companyId);
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);
        foreach (var old in _handoffs.Where(h => h.Value.Expires <= now).Select(h => h.Key).ToList())
            _handoffs.TryRemove(old, out _);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        _handoffs[token] = new Handoff(companyId, username, password, now + HandoffLife);
        return token;
    }

    /// <summary>
    /// Whether the company <paramref name="token"/> was handed for is now the one open and answering, so the browser waiting
    /// on it can come in (the opening page asks this every second or so).
    /// </summary>
    public bool Arrived(string? token, DateTimeOffset now) =>
        !string.IsNullOrEmpty(token) && Next is null && _handoffs.TryGetValue(token, out var handoff) && handoff.Expires > now
        && string.Equals(Companies?.Open.Id, handoff.CompanyId, StringComparison.Ordinal);

    /// <summary>
    /// The sign-in kept for <paramref name="token"/>, once, and only in the company it was handed for: null when there's none,
    /// it's too old, or that company isn't open (yet).
    /// </summary>
    public Handoff? Take(string? token, DateTimeOffset now)
    {
        foreach (var old in _handoffs.Where(h => h.Value.Expires <= now).Select(h => h.Key).ToList())
            _handoffs.TryRemove(old, out _);
        if (!Arrived(token, now) || !_handoffs.TryRemove(token!, out var handoff))
            return null;
        return handoff;
    }

    /// <summary>What the switch carries to the next company for one browser.</summary>
    public sealed record Handoff(string CompanyId, string Username, string Password, DateTimeOffset Expires);
}
