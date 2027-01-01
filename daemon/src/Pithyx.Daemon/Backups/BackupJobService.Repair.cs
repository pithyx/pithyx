using System.Text.Json;
using Dapper;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Repairing a damaged repository (#458, D431). restic's blocks are named by their content, so a block that is damaged on
/// the target heals in every version as soon as a backup adds it again: the damaged packs go, the index is built again,
/// and a normal backup sends what is missing from the originals on the box. What only older versions had is taken out of
/// them (D445): a single missing block would keep restic from restoring them and from ever freeing space again. The
/// repository's config and key files, which nothing could bring back, are kept on the box.
/// </summary>
public sealed partial class BackupJobService
{
    /// <summary>The most unreadable version files one repair moves away.</summary>
    private const int MaxDamagedVersions = 50;

    /// <summary>How often one repair looks for what versions miss; one call only takes so many paths.</summary>
    private const int MaxLostPasses = 20;

    private async Task<(BackupRunState State, PithyxException? Error)> RepairAsync(JobRow row, ResticReport report, JobContext context)
    {
        var cacheDir = await CacheDirOfAsync(row, context.Cancellation);
        var location = await LocationAsync(row, cacheDir, context.Cancellation);
        // What the box remembers of the repository may be what hides the damage.
        if (cacheDir is not null)
        {
            RemoveResticCache(cacheDir);
        }
        await RestoreRepositoryFilesAsync(row, location, context.Cancellation);
        await RemoveDamagedVersionsAsync(row, location, context.Cancellation);
        Require(row, location, await restic.RepairIndexAsync(location, context.Cancellation));
        var found = new ResticReport();
        await restic.CheckAsync(location, 100, found, context.Cancellation);
        if (found.BrokenPacks.Count > 0)
        {
            LogRepairPacks(row.Id, found.BrokenPacks.Count);
            using var folder = new KeyFolder();
            Require(row, location, await restic.RepairPacksAsync(location, found.BrokenPacks, folder.Path, context.Cancellation));
        }
        BackupRunState state;
        PithyxException? error;
        if (Settings(row).IsEmpty)
        {
            // A backup of another box has no originals here: only what is intact stays.
            error = await RemoveLostAsync(row, location, report, context.Cancellation);
            state = error is null ? BackupRunState.Succeeded : BackupRunState.Warning;
            await SyncVersionsAsync(row, location, null, null, [], context.Cancellation);
        }
        else
        {
            (state, error) = await BackupAsync(row, report, context, repairing: true);
        }
        if (state == BackupRunState.Failed)
        {
            return (state, error);
        }
        // Every pack was read above, and the backup's are new: the structure tells whether a version misses something.
        var after = new ResticReport();
        var check = await restic.CheckAsync(location, 0, after, context.Cancellation);
        if (check.ExitCode == 0)
        {
            await ClearDamageAsync(row.Id);
            LogRepaired(row.Id);
            return (state, error);
        }
        if (BackupTargetAccess.ConnectionFailure(check.StandardError) is { } lost)
        {
            throw lost;
        }
        await using var connection = await connections.OpenAsync(CancellationToken.None);
        await connection.ExecuteAsync(
            "UPDATE backup_jobs SET damage = @damage WHERE id = @Id",
            new { row.Id, damage = JsonSerializer.Serialize(new BackupDamage(time.GetUtcNow(), true), _json) });
        LogResticFailed(row.Id, check.ExitCode, check.StandardError.Length > 4000 ? check.StandardError[..4000] : check.StandardError);
        return (BackupRunState.Warning, new PithyxException(ErrorCodes.BackupRepairIncomplete, new Dictionary<string, object?> { ["reason"] = "damaged", ["count"] = Math.Max(after.CheckErrors, 1) }));
    }

    /// <summary>Throws the error of a call that has to succeed.</summary>
    private void Require(JobRow row, ResticRepository location, CommandResult result)
    {
        if (result.ExitCode != 0)
        {
            LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
            throw ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath)
                ?? new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "exit", ["exitCode"] = result.ExitCode });
        }
    }

    /// <summary>
    /// Puts the config and key files back from the box's copy when the repository does not open: both are written once,
    /// when it is made, and a single flipped bit in one of them locks every version.
    /// </summary>
    private async Task RestoreRepositoryFilesAsync(JobRow row, ResticRepository location, CancellationToken cancellationToken)
    {
        try
        {
            await restic.VerifyAsync(location, cancellationToken);
        }
        catch (PithyxException error) when (error.Code is ErrorCodes.BackupRepositoryDamaged or ErrorCodes.BackupRepositoryWrongKey or ErrorCodes.BackupRepositoryNotFound
            && row.RepositoryFiles is not null)
        {
            var files = JsonSerializer.Deserialize<Dictionary<string, string>>(row.RepositoryFiles) ?? [];
            LogRepositoryFilesRestored(row.Id, string.Join(", ", files.Keys));
            await access.PutFilesAsync(location.Endpoint, location.RemotePath, files.ToDictionary(file => file.Key, file => Convert.FromBase64String(file.Value)), cancellationToken);
            await restic.VerifyAsync(location, cancellationToken);
        }
    }

    /// <summary>
    /// Moves the files of versions restic cannot read out of its way, to <c>damaged-&lt;id&gt;</c> in the repository's
    /// folder: a single one stops every backup. The version is lost either way.
    /// </summary>
    private async Task RemoveDamagedVersionsAsync(JobRow row, ResticRepository location, CancellationToken cancellationToken)
    {
        for (var count = 0; count < MaxDamagedVersions; count++)
        {
            var result = await restic.ListVersionsAsync(location, cancellationToken);
            if (result.ExitCode == 0 && ResticOutput.DamagedSnapshot(result.StandardError) is null)
            {
                return;
            }
            if (ResticOutput.DamagedSnapshot(result.StandardError) is not { } id)
            {
                Require(row, location, result);
                return;
            }
            LogVersionDamaged(row.Id, id);
            if (!await access.MoveVersionAwayAsync(location.Endpoint, location.RemotePath, id, cancellationToken))
            {
                Require(row, location, result);
                return;
            }
        }
    }

    /// <summary>
    /// Takes the files and folders whose data is gone for good out of the versions, so that these can be restored and the
    /// retention can free space again. Lists them in <paramref name="report"/> and returns the run's warning, or null
    /// when nothing was lost.
    /// </summary>
    private async Task<PithyxException?> RemoveLostAsync(JobRow row, ResticRepository location, ResticReport report, CancellationToken cancellationToken)
    {
        var gone = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var pass = 0; pass < MaxLostPasses; pass++)
        {
            var (result, versions) = await restic.FindLostAsync(location, null, cancellationToken);
            // Nothing is taken out on the word of a run that could not read everything. The check afterwards says what is left.
            if (!Done(result) || ResticOutput.ReadFailed(result.StandardError) || versions.Count == 0 || !versions.All(version => seen.Add(version.Snapshot)))
            {
                break;
            }
            foreach (var version in versions)
            {
                if (version.Entries.Any(entry => entry.Path == "/"))
                {
                    LogVersionDamaged(row.Id, version.Snapshot);
                    await access.MoveVersionAwayAsync(location.Endpoint, location.RemotePath, version.Snapshot, cancellationToken);
                    continue;
                }
                // Folders first: restic cannot write a version again while it holds one it cannot read.
                var paths = ResticCommands.Fitting([.. version.Entries.OrderByDescending(entry => entry.Folder).Select(entry => entry.Path)]);
                if (Done(await restic.TakeOutAsync(location, version.Snapshot, paths, cancellationToken)))
                {
                    LogLostRemoved(row.Id, version.Snapshot, paths.Count);
                    gone.UnionWith(paths);
                }
            }
        }
        if (gone.Count == 0)
        {
            return null;
        }
        if (location.CacheDir is { } folder)
        {
            // The names of the versions are read again after the run: a search must not find what is gone.
            BackupNameIndex.Delete(folder);
        }
        var roots = await ShareRootsAsync(cancellationToken);
        report.Warnings += gone.Count;
        report.WarningItems.AddRange(gone
            .Order(StringComparer.Ordinal)
            .Take(report.MaxWarningItems - report.WarningItems.Count)
            .Select(path => new ResticUnreadable(BackupRestorePaths.Name(path, roots), ResticOutput.LostMessage) { Damaged = true }));
        return new PithyxException(ErrorCodes.BackupRepairIncomplete, new Dictionary<string, object?> { ["reason"] = "removed", ["count"] = gone.Count });

        // Whether a call worked. A target that went away ends the repair.
        bool Done(CommandResult result)
        {
            if (result.ExitCode != 0 || ResticOutput.ReadFailed(result.StandardError))
            {
                LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
            }
            if (BackupTargetAccess.ConnectionFailure(result.StandardError) is { } lost)
            {
                throw lost;
            }
            return result.ExitCode == 0;
        }
    }

    /// <summary>Keeps a copy of the repository's config and key files after the first successful run. A backup never fails over it.</summary>
    private async Task KeepRepositoryFilesAsync(JobRow row, ResticRepository location, CancellationToken cancellationToken)
    {
        if (row.RepositoryFiles is not null)
        {
            return;
        }
        var files = await access.GetRepositoryFilesAsync(location.Endpoint, location.RemotePath, cancellationToken);
        if (!files.ContainsKey("config") || files.Count < 2)
        {
            LogRepositoryFilesMissing(row.Id);
            return;
        }
        await using var connection = await connections.OpenAsync(CancellationToken.None);
        await connection.ExecuteAsync(
            "UPDATE backup_jobs SET repository_files = @files WHERE id = @Id",
            new { row.Id, files = JsonSerializer.Serialize(files.ToDictionary(file => file.Key, file => Convert.ToBase64String(file.Value))) });
    }

    /// <summary>Removes restic's cache of the repository, but not the index of names beside it.</summary>
    private void RemoveResticCache(string cacheDir)
    {
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(cacheDir))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogCacheUnavailable(cacheDir, exception.Message);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Repair of backup job {JobId}: {Count} damaged packs")]
    private partial void LogRepairPacks(long jobId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Repair of backup job {JobId}: took {Count} files and folders without data out of version {Snapshot}")]
    private partial void LogLostRemoved(long jobId, string snapshot, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Repair of backup job {JobId}: the repository is intact again")]
    private partial void LogRepaired(long jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The config and key files of backup job {JobId} could not be copied to the box; the next run tries again")]
    private partial void LogRepositoryFilesMissing(long jobId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Repair of backup job {JobId}: put {Files} back from the box's copy")]
    private partial void LogRepositoryFilesRestored(long jobId, string files);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Repair of backup job {JobId}: the file of version {Snapshot} cannot be read and was moved away")]
    private partial void LogVersionDamaged(long jobId, string snapshot);
}
