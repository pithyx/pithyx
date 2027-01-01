using Pithyx.Daemon.Apps;
using Pithyx.Daemon.Apps.Manifest;

namespace Pithyx.Daemon.Tests.Apps;

public sealed class CoreAppsTests
{
    [Fact]
    public void EveryCoreAppHasAnIdOfD302InTheReservedNamespace()
    {
        Assert.All(CoreApps.All, id =>
        {
            Assert.True(AppId.IsValid(id), id);
            Assert.True(AppId.IsReserved(id), id);
        });
        Assert.Equal(CoreApps.All.Count, CoreApps.All.Distinct(StringComparer.Ordinal).Count());
        Assert.Subset(CoreApps.All.ToHashSet(), CoreApps.Granted.Concat(CoreApps.Admin).ToHashSet());
    }

    [Fact]
    public void TheShortIdsOfBeforeTheRenameNameTheSameApps()
    {
        Assert.Equal(CoreApps.Files, CoreApps.LegacyIds["files"]);
        Assert.Equal(CoreApps.Logs, CoreApps.LegacyIds["logs"]);
        Assert.False(CoreApps.LegacyIds.ContainsKey("demo"));
        // Every core app but Personal settings, Backup and Containers had a short id, and so did Storage, a group of Settings since D402.
        Assert.Equal(CoreApps.All.Count - 3 + 1, CoreApps.LegacyIds.Count);
        Assert.Equal(CoreApps.Storage, CoreApps.LegacyIds["storage"]);
        Assert.DoesNotContain(CoreApps.Storage, CoreApps.All);
        Assert.False(CoreApps.LegacyIds.ContainsKey("disks"));
        // Those three came after the rename and never had a short id.
        Assert.False(CoreApps.LegacyIds.ContainsKey("preferences"));
        Assert.Null(CoreApps.LegacyIdOf(CoreApps.Preferences));
        Assert.Null(CoreApps.LegacyIdOf(CoreApps.Backup));
        Assert.Null(CoreApps.LegacyIdOf(CoreApps.Containers));
    }
}
