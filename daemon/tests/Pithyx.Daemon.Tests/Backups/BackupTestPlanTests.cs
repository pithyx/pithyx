using Pithyx.Daemon.Backups;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>How a restore test splits a version into portions the pool has room for (#459, D432).</summary>
public sealed class BackupTestPlanTests
{
    private static readonly ResticNode[] Version =
    [
        Folder("/tank"), Folder("/tank/media"),
        Folder("/tank/media/a"), File("/tank/media/a/1", 40), File("/tank/media/a/2", 30),
        Folder("/tank/media/b"), File("/tank/media/b/1", 20),
        Folder("/tank/media/c"), Folder("/tank/media/c/deep"), File("/tank/media/c/deep/1", 90), File("/tank/media/c/2", 60), File("/tank/media/c/3", 50),
        File("/tank/media/disk.img", 900), File("/tank/media/z", 5), new("/tank/media/link", false, false, 0),
    ];

    [Fact]
    public void AVersionThatFitsIsOnePortion()
    {
        var plan = Plan(2000);

        Assert.Equal((8, 1195), plan.Total);
        Assert.False(plan.NeedsFiles);
        var portion = Assert.Single(plan.Portions());
        Assert.Equal(["/tank"], portion.Paths);
        Assert.Equal((8, 1195, false), (portion.Files, portion.Bytes, portion.Stream));
    }

    [Fact]
    public void LargeFoldersAreSplitAndAFileLargerThanAPortionIsReadWithoutWritingIt()
    {
        var portions = Plan(100).Portions();

        Assert.Equal(
            ["/tank/media/a,/tank/media/b", "/tank/media/c/2", "/tank/media/c/3,/tank/media/z", "/tank/media/c/deep", "/tank/media/disk.img"],
            portions.Select(portion => string.Join(',', portion.Paths)));
        Assert.Equal((8, 1195), (portions.Sum(portion => portion.Files), portions.Sum(portion => portion.Bytes)));
        Assert.Equal(["/tank/media/disk.img"], portions.Where(portion => portion.Stream).SelectMany(portion => portion.Paths));
        Assert.All(portions, portion => Assert.True(portion.Stream || portion.Bytes <= 100));
    }

    [Fact]
    public void ATestWithALimitGoesOnWhereTheLastOneStoppedAndLeavesOutLargerFiles()
    {
        var portions = Plan(100).Portions();
        var seen = new List<string>();
        string? position = null;
        var tests = 0;
        do
        {
            (var taken, position) = BackupTestPlan.Limit(portions, 150, position);
            Assert.InRange(taken.Sum(portion => portion.Bytes), 1, 150);
            seen.AddRange(taken.Select(portion => portion.Paths[0]));
            tests++;
        }
        while (position is not null);

        Assert.Equal(2, tests);
        Assert.Equal(["/tank/media/a", "/tank/media/c/2", "/tank/media/c/3", "/tank/media/c/deep"], seen);
        Assert.Equal((portions, null), BackupTestPlan.Limit(portions, 0, "/tank/media/c"));
        // A position after everything, because the folders were renamed since, starts again.
        Assert.Equal("/tank/media/a", BackupTestPlan.Limit(portions, 150, "/zzz").Portions[0].Paths[0]);
    }

    private static BackupTestPlan Plan(long portion)
    {
        var plan = new BackupTestPlan(portion);
        foreach (var node in Version)
        {
            plan.Add(node);
        }
        plan.PlanFolders();
        foreach (var node in Version)
        {
            plan.AddLoose(node);
        }
        return plan;
    }

    private static ResticNode Folder(string path) => new(path, true, false, 0);

    private static ResticNode File(string path, long size) => new(path, false, true, size);
}
