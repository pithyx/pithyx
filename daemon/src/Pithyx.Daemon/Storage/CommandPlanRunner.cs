using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;
using Pithyx.Daemon.Storage.Zfs;

namespace Pithyx.Daemon.Storage;

/// <summary>
/// Runs a <see cref="CommandPlan"/> exactly as it was shown. Before every command it reads the disks again, probes the
/// ones the plan touches and asks <see cref="DiskGuard"/> once more: a disk that changed or is no longer allowed stops
/// the plan before anything is written to it. A destroy or export stops before it runs when its pool is suspended or lost a
/// vdev in the meantime. Steps of an import are checked with the import rule, after the pools were
/// read again. When the plan ends, the pools are read again, so an imported or exported pool shows at once.
/// </summary>
public sealed class CommandPlanRunner(ICommandRunner commands, SystemStateService state, StorageFacts facts, TimeProvider time, FolderWatches? watches = null, Apps.AppsShare? appsShare = null, Files.Search.SearchIndex? search = null, FileServices.SftpViews? views = null, Containers.ProjectSupervisor? projects = null)
{
    /// <param name="plan">The plan as shown.</param>
    /// <param name="progress">Called before each step with its index and the step count.</param>
    /// <param name="cancellationToken">Stops before the next command; a running command is not interrupted.</param>
    public async Task RunAsync(CommandPlan plan, Action<int, int>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        try
        {
            if (plan.Within is { } within)
            {
                await within(token => RunStepsAsync(plan, progress, token), cancellationToken);
            }
            else
            {
                await RunStepsAsync(plan, progress, cancellationToken);
            }
        }
        catch
        {
            // A plan that stopped halfway may still have changed pools; the page shows what is there now.
            await state.RefreshPoolsAsync(CancellationToken.None);
            throw;
        }
    }

    private async Task RunStepsAsync(CommandPlan plan, Action<int, int>? progress, CancellationToken cancellationToken)
    {
        // First, so nothing a container still holds keeps the others from letting go.
        await using var projectHold = plan.Releases is { Count: > 0 } && projects is not null ? await projects.HoldBelowAsync(plan.Releases, cancellationToken) : null;
        using var appFolders = plan.Releases is { Count: > 0 } && appsShare is not null ? await appsShare.ReleaseBelowAsync(plan.Releases, cancellationToken) : null;
        await using var viewHold = plan.Releases is { Count: > 0 } && views is not null ? await views.HoldBelowAsync(plan.Releases, cancellationToken) : null;
        using var searchHold = plan.Releases is { Count: > 0 } ? search?.Hold(plan.Releases) : null;
        if (plan.Releases is { Count: > 0 } releases)
        {
            watches?.ReleaseBelow(releases);
        }
        var touched = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < plan.Steps.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = plan.Steps[index];
            if (time.GetUtcNow() > plan.ExpiresAt)
            {
                throw new PithyxException(ErrorCodes.StoragePlanExpired);
            }
            progress?.Invoke(index, plan.Steps.Count);
            if (step.Rule == GuardRule.Import)
            {
                // Which pool a disk belongs to decides the import rule, so the pools must be current, not as of the last event.
                await state.RefreshPoolsAsync(cancellationToken);
            }
            await state.RefreshDisksAsync(step.DiskIds, cancellationToken);
            CheckDisks(plan, step, touched);
            if (step.ReachablePool is { } pool)
            {
                state.RequireReachable(pool);
            }

            var mounted = Unmounts(step.Command) ? MountedDatasets(step.Command.Arguments[^1]) : [];
            var result = await RunStepAsync(step.Command, cancellationToken);
            for (var retry = 0; retry < BusyRetries && PoolIsBusy(step.Command, result); retry++)
            {
                // Any zfs or zpool call holds the pool while it runs, also the daemon's own reads after a state change
                // (a snapshot listing right after the import step's refresh), so ZFS refuses to export for a moment.
                await Task.Delay(BusyRetryDelay, time, cancellationToken);
                result = await RunStepAsync(step.Command, cancellationToken);
            }
            if (result.ExitCode != 0 && ImportPlans.AsksForForce(step.Command, result))
            {
                // ZFS found the pool in use by another system after all; only a new plan with the typed name may force it.
                throw new PithyxException(ErrorCodes.StorageImportForceRequired);
            }
            if (result.ExitCode != 0)
            {
                await MountAgainAsync(mounted);
                throw StorageCommandError.Of(step.Command.FileName, result);
            }
            touched.UnionWith(step.DiskIds);
        }
        // The state is read again first, so bookkeeping sees what the commands changed.
        await state.RefreshPoolsAsync(cancellationToken);
        if (plan.AfterRun is { } afterRun)
        {
            await afterRun(cancellationToken);
        }
    }

    /// <summary>How often an export or destroy is tried again while ZFS calls the pool busy, and how long it waits in between.</summary>
    internal const int BusyRetries = 5;

    internal static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(1);

    internal static bool PoolIsBusy(CommandRequest command, CommandResult result) =>
        result.ExitCode != 0
        && command.FileName == "zpool"
        && command.Arguments is ["export" or "destroy", ..]
        && result.StandardError.Contains("pool is busy", StringComparison.Ordinal);

    private static bool Unmounts(CommandRequest command) => command.FileName == "zpool" && command.Arguments is ["export" or "destroy", ..];

    private List<string> MountedDatasets(string pool) =>
        [.. facts.Current().Mounts
            .Where(mount => mount.FileSystem == "zfs" && (mount.Source == pool || mount.Source.StartsWith(pool + "/", StringComparison.Ordinal)) && !mount.Source.Contains('@', StringComparison.Ordinal))
            .Select(mount => mount.Source)
            .Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// ZFS unmounts a pool's datasets one after the other and stops at the first that is in use, without mounting the
    /// earlier ones again: the pool would stay in use with folders missing (#500). A mount that fails is in the log.
    /// </summary>
    private async Task MountAgainAsync(List<string> mounted)
    {
        if (mounted.Count == 0)
        {
            return;
        }
        var still = facts.Current().Mounts.Select(mount => mount.Source).ToHashSet(StringComparer.Ordinal);
        foreach (var dataset in mounted.Where(dataset => !still.Contains(dataset)))
        {
            await RunStepAsync(EncryptionCommands.Mount(dataset), CancellationToken.None);
        }
    }

    /// <summary>
    /// A command that waits in the kernel, like a <c>zpool destroy</c> on a pool whose disks stopped answering, cannot be
    /// killed; the plan ends with a code that says what to do instead of an unexpected error.
    /// </summary>
    private async Task<CommandResult> RunStepAsync(CommandRequest command, CancellationToken cancellationToken)
    {
        try
        {
            return await commands.RunAsync(command, cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new PithyxException(
                ErrorCodes.StorageCommandTimedOut,
                new Dictionary<string, object?>
                {
                    ["command"] = string.Join(' ', command.Arguments.Take(1).Prepend(command.FileName)),
                    ["minutes"] = (int)Math.Ceiling((command.Timeout ?? ProcessCommandRunner.DefaultTimeout).TotalMinutes),
                });
        }
    }

    /// <summary>
    /// A disk must still be the one the user saw: the same serial and size always, and until the plan first writes to it
    /// also the same partitions and signatures. Its guard verdict must be Allowed with the plan's confirmations.
    /// </summary>
    private void CheckDisks(CommandPlan plan, PlanStep step, HashSet<string> touched)
    {
        var current = facts.Current();
        var verdicts = (step.Rule == GuardRule.Import ? DiskGuard.EvaluateImport(current, step.ImportingPool) : DiskGuard.Evaluate(current, plan.Confirmations))
            .ToDictionary(verdict => verdict.DiskId, StringComparer.Ordinal);
        foreach (var diskId in step.DiskIds)
        {
            var planned = plan.Disks.Single(disk => disk.DiskId == diskId);
            var disk = current.Disks.FirstOrDefault(candidate => candidate.Disk.Id == diskId);
            var sameDisk = disk is not null && disk.Disk.Serial == planned.Serial && disk.Disk.SizeBytes == planned.SizeBytes;
            if (!sameDisk || (!touched.Contains(diskId) && DiskGuard.Fingerprint(disk!, step.Rule) != planned.Fingerprint))
            {
                throw new PithyxException(ErrorCodes.StoragePlanStale, new Dictionary<string, object?> { ["disk"] = diskId });
            }
            if (verdicts[diskId] is { Decision: not GuardDecision.Allowed } refused)
            {
                throw new PithyxException(ErrorCodes.StorageDiskRefused, new Dictionary<string, object?> { ["disk"] = diskId, ["reason"] = refused.Reason });
            }
        }
    }
}
