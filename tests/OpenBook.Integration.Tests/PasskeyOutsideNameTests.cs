using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenBook.Infrastructure.Persistence;
using OpenBook.Web.Hosting;
using OpenBook.Web.Hosting.Outside;
using OpenBook.Web.Security;

namespace OpenBook.Integration.Tests;

/// <summary>
/// A passkey's site is the request's Host header, which a script chooses (audit 2026-12-18, R2-4). On the ordinary port, a
/// passkey for the outside port's web name waits for an admin, so a password and a forged Host don't open the outside
/// port. Setup as <see cref="OutsidePortTests"/>: an outside port (8082), requests say their port and address.
/// </summary>
public sealed class PasskeyOutsideNameTests : IAsyncLifetime
{
    private const string PortHeader = "X-Test-Port";
    private const string AddressHeader = "X-Test-Address";
    private const int Outside = 8082;
    private const string Password = "correct horse battery";
    private const string PublicName = "books.example.com";
    private const byte Present = 0x01, Verified = 0x04, HasCredential = 0x40;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-passkey-name-{Guid.NewGuid():N}");
    private WebTestDatabase _database = null!;
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _browser = null!;

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        _database = new WebTestDatabase(_folder, "names.db");
        await _database.CreateAsync();
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            _database.Apply(b);
            b.UseSetting("OpenBook:DataProtectionKeys", Path.Combine(_folder, "keys"));
            b.UseSetting("OpenBook:RateLimits:SignInPerMinute", "0");
            b.UseSetting(OutsidePort.Key, Outside.ToString(CultureInfo.InvariantCulture));
            b.UseSetting(OutsidePort.WebNameKey, "https://" + PublicName.ToUpperInvariant() + "/");
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter, TestConnections>());
        });
        _browser = await PageSmokeTests.SetUpAsync(_app);
    }

    public async Task DisposeAsync()
    {
        await _app.DisposeAsync();
        SqliteConnection.ClearAllPools();
        await _database.DropAsync();
        TestFolder.Delete(_folder);
    }

    private sealed class TestConnections : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((http, go) =>
            {
                if (int.TryParse(http.Request.Headers[PortHeader], CultureInfo.InvariantCulture, out var port))
                    http.Connection.LocalPort = port;
                if (IPAddress.TryParse(http.Request.Headers[AddressHeader], out var address))
                    http.Connection.RemoteIpAddress = address;
                return go(http);
            });
            next(app);
        };
    }

    private static HttpRequestMessage From(HttpMethod method, string path, bool outside, string? host = null, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (outside)
            request.Headers.Add(PortHeader, Outside.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(AddressHeader, outside ? "198.51.100.7" : "192.168.1.20");
        if (host is not null)
            request.Headers.Host = host;
        return request;
    }

    private static string Token(string page) => WebUtility.HtmlDecode(PageSmokeTests.Token().Match(page).Groups[1].Value);

    /// <summary>
    /// On the ordinary port, with the user's password, a script posts a passkey made for the outside web name by sending
    /// that name as the Host header. It waits for an admin (and they're told), so it doesn't open the outside port.
    /// </summary>
    [Fact]
    public async Task A_forged_Host_inside_doesnt_get_an_approved_passkey_for_the_outside_web_name()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var credential = RandomNumberGenerator.GetBytes(16);
        var added = await AddAsync(key, credential, PublicName);
        var stored = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.AsNoTracking().SingleAsync());
        Assert.Equal("/account/passkeys?done=waiting", added.Headers.Location?.OriginalString);
        Assert.Equal(PublicName, stored.Site);
        Assert.False(stored.IsApproved);

        // From the internet, on the outside port, it signs in but only as far as adding a passkey.
        var outsider = _app.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var challenges = _app.Services.GetRequiredService<PasskeyChallenges>();
        using var loginPage = From(HttpMethod.Get, "/login", outside: true, host: PublicName);
        var login = await (await outsider.SendAsync(loginPage)).Content.ReadAsStringAsync();
        var (signInChallenge, signInToken) = challenges.Make(null);
        var getClient = Json("webauthn.get", signInChallenge, $"http://{PublicName}");
        byte[] getData = [.. SHA256.HashData(Encoding.UTF8.GetBytes(PublicName)), Present | Verified, 0, 0, 0, 0];
        var signature = key.SignData([.. getData, .. SHA256.HashData(getClient)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        using var signIn = From(HttpMethod.Post, "/login/passkey", outside: true, host: PublicName, content: new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(login),
            ["token"] = signInToken,
            ["credentialId"] = Encode(credential),
            ["clientData"] = Encode(getClient),
            ["authenticatorData"] = Encode(getData),
            ["signature"] = Encode(signature),
            ["returnUrl"] = "/",
        }));
        await outsider.SendAsync(signIn);
        using var settings = From(HttpMethod.Get, "/settings", outside: true, host: PublicName);
        var reached = await outsider.SendAsync(settings);
        Assert.NotEqual(HttpStatusCode.OK, reached.StatusCode);
        Assert.StartsWith("/account/passkeys", reached.Headers.Location?.OriginalString, StringComparison.Ordinal);
    }

    /// <summary>The office's own names are as before: a passkey added on the ordinary port counts at once.</summary>
    [Theory]
    [InlineData("localhost")]
    [InlineData("books-server")]
    public async Task A_passkey_for_an_inside_name_still_counts_at_once(string host)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var added = await AddAsync(key, RandomNumberGenerator.GetBytes(16), host);
        var stored = await InScope(sp => sp.GetRequiredService<OpenBookDbContext>().UserPasskeys.AsNoTracking().SingleAsync());
        Assert.Equal("/account/passkeys?done=added", added.Headers.Location?.OriginalString);
        Assert.Equal(host, stored.Site);
        Assert.True(stored.IsApproved);
    }

    /// <summary>The web name the Cloudflare helper made for OpenBook's own people counts without the setting.</summary>
    [Fact]
    public void The_name_the_Cloudflare_helper_made_counts_as_the_outside_web_name()
    {
        var folder = Path.Combine(_folder, "server");
        Directory.CreateDirectory(folder);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenBook:Install"] = "WindowsServer",
            ["OpenBook:WindowsServer:Folder"] = folder,
        }).Build();
        var installation = Installation.Read(configuration);
        var link = new CloudflareLink("0123456789abcdef0123456789abcdef", "abcdefabcdefabcdefabcdefabcdefab", "example.com", Guid.NewGuid().ToString(),
            "pay.example.com", "0123456789abcdef0123456789abcdef", "books.example.com", "abcdefabcdefabcdefabcdefabcdefab");
        new OutsideState("https://books.example.com", "https://pay.example.com", DateTimeOffset.UtcNow, link).Write(installation);
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton(installation).AddSingleton<IConfiguration>(configuration).BuildServiceProvider(),
        };

        Assert.True(OutsidePort.IsWebName(http, "books.example.com"));
        Assert.True(OutsidePort.IsWebName(http, "Books.Example.com."));
        Assert.True(OutsidePort.IsWebName(http, "pay.example.com"));
        Assert.False(OutsidePort.IsWebName(http, "localhost"));
        Assert.False(OutsidePort.IsWebName(http, "example.com"));
    }

    private async Task<HttpResponseMessage> AddAsync(ECDsa key, byte[] credential, string host)
    {
        var userId = await InScope(async sp => (await sp.GetRequiredService<OpenBookDbContext>().Users.SingleAsync()).Id);
        var (challenge, token) = _app.Services.GetRequiredService<PasskeyChallenges>().Make(userId);
        var clientData = Json("webauthn.create", challenge, $"http://{host}");
        var authData = (byte[])[.. SHA256.HashData(Encoding.UTF8.GetBytes(host)), Present | Verified | HasCredential, 0, 0, 0, 0, .. new byte[16], 0, (byte)credential.Length, .. credential, .. Ec2(key)];
        byte[] attestation = [0xa3, .. Text("fmt"), .. Text("none"), .. Text("attStmt"), 0xa0, .. Text("authData"), .. Bytes(authData)];
        using var pageRequest = From(HttpMethod.Get, "/account/passkeys", outside: false);
        var page = await (await _browser.SendAsync(pageRequest)).Content.ReadAsStringAsync();
        using var add = From(HttpMethod.Post, "/account/passkeys/add", outside: false, host: host, content: new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page),
            ["token"] = token,
            ["password"] = Password,
            ["name"] = "Script",
            ["clientData"] = Encode(clientData),
            ["attestationObject"] = Encode(attestation),
            ["algorithm"] = "-7",
        }));
        return await _browser.SendAsync(add);
    }

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static byte[] Json(string type, string challenge, string origin) =>
        Encoding.UTF8.GetBytes($$"""{"type":"{{type}}","challenge":"{{challenge}}","origin":"{{origin}}","crossOrigin":false}""");

    private static byte[] Ec2(ECDsa key)
    {
        var point = key.ExportParameters(false).Q;
        return [0xa5, 0x01, 0x02, 0x03, 0x26, 0x20, 0x01, 0x21, .. Bytes(point.X!), 0x22, .. Bytes(point.Y!)];
    }

    private static byte[] Bytes(byte[] value) => value.Length < 24
        ? [(byte)(0x40 | value.Length), .. value]
        : value.Length <= 255 ? [0x58, (byte)value.Length, .. value] : [0x59, (byte)(value.Length >> 8), (byte)value.Length, .. value];

    private static byte[] Text(string value) => [(byte)(0x60 | value.Length), .. Encoding.UTF8.GetBytes(value)];

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
