using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>A run of a job as the scheduler reads it.</summary>
public sealed record BackupPastRun(BackupRunTrigger Trigger, BackupRunState State, string? ErrorCode, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

/// <summary>An enabled job for the scheduler.</summary>
/// <param name="Id">The job.</param>
/// <param name="Cron">Its schedule per kind of run; a kind without a schedule is missing.</param>
/// <param name="Since">Per kind, when it last started or, later than that, when the job was changed.</param>
/// <param name="RetryAt">When the failed backup is tried again; null when it is not.</param>
public sealed record BackupSchedule(long Id, IReadOnlyDictionary<BackupRunKind, string> Cron, IReadOnlyDictionary<BackupRunKind, DateTimeOffset> Since, DateTimeOffset? RetryAt);

/// <summary>When a backup runs outside its schedule (#477, D438), pure: what the box missed, and what failed for a reason that may pass.</summary>
public static class BackupRetries
{
    /// <summary>How long after the box started a missed run waits, until pools are unlocked and the network is there.</summary>
    public static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(10);

    /// <summary>The pauses after the first, second and every further failed try; the last one stays.</summary>
    private static readonly TimeSpan[] _pauses = [TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(2), TimeSpan.FromHours(4)];

    /// <summary>Whether the next try may succeed without anybody doing something about the backup.</summary>
    public static bool MayPass(BackupRunState state, string? errorCode) => state switch
    {
        BackupRunState.Interrupted => true,
        BackupRunState.Failed => errorCode is ErrorCodes.BackupTargetUnreachable or ErrorCodes.BackupRepositoryLocked
            or ErrorCodes.BackupSourceUnavailable or ErrorCodes.BackupDestinationUnavailable,
        _ => false,
    };

    /// <summary>
    /// When a scheduled backup is tried again; null when its last run was no failure that may pass, or an administrator
    /// started it.
    /// </summary>
    /// <param name="newestFirst">The job's backup runs.</param>
    public static DateTimeOffset? Next(IEnumerable<BackupPastRun> newestFirst)
    {
        ArgumentNullException.ThrowIfNull(newestFirst);
        var failed = newestFirst.TakeWhile(run => run.Trigger == BackupRunTrigger.Schedule && MayPass(run.State, run.ErrorCode)).ToList();
        return failed is [{ FinishedAt: { } finished }, ..] ? finished + _pauses[Math.Min(failed.Count, _pauses.Length) - 1] : null;
    }

    /// <summary>Whether a time of the schedule after <paramref name="since"/> passed.</summary>
    public static bool Missed(string cron, DateTimeOffset since, DateTimeOffset now, TimeZoneInfo zone) =>
        CronSchedule.Parse(cron).Next(since, zone) <= now;

    /// <summary>
    /// Whether the administrators know already: the run before failed at the same scheduled time, and this one was only
    /// another try.
    /// </summary>
    public static bool Known(string cron, BackupPastRun run, BackupPastRun? before, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(run);
        return run is { Trigger: BackupRunTrigger.Schedule, State: BackupRunState.Failed } && MayPass(run.State, run.ErrorCode)
            && before is { Trigger: BackupRunTrigger.Schedule, State: BackupRunState.Failed } && MayPass(before.State, before.ErrorCode)
            && !Missed(cron, before.StartedAt, run.StartedAt, zone);
    }
}
