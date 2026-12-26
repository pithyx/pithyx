using Pithyx.Daemon.Backups;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Tests.Backups;

/// <summary>When a failed backup is tried again, what counts as missed and which failure is news (#477, D438).</summary>
public sealed class BackupRetriesTests
{
    private const string Nightly = "0 2 * * *";
    private static readonly DateTimeOffset Night = new(2026, 12, 25, 2, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, 15)]
    [InlineData(2, 30)]
    [InlineData(4, 120)]
    [InlineData(5, 240)]
    [InlineData(9, 240)]
    public void ThePausesGrowUpToFourHours(int tries, int minutes)
    {
        var runs = Enumerable.Range(0, tries).Select(index => Unreachable(Night.AddHours(-index)));

        Assert.Equal(Night.AddMinutes(1 + minutes), BackupRetries.Next(runs));
    }

    [Fact]
    public void ASuccessStartsThePausesAgain()
    {
        BackupPastRun[] runs = [Unreachable(Night), Run(BackupRunState.Succeeded, null, Night.AddHours(-1)), Unreachable(Night.AddHours(-2))];

        Assert.Equal(Night.AddMinutes(16), BackupRetries.Next(runs));
        Assert.Null(BackupRetries.Next(runs[1..]));
        Assert.Null(BackupRetries.Next([]));
    }

    [Theory]
    [InlineData(BackupRunState.Interrupted, null, true)]
    [InlineData(BackupRunState.Failed, ErrorCodes.BackupSourceUnavailable, true)]
    [InlineData(BackupRunState.Failed, ErrorCodes.BackupRepositoryLocked, true)]
    [InlineData(BackupRunState.Failed, ErrorCodes.BackupTargetPasswordRefused, false)]
    [InlineData(BackupRunState.Failed, ErrorCodes.BackupTargetNotWritable, false)]
    [InlineData(BackupRunState.Failed, ErrorCodes.BackupTargetHostKeyChanged, false)]
    [InlineData(BackupRunState.Cancelled, null, false)]
    [InlineData(BackupRunState.Running, null, false)]
    public void OnlyWhatMayPassByItselfIsTriedAgain(BackupRunState state, string? code, bool again)
    {
        Assert.Equal(again, BackupRetries.Next([Run(state, code, Night)]) is not null);
        Assert.Null(BackupRetries.Next([Run(state, code, Night) with { Trigger = BackupRunTrigger.Manual }]));
    }

    [Fact]
    public void ATimeOfTheScheduleSinceTheLastStartIsMissed()
    {
        Assert.False(BackupRetries.Missed(Nightly, Night.AddSeconds(1), Night.AddHours(23), TimeZoneInfo.Utc));
        Assert.True(BackupRetries.Missed(Nightly, Night.AddSeconds(1), Night.AddHours(24), TimeZoneInfo.Utc));
    }

    [Fact]
    public void AdministratorsHearOfAFailureOncePerScheduledTime()
    {
        var first = Unreachable(Night);
        var again = Unreachable(Night.AddMinutes(16));

        Assert.False(BackupRetries.Known(Nightly, first, null, TimeZoneInfo.Utc));
        Assert.True(BackupRetries.Known(Nightly, again, first, TimeZoneInfo.Utc));
        Assert.False(BackupRetries.Known(Nightly, Unreachable(Night.AddDays(1)), again, TimeZoneInfo.Utc));
        Assert.False(BackupRetries.Known(Nightly, Run(BackupRunState.Failed, ErrorCodes.BackupTargetPasswordRefused, again.StartedAt), first, TimeZoneInfo.Utc));
        Assert.False(BackupRetries.Known(Nightly, again, Run(BackupRunState.Interrupted, null, Night), TimeZoneInfo.Utc));
        Assert.False(BackupRetries.Known(Nightly, again with { Trigger = BackupRunTrigger.Manual }, first, TimeZoneInfo.Utc));
    }

    private static BackupPastRun Unreachable(DateTimeOffset at) => Run(BackupRunState.Failed, ErrorCodes.BackupTargetUnreachable, at);

    private static BackupPastRun Run(BackupRunState state, string? code, DateTimeOffset at) =>
        new(BackupRunTrigger.Schedule, state, code, at, state == BackupRunState.Running ? null : at.AddMinutes(1));
}
