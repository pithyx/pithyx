using System.Globalization;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files.Search;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Searching a box backup's versions by name (#415, D425). Every run adds its version to a <see cref="BackupNameIndex"/>
/// beside restic's cache, so a search never waits for the target and starts no process.
/// </summary>
public sealed partial class BackupJobService
{
    /// <summary>The longest text a search takes.</summary>
    public const int MaxNameQuery = 200;

    /// <summary>The most hits a search returns.</summary>
    public const int MaxNameHits = 100;

    /// <summary>The files and folders of every version whose names contain every word of <paramref name="query"/>.</summary>
    public async Task<BackupNameResults> SearchNamesAsync(long id, string? query, CancellationToken cancellationToken)
    {
        if (query is null || query.Length > MaxNameQuery)
        {
            throw new PithyxException(ErrorCodes.RequestBodyInvalid);
        }
        JobRow row;
        List<(long Id, string Origin)> origins;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            row = await RowAsync(connection, id, cancellationToken);
            if (row.Kind != VersionedKind)
            {
                throw Unsupported(row.Kind == MirrorKind ? "mirror" : "search");
            }
            origins = [.. await connection.QueryAsync<(long, string)>(new CommandDefinition(
                "SELECT id, origin FROM backup_versions WHERE job_id = @id", new { id }, cancellationToken: cancellationToken))];
        }
        var terms = SearchStore.KeyOf(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var folder = await NamesFolderAsync(row, cancellationToken);
        try
        {
            using var index = folder is null ? null : BackupNameIndex.OpenForReading(folder);
            if (index is null)
            {
                return new BackupNameResults([], origins.Count == 0, false);
            }
            var complete = origins.Select(version => version.Origin).ToHashSet(StringComparer.Ordinal).IsSubsetOf(index.Readable());
            if (terms.Length == 0)
            {
                return new BackupNameResults([], complete, false);
            }
            var (versions, _) = await BrowseVersionsAsync(id, cancellationToken);
            var byOrigin = origins.ToDictionary(version => version.Origin, version => versions.FirstOrDefault(candidate => candidate.Id == version.Id), StringComparer.Ordinal);
            var found = index.Find(terms, MaxNameHits + 1);
            return new BackupNameResults([.. found.Take(MaxNameHits).Select(match => Hit(match, byOrigin)).OfType<BackupNameHit>()], complete, found.Count > MaxNameHits);
        }
        catch (SqliteException error)
        {
            LogNamesFailed(id, error.Message);
            return new BackupNameResults([], false, false);
        }
    }

    /// <summary>A match as the app shows it, or null when the box no longer knows a version that has it.</summary>
    private static BackupNameHit? Hit(IndexedMatch match, Dictionary<string, BrowseVersion?> versions)
    {
        var having = match.Origins.Select(origin => versions.GetValueOrDefault(origin)).OfType<BrowseVersion>().ToList();
        if (having.Count == 0)
        {
            return null;
        }
        var newest = having[0];
        var source = newest.Sources.Where(source => match.Path.StartsWith(source.Path.TrimEnd('/') + "/", StringComparison.Ordinal)).MaxBy(source => source.Path.Length);
        if (source is null)
        {
            return null;
        }
        var gone = match.GoneIn is null ? null : versions.GetValueOrDefault(match.GoneIn);
        return new BackupNameHit(
            source.Name,
            match.Path[(source.Path.TrimEnd('/').Length + 1)..],
            match.Folder ? BackupFileKind.Folder : BackupFileKind.File,
            newest.Id,
            newest.Time,
            having.Count,
            gone?.Time);
    }

    /// <summary>
    /// Brings the names of the job's versions in line with the repository after a run, oldest first: the first version
    /// is read whole, each later one as restic's difference to the one before. A backup never fails over it.
    /// </summary>
    private async Task IndexNamesAsync(JobRow row, ResticRepository location, CancellationToken cancellationToken)
    {
        if (location.CacheDir is not { } folder)
        {
            return;
        }
        try
        {
            List<VersionRow> rows;
            Dictionary<long, string> origins;
            await using (var connection = await connections.OpenAsync(cancellationToken))
            {
                rows = [.. await connection.QueryAsync<VersionRow>(SelectVersion + " WHERE job_id = @Id ORDER BY time, id", new { row.Id })];
                origins = (await connection.QueryAsync<(long Id, string Origin)>("SELECT id, origin FROM backup_versions WHERE job_id = @Id", new { row.Id })).ToDictionary(version => version.Id, version => version.Origin);
            }
            using var index = BackupNameIndex.Open(folder);
            foreach (var version in rows.Skip(index.Keep([.. rows.Select(version => origins[version.Id])])))
            {
                var before = index.Newest() is { } newest ? rows.FirstOrDefault(candidate => origins[candidate.Id] == newest)?.Snapshot : null;
                IReadOnlyList<string> roots = version.Paths is null ? [] : JsonSerializer.Deserialize<List<string>>(version.Paths) ?? [];
                if (before is not null && await AddNamesAsync(index, origins[version.Id], roots, location, before, version.Snapshot, cancellationToken))
                {
                    continue;
                }
                if (!await AddNamesAsync(index, origins[version.Id], roots, location, null, version.Snapshot, cancellationToken))
                {
                    index.Skip(origins[version.Id]);
                }
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException or PithyxException or TimeoutException or JsonException)
        {
            LogNamesFailed(row.Id, exception.Message);
        }
    }

    /// <summary>
    /// Adds one version, from its difference to <paramref name="before"/> or, when that is null, from all its names.
    /// False when restic could not tell, or when an entry turned from a file into a folder or back: restic then leaves
    /// out what the folder held. Throws when the target cannot be reached, so the next run goes on from here.
    /// </summary>
    private async Task<bool> AddNamesAsync(BackupNameIndex index, string origin, IReadOnlyList<string> roots, ResticRepository location, string? before, string snapshot, CancellationToken cancellationToken)
    {
        using var adding = index.Add(origin, roots, complete: before is null);
        var retyped = false;
        SqliteException? failed = null;
        void Read(string line)
        {
            // The runner calls this while it reads restic's output, where an exception would be lost.
            if (failed is not null || ResticVersions.Name(line) is not { } entry)
            {
                return;
            }
            try
            {
                switch (entry.Change)
                {
                    case BackupChangeKind.Removed:
                        adding.Lacks(entry.Path);
                        break;
                    case BackupChangeKind.Added:
                        adding.Has(entry.Path, entry.Folder);
                        break;
                    default:
                        retyped |= entry.Retyped;
                        break;
                }
            }
            catch (SqliteException error)
            {
                failed = error;
            }
        }
        var result = before is null
            ? await restic.ListNamesAsync(location, snapshot, Read, cancellationToken)
            : await restic.DiffNamesAsync(location, before, snapshot, Read, cancellationToken);
        if (failed is not null)
        {
            throw failed;
        }
        if (result.ExitCode != 0)
        {
            if (ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath) is { } failure && failure.Code.StartsWith("backup.target.", StringComparison.Ordinal))
            {
                throw failure;
            }
            return false;
        }
        if (retyped)
        {
            return false;
        }
        adding.Commit();
        return true;
    }

    /// <summary>The folder of the job's index as the box last read its pools, so a search starts no process; null while the pool is away.</summary>
    private async Task<string?> NamesFolderAsync(JobRow row, CancellationToken cancellationToken)
    {
        var roots = await shares.ListIndexRootsAsync(cancellationToken);
        var dataset = Settings(row).Sources.Select(source => roots.FirstOrDefault(root => root.Id == source.ShareId)?.Dataset).FirstOrDefault(dataset => dataset is not null);
        return dataset is not null && pools.Current.Datasets.FirstOrDefault(candidate => candidate.Name == dataset.Split('/')[0] + "/pithyx/backup-cache") is { Mounted: true, MountPoint: { } mount }
            ? Path.Combine(mount, row.Id.ToString(CultureInfo.InvariantCulture))
            : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The names in the versions of backup job {JobId} could not be read or searched: {Reason}")]
    private partial void LogNamesFailed(long jobId, string reason);
}
