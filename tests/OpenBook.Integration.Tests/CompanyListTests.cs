using Microsoft.Extensions.Configuration;
using OpenBook.Web.Hosting;

namespace OpenBook.Integration.Tests;

/// <summary>Several companies in one install (L19): the list, its folders, switching's sign-in and the <c>--company</c> argument.</summary>
public sealed class CompanyListTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"openbook-companies-{Guid.NewGuid():N}");

    public CompanyListTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => TestFolder.Delete(_folder);

    [Fact]
    public void An_install_without_a_list_keeps_its_first_company_in_the_data_folder_and_writes_nothing()
    {
        var list = CompanyList.Load(_folder);

        var only = Assert.Single(list.All);
        Assert.Equal(CompanyList.FirstId, only.Id);
        Assert.Equal(_folder, list.FolderOf(only));
        Assert.Equal("Your first company", only.DisplayName);
        Assert.Same(only, list.Open);
        Assert.False(File.Exists(list.File));

        // Opening and renaming the one company keep it that way: the list is written once a second company is added.
        list.Opened(CompanyList.FirstId, "Desk Co", DateTimeOffset.UnixEpoch);
        list.Renamed("Desk Co Inc");
        Assert.False(File.Exists(list.File));
        Assert.Equal("Desk Co Inc", list.Open.DisplayName);
    }

    [Fact]
    public void A_new_company_gets_its_own_folder_and_survives_a_reload()
    {
        var list = CompanyList.Load(_folder);
        list.Opened(CompanyList.FirstId, "Desk Co", DateTimeOffset.UnixEpoch);

        var acme = list.Add("  Acme Hardware, LLC ");
        Assert.Equal("acme-hardware-llc", acme.Id);
        Assert.Equal("Acme Hardware, LLC", acme.Name);
        Assert.Equal(Path.Combine(CompanyList.Subfolder, "Acme Hardware, LLC"), acme.Folder);
        Assert.True(Directory.Exists(list.FolderOf(acme)));

        // The same name again gets another id and folder; a folder already there isn't taken over.
        Directory.CreateDirectory(Path.Combine(_folder, CompanyList.Subfolder, "Beta"));
        var beta = list.Add("Beta");
        Assert.Equal(Path.Combine(CompanyList.Subfolder, "Beta (2)"), beta.Folder);
        var acme2 = list.Add("acme hardware llc");
        Assert.Equal("acme-hardware-llc-2", acme2.Id);

        var reloaded = CompanyList.Load(_folder);
        Assert.Equal(["main", "acme-hardware-llc", "beta", "acme-hardware-llc-2"], reloaded.All.Select(c => c.Id));
        Assert.Equal("Desk Co", reloaded.Open.Name);
        Assert.Equal(CompanyList.FirstId, reloaded.Open.Id);
        Assert.DoesNotContain("DisplayName", File.ReadAllText(list.File), StringComparison.Ordinal);
    }

    [Fact]
    public void Names_and_folders_are_made_safe()
    {
        Assert.Equal("cafe-del-mar", CompanyList.Slug("Café del Mar"));
        Assert.Equal("company", CompanyList.Slug("!!!"));
        Assert.Equal("company", CompanyList.Slug("Main"));
        Assert.Equal("a-b", CompanyList.Slug("a / b"));
        Assert.Equal("Company CON", CompanyList.FolderName("CON"));
        Assert.Equal("Company", CompanyList.FolderName("..."));
        Assert.Equal("A B", CompanyList.FolderName("A:B."));
        Assert.True(CompanyList.FolderName(new string('x', 300)).Length <= 60);

        var list = CompanyList.Load(_folder);
        Assert.Throws<ArgumentException>(() => list.Add("   "));
        Assert.Throws<ArgumentException>(() => list.Add(new string('x', CompanyList.MaxName + 1)));
    }

    [Fact]
    public void Archiving_hides_a_closed_company_and_never_the_open_one()
    {
        var list = CompanyList.Load(_folder);
        var other = list.Add("Other Co");

        Assert.Throws<InvalidOperationException>(() => list.SetArchived(CompanyList.FirstId, archived: true));
        list.SetArchived(other.Id, archived: true);
        Assert.DoesNotContain(list.Shown, c => c.Id == other.Id);
        Assert.True(Directory.Exists(list.FolderOf(other)));

        // Opening it shows it again.
        list.Opened(other.Id, null, DateTimeOffset.UnixEpoch);
        Assert.False(list.Open.Archived);
        Assert.Equal(other.Id, list.Shown[0].Id);
    }

    [Fact]
    public void A_company_is_found_by_its_id_or_its_name()
    {
        var list = CompanyList.Load(_folder);
        var acme = list.Add("Acme");
        list.Renamed("Desk Co");

        Assert.Equal(acme.Id, list.Find("ACME")!.Id);
        Assert.Equal(CompanyList.FirstId, list.Find(" desk co ")!.Id);
        Assert.Null(list.Find("Nobody"));
        Assert.Contains("\"Desk Co\" (main)", CompanyRun.NoSuchCompany("Nobody", list), StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_that_points_outside_the_data_folder_drops_those_companies()
    {
        File.WriteAllText(Path.Combine(_folder, CompanyList.FileName), """
            { "Open": "away", "Companies": [
              { "Id": "away", "Name": "Away", "Folder": "../elsewhere" },
              { "Id": "rooted", "Name": "Rooted", "Folder": "/tmp/x" },
              { "Id": "Bad Id", "Name": "Bad", "Folder": "Companies/Bad" },
              { "Id": "fine", "Name": "Fine", "Folder": "Companies/Fine" } ] }
            """);

        var list = CompanyList.Load(_folder);

        Assert.Equal(["main", "fine"], list.All.Select(c => c.Id));
        Assert.Equal(CompanyList.FirstId, list.Open.Id);
    }

    [Fact]
    public void A_list_that_cannot_be_read_is_said_plainly()
    {
        File.WriteAllText(Path.Combine(_folder, CompanyList.FileName), "{ not json");
        var ex = Assert.Throws<InvalidOperationException>(() => CompanyList.Load(_folder));
        Assert.Contains("isn't readable", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Another_company_keeps_the_install_but_not_its_file_or_backups()
    {
        var install = Installation.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["OpenBook:Install"] = "Desktop",
            ["OpenBook:Desktop:DataFolder"] = Path.Combine(_folder, "Documents"),
            ["OpenBook:Desktop:AppFolder"] = Path.Combine(_folder, "AppData"),
        }).Build());
        var other = install.ForCompany(Path.Combine(CompanyList.Subfolder, "Other"));

        Assert.Equal(install.DataFolder, other.DataFolder);
        Assert.Equal(install.RunningFile, other.RunningFile);
        Assert.Equal(Path.Combine(install.DataFolder!, CompanyList.Subfolder, "Other", "openbook.db"), other.CompanyFile);
        Assert.Equal(Path.Combine(install.DataFolder!, CompanyList.Subfolder, "Other", "Backups"), other.BackupFolder);
        Assert.True(install.KeepsCompanies);
        Assert.Equal(5188, other.OnPort(5188).Port);
        Assert.Equal(other.CompanyFile, other.OnPort(5188).CompanyFile);
    }

    [Fact]
    public void The_company_argument_is_taken_out_of_the_rest()
    {
        string[] args = ["backup", "--company", "Acme Co", "--to", "x"];
        Assert.Equal("Acme Co", CompanyRun.TakeCompanyArgument(ref args));
        Assert.Equal(["backup", "--to", "x"], args);

        args = ["--company=acme"];
        Assert.Equal("acme", CompanyRun.TakeCompanyArgument(ref args));
        Assert.Empty(args);

        args = ["serve"];
        Assert.Null(CompanyRun.TakeCompanyArgument(ref args));
        Assert.Equal(["serve"], args);
    }

    [Fact]
    public void A_switch_carries_the_sign_in_once_and_only_into_the_company_it_was_for()
    {
        var list = CompanyList.Load(_folder);
        var other = list.Add("Other Co");
        var companies = new CompanySwitch(list);
        var stopped = 0;
        companies.Attach(() => stopped++);
        var now = DateTimeOffset.UnixEpoch;

        var token = companies.Hand(other.Id, "owner", "secret", now);
        Assert.False(companies.Arrived(token, now));
        Assert.Null(companies.Take(token, now));

        companies.Open(other);
        companies.Open(list.Open);
        Assert.Equal(1, stopped);
        Assert.Same(other, companies.Next);
        Assert.True(companies.Switching);
        Assert.False(companies.Arrived(token, now));

        // The other company opens: the loop notes it, then attaches it.
        list.Opened(other.Id, "Other Co", now);
        companies.Attach(() => stopped++);
        Assert.False(companies.Switching);
        Assert.False(companies.Arrived("nonsense", now));
        Assert.True(companies.Arrived(token, now));
        Assert.False(companies.Arrived(token, now + CompanySwitch.HandoffLife));

        var handoff = companies.Take(token, now);
        Assert.Equal(("owner", "secret"), (handoff!.Username, handoff.Password));
        Assert.Null(companies.Take(token, now));
    }

    [Fact]
    public void A_single_company_install_cannot_switch()
    {
        var companies = new CompanySwitch(null);
        Assert.False(companies.Available);
        Assert.Throws<InvalidOperationException>(() => companies.Open(new CompanyEntry("x", "X", "x")));
    }
}
