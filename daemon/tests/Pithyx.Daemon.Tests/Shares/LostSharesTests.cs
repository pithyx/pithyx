using Pithyx.Daemon.Shares;
using Pithyx.Daemon.Storage;

namespace Pithyx.Daemon.Tests.Shares;

public sealed class LostSharesTests
{
    private const string Media = "tank/pithyx/shares/media";

    private static Pool Pool(string state = "ONLINE", bool readOnly = false) => new("tank", "1", state, 100, 10, 90, 10, 0, readOnly, 0, null, []);

    private static Dataset Dataset(string name, string mountPoint, string? keyStatus = null) =>
        new(name, "tank", "filesystem", 1, 1, 1, mountPoint, false, "off", keyStatus, null, null, null, "lz4", 131072, null, null, 0);

    private static PoolList Pools(Pool pool, params Dataset[] datasets) =>
        new([pool], [Dataset("tank/pithyx/shares", "/tank"), Dataset("tank/pithyx/homes", "/tank/homes"), .. datasets]);

    [Fact]
    public void ANewPoolOfTheSameNameTakesTheFolderAgain()
    {
        Assert.True(LostShares.CanMake(Media, "/tank/media", Pools(Pool())));
        Assert.True(LostShares.CanMake("tank/pithyx/homes/anna", "/tank/homes/anna", Pools(Pool("DEGRADED"))));
    }

    [Fact]
    public void ADatasetThatIsThereIsNeverMadeAgain() =>
        Assert.False(LostShares.CanMake(Media, "/tank/media", Pools(Pool(), Dataset(Media, "/tank/media"))));

    [Fact]
    public void NothingIsMadeOnAPoolThatCannotTakeIt()
    {
        Assert.False(LostShares.CanMake("gone/pithyx/shares/media", "/gone/media", Pools(Pool())));
        Assert.False(LostShares.CanMake(Media, "/tank/media", Pools(Pool("SUSPENDED"))));
        Assert.False(LostShares.CanMake(Media, "/tank/media", Pools(Pool(readOnly: true))));
        Assert.False(LostShares.CanMake(Media, "/tank/media", new PoolList([Pool()], [])));
        Assert.False(LostShares.CanMake(Media, "/tank/media", new PoolList([Pool()], [Dataset("tank/pithyx/shares", "/tank", "unavailable")])));
    }

    [Fact]
    public void NothingIsMadeWhereItWouldMountElsewhereOrIsNoSharedFolder()
    {
        Assert.False(LostShares.CanMake(Media, "/elsewhere/media", Pools(Pool())));
        Assert.False(LostShares.CanMake("tank/pithyx/apps", "/tank/apps", Pools(Pool())));
    }
}
