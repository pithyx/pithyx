using Pithyx.Daemon.Backups;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>The names in a backup's versions (#415): spans of versions, versions that go, and what a search returns.</summary>
public sealed class BackupNameIndexTests : IDisposable
{
    private static readonly string[] Roots = ["/tank/docs"];

    private readonly string _folder = Directory.CreateTempSubdirectory("pithyx-names-").FullName;
    private readonly BackupNameIndex _index;

    public BackupNameIndexTests() => _index = BackupNameIndex.Open(_folder);

    public void Dispose()
    {
        _index.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void ANameIsFoundInTheVersionsThatHaveItAndSaysWhenItWent()
    {
        All("v1", "report.docx", "notes/Ärger.txt");
        Changed("v2", ["plan.md"], []);
        Changed("v3", [], ["report.docx"]);
        Changed("v4", ["report.docx"], ["plan.md"]);

        Assert.Equal(["/tank/docs/report.docx in v4,v2,v1, gone in -"], Find("report"));
        Assert.Equal(["/tank/docs/plan.md in v3,v2, gone in v4"], Find("PLAN"));
        // Every word has to match, whatever its case.
        Assert.Equal(["/tank/docs/notes/Ärger.txt in v4,v3,v2,v1, gone in -"], Find("txt ärger"));
        Assert.Empty(Find("report md"));
        // Nothing above the backup's folders is a hit.
        Assert.Empty(Find("tank"));
    }

    [Fact]
    public void AVersionReadWholeGivesTheSameAsItsDifference()
    {
        All("v1", "a.txt", "old/b.txt");
        All("v2", "a.txt", "new/c.txt");

        Assert.Equal(["/tank/docs/a.txt in v2,v1, gone in -"], Find("a.txt"));
        Assert.Equal(["/tank/docs/old/b.txt in v1, gone in v2"], Find("b.txt"));
        Assert.Equal(["/tank/docs/new/c.txt in v2, gone in -"], Find("c.txt"));
    }

    [Fact]
    public void VersionsTheRetentionRemovedLeaveWithTheNamesOnlyTheyHad()
    {
        All("v1", "first.txt", "always.txt");
        Changed("v2", ["second.txt"], ["first.txt"]);
        Changed("v3", [], ["second.txt"]);

        Assert.Equal(1, _index.Keep(["v3"]));

        Assert.Empty(Find("first"));
        Assert.Empty(Find("second"));
        Assert.Equal(["/tank/docs/always.txt in v3, gone in -"], Find("always"));
    }

    [Fact]
    public void WithoutTheNewestVersionItGoesOnFromTheOneBefore()
    {
        All("v1", "a.txt");
        Changed("v2", ["b.txt"], ["a.txt"]);

        Assert.Equal(1, _index.Keep(["v1", "v3"]));
        Assert.Equal("v1", _index.Newest());
        Changed("v3", ["c.txt"], []);

        Assert.Equal(["/tank/docs/a.txt in v3,v1, gone in -"], Find("a.txt"));
        Assert.Empty(Find("b.txt"));
        // A version that turns up before the ones it holds makes it start over.
        Assert.Equal(0, _index.Keep(["v0", "v1", "v3"]));
        Assert.Empty(Find("a.txt"));
    }

    [Fact]
    public void AVersionThatWasNotFinishedLeavesNothingAndABrokenFileIsMadeAgain()
    {
        All("v1", "a.txt");
        using (var adding = _index.Add("v2", Roots, complete: false))
        {
            adding.Has("/tank/docs/half.txt", folder: false);
        }
        Assert.Empty(Find("half"));
        Assert.Equal(["v1"], _index.Readable());

        _index.Dispose();
        File.WriteAllText(Path.Combine(_folder, BackupNameIndex.FileName), new string('x', 8192));
        using var again = BackupNameIndex.Open(_folder);
        Assert.Empty(again.Readable());
    }

    private void All(string version, params string[] names)
    {
        using var adding = _index.Add(version, Roots, complete: true);
        adding.Has("/tank", folder: true);
        adding.Has("/tank/docs", folder: true);
        foreach (var name in names)
        {
            adding.Has("/tank/docs/" + name, folder: false);
        }
        adding.Commit();
    }

    private void Changed(string version, string[] added, string[] removed)
    {
        using var adding = _index.Add(version, Roots, complete: false);
        foreach (var name in removed)
        {
            adding.Lacks("/tank/docs/" + name);
        }
        foreach (var name in added)
        {
            adding.Has("/tank/docs/" + name, folder: false);
        }
        adding.Commit();
    }

    private List<string> Find(string query) =>
        [.. _index.Find(Pithyx.Daemon.Files.Search.SearchStore.KeyOf(query).Split(' '), 10)
            .Select(match => $"{match.Path} in {string.Join(',', match.Origins)}, gone in {match.GoneIn ?? "-"}")];
}
