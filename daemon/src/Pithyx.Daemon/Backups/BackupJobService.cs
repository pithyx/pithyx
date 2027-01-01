using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;
using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Audit;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Commands;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Notifications;
using Pithyx.Daemon.Shares;
using Pithyx.Daemon.Storage;
using Pithyx.Daemon.Storage.Snapshots;
using Pithyx.Daemon.Users;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Versioned backup jobs (#394, D415): folders of shared folders and homes and the data of apps
/// (<see cref="BackupApps"/>), backed up with restic over SFTP into a repository of the job's own on a target. A run takes a ZFS snapshot of every source dataset, mounts each over its
/// live folder in a private mount namespace, so restic stores the live paths with owners, modes, ACLs and times, and
/// drops the snapshots afterwards; a successful run applies the retention. Runs and checks are box jobs on the job
/// board in a slot of their own, one at a time per job, and report their outcome as events of their own.
/// </summary>
public sealed partial class BackupJobService(
    SqliteConnectionFactory connections,
    BackupTargetService targets,
    BackupTargetAccess access,
    BackupRestic restic,
    BackupBrowser browser,
    ShareService shares,
    LostShares lost,
    BackupApps apps,
    ProjectSupervisor projects,
    PoolInventory pools,
    ICommandRunner commands,
    JobService jobs,
    NotificationService notifications,
    AuditLog audit,
    AccountOptions accounts,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<BackupJobService> logger)
{
    public const string RunKind = "backup.run";
    public const string CheckKind = "backup.check";
    public const string TestKind = "backup.test";
    public const string RepairKind = "backup.repair";

    public const string JobCreated = "backup.job.created";
    public const string JobDeleted = "backup.job.deleted";

    public const string RunFailedCode = "backup.alert.runFailed";
    public const string RunWarningCode = "backup.alert.runWarning";
    public const string CheckFailedCode = "backup.alert.checkFailed";
    public const string TestFailedCode = "backup.alert.testFailed";
    public const string OverdueCode = "backup.alert.overdue";
    public const string HostKeyChangedCode = "backup.alert.hostKeyChanged";

    /// <summary>Runs kept per job; older ones are deleted.</summary>
    public const int KeptRuns = 500;

    /// <summary>The most runs one page of the history returns.</summary>
    public const int MaxHistory = 2000;

    private const string SelectJob =
        """
        SELECT id AS Id, name AS Name, target_id AS TargetId, repository AS Repository, repository_key AS RepositoryKey,
            sources AS Sources, excludes AS Excludes, schedule AS Schedule, enabled AS Enabled,
            keep_last AS KeepLast, keep_hourly AS KeepHourly, keep_daily AS KeepDaily, keep_weekly AS KeepWeekly,
            keep_monthly AS KeepMonthly, keep_yearly AS KeepYearly, check_schedule AS CheckSchedule,
            check_read_percent AS CheckReadPercent, upload_limit_kib AS UploadLimitKib, download_limit_kib AS DownloadLimitKib,
            overdue_hours AS OverdueHours, overdue_notified_at AS OverdueNotifiedAt, created_at AS CreatedAt,
            kind AS Kind, destination_share_id AS DestinationShareId, destination_folder AS DestinationFolder,
            destination_dataset AS DestinationDataset, remote_paths AS RemotePaths, delete_removed AS DeleteRemoved, pull_owners AS PullOwners,
            test_schedule AS TestSchedule, test_limit_gib AS TestLimitGib, test_position AS TestPosition, damage AS Damage,
            repository_files AS RepositoryFiles, apps AS Apps
        FROM backup_jobs
        """;

    private const string SelectRun =
        """
        SELECT id AS Id, job_id AS JobId, kind AS Kind, trigger AS Trigger, board_job_id AS BoardJobId, state AS State,
            started_at AS StartedAt, finished_at AS FinishedAt, files AS Files, bytes AS Bytes, added_bytes AS AddedBytes,
            repository_bytes AS RepositoryBytes, snapshot AS Snapshot, warnings AS Warnings, error_code AS ErrorCode, error_params AS ErrorParams,
            unreadable AS Unreadable, compared AS Compared, left_out AS LeftOut
        FROM backup_runs
        """;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>Jobs with a run or check going on, by job id.</summary>
    private readonly ConcurrentDictionary<long, byte> _active = new();

    /// <summary>Snapshots runs hold now, so two runs never take the same name and a run never drops another's.</summary>
    private readonly HashSet<string> _snapshotsInUse = new(StringComparer.Ordinal);

    /// <summary>Raised when a job was added, changed or deleted or a run ended, for the scheduler.</summary>
    public event Action? Changed;

    public async Task<BackupJobList> ListAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<JobRow>(new CommandDefinition(SelectJob + " ORDER BY name COLLATE NOCASE", cancellationToken: cancellationToken));
        var result = new List<BackupJob>();
        foreach (var row in rows)
        {
            result.Add(await ViewAsync(connection, row, cancellationToken));
        }
        return new BackupJobList(result);
    }

    public async Task<BackupJob> GetAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return await ViewAsync(connection, await RowAsync(connection, id, cancellationToken), cancellationToken);
    }

    /// <summary>The backups on a target, of this box or another, for opening one with its key.</summary>
    public async Task<BackupRepositoryList> RepositoriesAsync(long targetId, CancellationToken cancellationToken)
    {
        var (endpoint, path) = await targets.EndpointAsync(targetId, cancellationToken);
        IReadOnlyList<(string Path, int Versions)> found;
        try
        {
            found = await access.FindRepositoriesAsync(endpoint, path, cancellationToken);
        }
        catch (PithyxException error) when (error.Code.StartsWith("backup.target.", StringComparison.Ordinal))
        {
            await NoteConnectionFailureAsync(targetId, error, CancellationToken.None);
            throw;
        }
        await using var connection = await connections.OpenAsync(cancellationToken);
        var used = (await connection.QueryAsync<(string Repository, long Id)>(new CommandDefinition(
            "SELECT repository, id FROM backup_jobs WHERE target_id = @targetId AND kind = 'versioned'", new { targetId }, cancellationToken: cancellationToken)))
            .ToDictionary(job => job.Repository, job => job.Id, StringComparer.Ordinal);
        return new BackupRepositoryList([.. found.Where(entry => entry.Path.Length > 0).Select(entry =>
            new BackupRepositoryFound(entry.Path, entry.Versions, used.TryGetValue(entry.Path, out var job) ? job : null))]);
    }

    /// <summary>Every shared folder and home, and whether a job can back it up, and every installed app.</summary>
    public async Task<BackupSourceList> SourcesAsync(CancellationToken cancellationToken)
    {
        var roots = (await shares.ListIndexRootsAsync(cancellationToken)).ToDictionary(root => root.Id);
        var paths = await shares.ListPathsAsync(cancellationToken);
        var result = paths
            .Where(share => roots.ContainsKey(share.Id))
            .Select(share =>
            {
                var root = roots[share.Id];
                var dataset = pools.Current.Datasets.FirstOrDefault(dataset => dataset.Name == root.Dataset);
                var below = pools.Current.Datasets.Where(dataset => dataset.Mounted && root.Dataset is not null
                    && dataset.Name.StartsWith(root.Dataset + "/", StringComparison.Ordinal)
                    && dataset.MountPoint?.StartsWith(root.Path.TrimEnd('/') + "/", StringComparison.Ordinal) == true);
                return new BackupSourceOption(share.Id, DisplayName(share.Name), share.Name.StartsWith(Homes.RowPrefix, StringComparison.Ordinal), root.Dataset is not null, root.Available,
                    dataset?.ReferencedBytes + below.Sum(dataset => dataset.ReferencedBytes));
            })
            .OrderBy(source => source.Home)
            .ThenBy(source => source.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new BackupSourceList(result, apps.Options());
    }

    /// <summary>
    /// Saves a new job after its repository was made with a new key, or after the existing repository opened with the
    /// given key. The new key is returned only now.
    /// </summary>
    public async Task<BackupJobCreated> CreateAsync(ClaimsPrincipal caller, BackupJobCreateRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = BackupJobRules.Check(request.Settings, opened: request.ExistingKey is not null);
        var repository = BackupJobRules.CheckRepository(request.Repository);
        var existingKey = request.ExistingKey is null ? null : BackupJobRules.CheckKey(request.ExistingKey);
        await CheckSourcesExistAsync(settings.Sources, cancellationToken);
        CheckAppsExist(settings.Apps, []);
        var (endpoint, targetPath) = await targets.EndpointAsync(request.TargetId, cancellationToken);
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            await EnsureNameFreeAsync(connection, settings.Name, null, cancellationToken);
            var taken = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT COUNT(*) FROM backup_jobs WHERE target_id = @targetId AND repository = @repository",
                new { targetId = request.TargetId, repository },
                cancellationToken: cancellationToken));
            if (taken > 0)
            {
                throw new PithyxException(ErrorCodes.BackupRepositoryExists, new Dictionary<string, object?> { ["path"] = BackupJobRules.RemotePath(targetPath, repository) });
            }
        }
        var key = existingKey ?? Secrets.NewToken(32);
        var location = new ResticRepository(endpoint, BackupJobRules.RemotePath(targetPath, repository), key);
        try
        {
            if (existingKey is null)
            {
                await restic.InitAsync(location, cancellationToken);
            }
            else
            {
                await restic.VerifyAsync(location, cancellationToken);
            }
        }
        catch (TimeoutException)
        {
            throw new PithyxException(ErrorCodes.BackupTargetUnreachable, new Dictionary<string, object?> { ["reason"] = "timeout" });
        }
        catch (PithyxException error) when (error.Code.StartsWith("backup.target.", StringComparison.Ordinal))
        {
            await NoteConnectionFailureAsync(request.TargetId, error, CancellationToken.None);
            throw;
        }

        var now = SessionService.Format(time.GetUtcNow());
        long id;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            try
            {
                id = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                    """
                    INSERT INTO backup_jobs (name, kind, target_id, repository, repository_key, sources, excludes, schedule, enabled,
                        keep_last, keep_hourly, keep_daily, keep_weekly, keep_monthly, keep_yearly, check_schedule, check_read_percent,
                        upload_limit_kib, download_limit_kib, overdue_hours, created_at, updated_at, test_schedule, test_limit_gib, apps)
                    VALUES (@Name, 'versioned', @targetId, @repository, @key, @sources, @excludes, @Schedule, @Enabled,
                        @keepLast, @keepHourly, @keepDaily, @keepWeekly, @keepMonthly, @keepYearly, @CheckSchedule, @CheckReadPercent,
                        @UploadLimitKib, @DownloadLimitKib, @OverdueHours, @now, @now, @TestSchedule, @TestLimitGib, @apps)
                    RETURNING id
                    """,
                    Parameters(settings, new { targetId = request.TargetId, repository, key, now }),
                    cancellationToken: cancellationToken));
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw NameTaken(settings.Name);
            }
        }
        await audit.RecordAsync(caller, JobCreated, settings.Name, new Dictionary<string, string>
        {
            ["target"] = request.TargetId.ToString(CultureInfo.InvariantCulture),
            ["repository"] = repository,
            ["connected"] = existingKey is null ? "false" : "true",
        }, cancellationToken);
        LogCreated(id, repository, existingKey is not null);
        if (existingKey is not null)
        {
            // Its versions show at once; a run would only bring them later.
            await SyncVersionsAsync(await JobRowAsync(id), location, null, null, [], cancellationToken);
        }
        Changed?.Invoke();
        return new BackupJobCreated(await GetAsync(id, cancellationToken), existingKey is null ? key : null);
    }

    /// <summary>Changes what a job backs up and when; its target, repository and key stay.</summary>
    public async Task<BackupJob> UpdateAsync(long id, BackupJobSettings request, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await RowAsync(connection, id, cancellationToken);
        if (row.Kind != VersionedKind)
        {
            throw Unsupported("edit");
        }
        var before = Settings(row);
        var settings = BackupJobRules.Check(request, opened: before.IsEmpty);
        await CheckSourcesExistAsync(settings.Sources, cancellationToken);
        CheckAppsExist(settings.Apps, before.Apps);
        await EnsureNameFreeAsync(connection, settings.Name, id, cancellationToken);
        try
        {
            await connection.ExecuteAsync(new CommandDefinition(
                """
                UPDATE backup_jobs SET name = @Name, sources = @sources, excludes = @excludes, schedule = @Schedule, enabled = @Enabled,
                    keep_last = @keepLast, keep_hourly = @keepHourly, keep_daily = @keepDaily, keep_weekly = @keepWeekly,
                    keep_monthly = @keepMonthly, keep_yearly = @keepYearly, check_schedule = @CheckSchedule,
                    check_read_percent = @CheckReadPercent, upload_limit_kib = @UploadLimitKib, download_limit_kib = @DownloadLimitKib,
                    overdue_hours = @OverdueHours, test_schedule = @TestSchedule, test_limit_gib = @TestLimitGib, apps = @apps, updated_at = @now
                WHERE id = @id
                """,
                Parameters(settings, new { id, now = SessionService.Format(time.GetUtcNow()) }),
                cancellationToken: cancellationToken));
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw NameTaken(settings.Name);
        }
        Changed?.Invoke();
        return await ViewAsync(connection, await RowAsync(connection, id, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Deletes a job, its runs and its key. The repository stays on the target; a server backup's dataset stays in its
    /// shared folder unless <paramref name="data"/> asks to destroy it with its versions.
    /// </summary>
    public async Task DeleteAsync(ClaimsPrincipal caller, long id, CancellationToken cancellationToken, bool data = false)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await RowAsync(connection, id, cancellationToken);
        if (!_active.TryAdd(id, 0))
        {
            throw Busy(row.Name);
        }
        try
        {
            if (Restoring(id))
            {
                throw Busy(row.Name);
            }
            await browser.CloseAsync(id);
            if (data && row.Kind == PullKind)
            {
                await DestroyPullDataAsync(row, cancellationToken);
            }
            await connection.ExecuteAsync(new CommandDefinition("DELETE FROM backup_jobs WHERE id = @id", new { id }, cancellationToken: cancellationToken));
        }
        finally
        {
            _active.TryRemove(id, out _);
        }
        await audit.RecordAsync(caller, JobDeleted, row.Name, row.Kind == PullKind
            ? new Dictionary<string, string> { ["dataset"] = row.DestinationDataset ?? "", ["data"] = data ? "destroyed" : "kept" }
            : new Dictionary<string, string> { ["repository"] = row.Repository }, cancellationToken);
        LogDeleted(id);
        // The cache goes with the job (#401): ids are reused, and a new job must not find another repository's cache.
        await SweepCachesAsync(connection, CancellationToken.None);
        Changed?.Invoke();
    }

    /// <summary>A job's runs and checks, newest first.</summary>
    public async Task<BackupRunList> RunsAsync(long id, int limit, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        await RowAsync(connection, id, cancellationToken);
        var rows = await connection.QueryAsync<RunRow>(new CommandDefinition(
            SelectRun + " WHERE job_id = @id ORDER BY id DESC LIMIT @limit", new { id, limit = Math.Clamp(limit, 1, KeptRuns) }, cancellationToken: cancellationToken));
        return new BackupRunList([.. rows.Select(View)]);
    }

    /// <summary>
    /// The runs and checks of every job, or of one, newest first (#402): the Backup app's activity. Filters by kind, state
    /// and start, and pages by id (<see cref="BackupRunQuery.Before"/>).
    /// </summary>
    public async Task<BackupRunList> HistoryAsync(BackupRunQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var where = new List<string>();
        if (query.JobId is not null)
        {
            where.Add("job_id = @JobId");
        }
        if (query.Kind is not null)
        {
            where.Add("kind = @kind");
        }
        if (query.State is not null)
        {
            where.Add("state = @state");
        }
        if (query.Since is not null)
        {
            where.Add("started_at >= @since");
        }
        if (query.Until is not null)
        {
            where.Add("started_at < @until");
        }
        if (query.Before is not null)
        {
            where.Add("id < @Before");
        }
        var sql = SelectRun + (where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where)) + " ORDER BY started_at DESC, id DESC LIMIT @limit";
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<RunRow>(new CommandDefinition(sql, new
        {
            query.JobId,
            kind = query.Kind is { } kind ? Text(kind) : null,
            state = query.State is { } state ? Text(state) : null,
            since = query.Since is { } since ? SessionService.Format(since.ToUniversalTime()) : null,
            until = query.Until is { } until ? SessionService.Format(until.ToUniversalTime()) : null,
            query.Before,
            limit = Math.Clamp(query.Limit, 1, MaxHistory),
        }, cancellationToken: cancellationToken));
        return new BackupRunList([.. rows.Select(View)]);
    }

    /// <summary>
    /// The runs of every job per day in the box's time zone (#403), for the overview's calendar and chart. Running and
    /// cancelled runs are not counted; the repositories' sizes carry over from the last run that measured them, and a
    /// server backup (#396) has none, since its copy is on this box and not on a target.
    /// </summary>
    public async Task<BackupDayList> DaysAsync(string? from, string? to, CancellationToken cancellationToken)
    {
        var zone = TimeZoneInfo.Local;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
        var (first, last) = BackupDays.Period(from, to, today);
        var start = BackupDays.Start(first, zone);
        var end = BackupDays.Start(last.AddDays(1), zone);
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<DayRow>(new CommandDefinition(
            """
            SELECT r.job_id AS JobId, r.kind AS Kind, r.state AS State, r.started_at AS StartedAt, r.added_bytes AS AddedBytes,
                CASE WHEN j.kind = @pull THEN NULL ELSE r.repository_bytes END AS RepositoryBytes
            FROM backup_runs r LEFT JOIN backup_jobs j ON j.id = r.job_id
            WHERE r.started_at < @end AND r.state <> 'running' AND (r.started_at >= @start OR r.repository_bytes IS NOT NULL)
            """,
            new { start = SessionService.Format(start), end = SessionService.Format(end), pull = PullKind },
            cancellationToken: cancellationToken));
        var runs = rows.Select(row => new BackupDayRun(
            row.JobId,
            Enum.Parse<BackupRunKind>(row.Kind, ignoreCase: true),
            Enum.Parse<BackupRunState>(row.State, ignoreCase: true),
            SessionService.Parse(row.StartedAt),
            row.AddedBytes,
            row.RepositoryBytes));
        return new BackupDayList(zone.Id, BackupDays.Days(runs, first, last, zone));
    }

    /// <summary>Starts a run or a check as a box job. Throws <see cref="ErrorCodes.BackupJobBusy"/> while one goes on.</summary>
    public async Task<Job> StartAsync(long id, BackupRunKind kind, BackupRunTrigger trigger, CancellationToken cancellationToken)
    {
        JobRow row;
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            row = await RowAsync(connection, id, cancellationToken);
        }
        if (kind != BackupRunKind.Backup && row.Kind != VersionedKind && !(kind == BackupRunKind.Check && row.Kind == MirrorKind))
        {
            throw Unsupported(row.Kind == MirrorKind ? "mirror" : Text(kind));
        }
        if (kind == BackupRunKind.Backup && row.Kind != PullKind && Settings(row).IsEmpty)
        {
            throw BackupJobRules.Invalid("sources");
        }
        if (!_active.TryAdd(id, 0))
        {
            throw Busy(row.Name);
        }
        try
        {
            // restic's lock of a restore or a mount would hold off the prune; a browse session closes, a restore wins.
            if (Restoring(id))
            {
                throw Busy(row.Name);
            }
            await browser.CloseAsync(id);
            return await jobs.StartAsync(
                JobService.Box,
                kind switch
                {
                    BackupRunKind.Backup => RunKind,
                    BackupRunKind.Check => CheckKind,
                    BackupRunKind.Test => TestKind,
                    _ => RepairKind,
                },
                new { jobId = id, name = row.Name },
                context => WorkAsync(id, kind, trigger, context),
                cancellationToken,
                new JobOptions(OwnSlot: true, Notify: false));
        }
        catch
        {
            _active.TryRemove(id, out _);
            throw;
        }
    }

    /// <summary>After a restart: runs that were going on when the daemon stopped become interrupted.</summary>
    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var count = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE backup_runs SET state = 'interrupted', finished_at = @now WHERE state = 'running'",
            new { now = SessionService.Format(time.GetUtcNow()) },
            cancellationToken: cancellationToken));
        if (count > 0)
        {
            LogRecovered(count);
        }
        await SweepCachesAsync(connection, cancellationToken);
        _ = RecoverAppsAsync(cancellationToken);
    }

    /// <summary>Beside the scheduler: the pools may come much later, or only once somebody unlocks them.</summary>
    private async Task RecoverAppsAsync(CancellationToken cancellationToken)
    {
        try
        {
            await apps.RecoverAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogAppsNotRecovered(exception);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    /// <summary>The enabled jobs for the scheduler; server backups have no check schedule, only versioned ones a test.</summary>
    public async Task<IReadOnlyList<BackupSchedule>> SchedulesAsync(CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(long Id, string Schedule, string? CheckSchedule, string? TestSchedule, string UpdatedAt)>(new CommandDefinition(
            "SELECT id, schedule, check_schedule, test_schedule, updated_at FROM backup_jobs WHERE enabled = 1", cancellationToken: cancellationToken));
        var started = (await connection.QueryAsync<(long Id, string Kind, string StartedAt)>(new CommandDefinition(
            "SELECT job_id, CASE kind WHEN 'repair' THEN 'backup' ELSE kind END, max(started_at) FROM backup_runs GROUP BY 1, 2", cancellationToken: cancellationToken)))
            .ToDictionary(run => (run.Id, Enum.Parse<BackupRunKind>(run.Kind, ignoreCase: true)), run => SessionService.Parse(run.StartedAt));
        var result = new List<BackupSchedule>();
        foreach (var row in rows)
        {
            var changed = SessionService.Parse(row.UpdatedAt);
            var cron = new Dictionary<BackupRunKind, string>();
            var since = new Dictionary<BackupRunKind, DateTimeOffset>();
            foreach (var (kind, schedule) in new[] { (BackupRunKind.Backup, row.Schedule), (BackupRunKind.Check, row.CheckSchedule), (BackupRunKind.Test, row.TestSchedule) })
            {
                if (schedule is not null)
                {
                    cron[kind] = schedule;
                    since[kind] = started.TryGetValue((row.Id, kind), out var last) && last > changed ? last : changed;
                }
            }
            result.Add(new BackupSchedule(row.Id, cron, since, await RetryAtAsync(connection, row.Id, cancellationToken)));
        }
        return result;
    }

    /// <summary>When the job's failed backup is tried again; null when it is not or the job is at work.</summary>
    private async Task<DateTimeOffset?> RetryAtAsync(SqliteConnection connection, long id, CancellationToken cancellationToken) =>
        _active.ContainsKey(id) ? null : BackupRetries.Next(await PastRunsAsync(connection, id, cancellationToken));

    private static async Task<IReadOnlyList<BackupPastRun>> PastRunsAsync(SqliteConnection connection, long id, CancellationToken cancellationToken) =>
        [.. (await connection.QueryAsync<RunRow>(new CommandDefinition(
            SelectRun + " WHERE job_id = @id AND kind IN ('backup', 'repair') ORDER BY id DESC LIMIT 10", new { id }, cancellationToken: cancellationToken)))
            .Select(View).Select(run => new BackupPastRun(run.Trigger, run.State, run.ErrorCode, run.StartedAt, run.FinishedAt))];

    /// <summary>
    /// Tells administrators once about each enabled job without a successful run for longer than its limit, until it
    /// succeeds again. Returns when the next job falls due, or null.
    /// </summary>
    public async Task<DateTimeOffset?> NotifyOverdueAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        DateTimeOffset? next = null;
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = (await connection.QueryAsync<JobRow>(new CommandDefinition(SelectJob + " WHERE enabled = 1", cancellationToken: cancellationToken))).ToList();
        foreach (var row in rows)
        {
            var since = await LastSuccessAsync(connection, row.Id, cancellationToken) ?? SessionService.Parse(row.CreatedAt);
            var due = since + BackupJobRules.OverdueLimit(row.Schedule, (int?)row.OverdueHours, now, TimeZoneInfo.Local);
            var notified = row.OverdueNotifiedAt is null ? (DateTimeOffset?)null : SessionService.Parse(row.OverdueNotifiedAt);
            if (notified is { } at && at >= since)
            {
                continue;
            }
            if (due > now)
            {
                next = next is null || due < next ? due : next;
                continue;
            }
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE backup_jobs SET overdue_notified_at = @now WHERE id = @id",
                new { id = row.Id, now = SessionService.Format(now) },
                cancellationToken: cancellationToken));
            LogOverdue(row.Id, since);
            await notifications.CreateForAdministratorsAsync(new NotificationDraft(OverdueCode, new Dictionary<string, object?>
            {
                ["job"] = row.Name,
                ["jobId"] = row.Id,
                ["days"] = (int)Math.Floor((now - since).TotalDays),
            }, NotificationTone.Warning), cancellationToken);
        }
        return next;
    }

    private async Task WorkAsync(long id, BackupRunKind kind, BackupRunTrigger trigger, JobContext context)
    {
        try
        {
            await RunAsync(id, kind, trigger, context);
        }
        finally
        {
            _active.TryRemove(id, out _);
            // A run that failed may be tried again.
            Changed?.Invoke();
        }
    }

    private async Task RunAsync(long id, BackupRunKind kind, BackupRunTrigger trigger, JobContext context)
    {
        JobRow row;
        long runId;
        await using (var connection = await connections.OpenAsync(CancellationToken.None))
        {
            row = await RowAsync(connection, id, CancellationToken.None);
            runId = await connection.ExecuteScalarAsync<long>(
                """
                INSERT INTO backup_runs (job_id, kind, trigger, board_job_id, state, started_at)
                VALUES (@id, @kind, @trigger, @boardJobId, 'running', @now)
                RETURNING id
                """,
                new { id, kind = Text(kind), trigger = Text(trigger), boardJobId = context.JobId, now = SessionService.Format(time.GetUtcNow()) });
            await connection.ExecuteAsync(
                "DELETE FROM backup_runs WHERE job_id = @id AND id NOT IN (SELECT id FROM backup_runs WHERE job_id = @id ORDER BY id DESC LIMIT @kept)",
                new { id, kept = KeptRuns });
        }
        LogRunStarted(id, runId, kind, trigger);
        var report = new ResticReport();
        var state = BackupRunState.Succeeded;
        PithyxException? error = null;
        try
        {
            (state, error) = kind switch
            {
                BackupRunKind.Test => await TestAsync(row, report, context),
                BackupRunKind.Repair => await RepairAsync(row, report, context),
                _ when row.Kind == MirrorKind => await MirrorAsync(row, report, context, byContent: kind == BackupRunKind.Check),
                BackupRunKind.Check => await CheckAsync(row, report, context.Cancellation),
                _ when row.Kind == PullKind => await PullAsync(row, report, context),
                _ => await BackupAsync(row, report, context),
            };
        }
        catch (OperationCanceledException) when (context.Cancellation.IsCancellationRequested)
        {
            state = lifetime.ApplicationStopping.IsCancellationRequested ? BackupRunState.Interrupted : BackupRunState.Cancelled;
            await FinishAsync(row, runId, kind, state, null, report);
            throw;
        }
        catch (PithyxException exception)
        {
            (state, error) = (BackupRunState.Failed, exception);
        }
        catch (TimeoutException)
        {
            (state, error) = (BackupRunState.Failed, new PithyxException(ErrorCodes.BackupRunFailed, new Dictionary<string, object?> { ["reason"] = "timeout" }));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Whatever it was, the run must end as failed and tell the administrators.
            LogRunCrashed(exception, id, runId);
            (state, error) = (BackupRunState.Failed, new PithyxException(ErrorCodes.SystemInternalUnexpected));
        }
        if (error?.Code == ErrorCodes.BackupRepositoryWrongKey && row.RepositoryFiles is not null)
        {
            // The box's own key opened it before: a key file on the target is gone or damaged, and a repair puts it back.
            error = new PithyxException(ErrorCodes.BackupRepositoryDamaged);
        }
        await FinishAsync(row, runId, kind, state, error, report);
        if (state == BackupRunState.Failed && error is not null)
        {
            throw error;
        }
        context.SetResult(new { runId, state = Text(state) });
    }

    private async Task<(BackupRunState State, PithyxException? Error)> BackupAsync(JobRow row, ResticReport report, JobContext context, bool repairing = false)
    {
        var settings = Settings(row);
        var sources = await ResolveSourcesAsync(settings, context.Cancellation);
        var pool = sources[0].Dataset.Split('/')[0];
        var location = await LocationAsync(row, await CacheDirAsync(pool, row.Id, context.Cancellation), context.Cancellation);
        var mounts = new List<SnapshotMount>();
        try
        {
            await using (await apps.HoldAsync([.. sources.Select(source => source.AppId).OfType<string>()], context.Cancellation))
            {
                await TakeSnapshotsAsync(sources, mounts, context.Cancellation);
            }
            var result = await restic.BackupAsync(
                location,
                mounts,
                [.. sources.Select(source => source.Path)],
                Excludes(settings, sources),
                report,
                () =>
                {
                    if (report.Progress is { } progress)
                    {
                        context.Report(progress);
                    }
                },
                context.Cancellation);
            if (ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath) is { } failure)
            {
                LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
                return (BackupRunState.Failed, failure);
            }
            await targets.RecordConnectionAsync(row.TargetId, CancellationToken.None);
            ShareRelative(report, sources);
            if (report.Warnings > 0 || result.ExitCode == ResticCommands.Incomplete)
            {
                LogUnreadable(row.Id, report.Warnings, string.Join(", ", report.WarningItems.Take(20).Select(item => item.Item)));
            }
            // restic ends as incomplete also for files it only had to send again.
            var state = result.ExitCode == ResticCommands.Incomplete && (report.Healed == 0 || report.Warnings > 0) ? BackupRunState.Warning : BackupRunState.Succeeded;
            PithyxException? warning = null;
            if (!repairing && Damage(row) is { OnlyOlder: false })
            {
                // The new version uses blocks of the ones before, so it is damaged as well.
                (state, warning) = (BackupRunState.Warning, new PithyxException(ErrorCodes.BackupRepositoryDamaged));
            }
            if (repairing && await RemoveLostAsync(row, location, report, context.Cancellation) is { } lost)
            {
                (state, warning) = (BackupRunState.Warning, lost);
            }
            IReadOnlyDictionary<string, IReadOnlyList<BackupKeepReason>>? keep = new Dictionary<string, IReadOnlyList<BackupKeepReason>>();
            if (await restic.ForgetAsync(location, settings.Retention, context.Cancellation) is { } forget)
            {
                if (forget.ExitCode != 0)
                {
                    LogForgetFailed(row.Id, forget.ExitCode, forget.StandardError.Length > 4000 ? forget.StandardError[..4000] : forget.StandardError);
                    (state, warning) = (BackupRunState.Warning, warning ?? ResticOutput.Failure(forget.ExitCode, forget.StandardError, location.RemotePath));
                }
                keep = ResticVersions.KeepReasons(forget.StandardOutput);
            }
            report.RepositoryBytes = await restic.StatsAsync(location, context.Cancellation);
            await SyncVersionsAsync(row, location, keep, report.Snapshot, sources, context.Cancellation);
            await IndexNamesAsync(row, location, context.Cancellation);
            await KeepRepositoryFilesAsync(row, location, context.Cancellation);
            await targets.MeasureSpaceAsync(row.TargetId, context.Cancellation);
            return (state, warning);
        }
        finally
        {
            foreach (var mount in mounts)
            {
                await DropSnapshotAsync(mount.Snapshot);
            }
        }
    }

    private async Task<(BackupRunState State, PithyxException? Error)> CheckAsync(JobRow row, ResticReport report, CancellationToken cancellationToken)
    {
        var settings = Settings(row);
        var cacheDir = await SourcePoolAsync(settings, cancellationToken) is { } pool ? await CacheDirAsync(pool, row.Id, cancellationToken) : null;
        var location = await LocationAsync(row, cacheDir, cancellationToken);
        var result = await restic.CheckAsync(location, (int)row.CheckReadPercent, report, cancellationToken);
        if (result.ExitCode == 0)
        {
            await targets.RecordConnectionAsync(row.TargetId, CancellationToken.None);
            if (row.CheckReadPercent == 100)
            {
                await ClearDamageAsync(row.Id);
            }
            return (BackupRunState.Succeeded, null);
        }
        LogResticFailed(row.Id, result.ExitCode, result.StandardError.Length > 4000 ? result.StandardError[..4000] : result.StandardError);
        var failure = ResticOutput.Failure(result.ExitCode, result.StandardError, location.RemotePath);
        return (BackupRunState.Failed, failure is null || failure.Code is ErrorCodes.BackupRunFailed or ErrorCodes.BackupRepositoryDamaged ? new PithyxException(ErrorCodes.BackupCheckFailed) : failure);
    }

    private async Task FinishAsync(JobRow row, long runId, BackupRunKind kind, BackupRunState state, PithyxException? error, ResticReport report)
    {
        var known = false;
        await using (var connection = await connections.OpenAsync(CancellationToken.None))
        {
            await connection.ExecuteAsync(
                """
                UPDATE backup_runs SET state = @state, finished_at = @now, files = @Files, bytes = @Bytes, added_bytes = @AddedBytes,
                    repository_bytes = @RepositoryBytes, snapshot = @Snapshot, warnings = @Warnings, error_code = @code, error_params = @parameters, unreadable = @unreadable, compared = @Compared, left_out = @LeftOut
                WHERE id = @runId
                """,
                new
                {
                    runId,
                    state = Text(state),
                    now = SessionService.Format(time.GetUtcNow()),
                    report.Files,
                    report.Bytes,
                    report.AddedBytes,
                    report.RepositoryBytes,
                    report.Snapshot,
                    report.Warnings,
                    code = error?.Code,
                    parameters = error is null ? null : BackupSsh.Params(error),
                    report.Compared,
                    report.LeftOut,
                    // What a check found has no file; its error says it.
                    unreadable = report.WarningItems.All(item => item.Item.Length == 0)
                        ? null
                        : JsonSerializer.Serialize(report.WarningItems.Where(item => item.Item.Length > 0).Select(item => new BackupUnreadable(item.Item, item.Reason)), _json),
                });
            if (kind == BackupRunKind.Backup && await PastRunsAsync(connection, row.Id, CancellationToken.None) is [var run, var before, ..])
            {
                known = BackupRetries.Known(row.Schedule, run, before, TimeZoneInfo.Local);
            }
        }
        LogRunFinished(row.Id, runId, state, error?.Code);
        if (error is not null && error.Code.StartsWith("backup.target.", StringComparison.Ordinal))
        {
            await NoteConnectionFailureAsync(row.TargetId, error, CancellationToken.None);
        }
        if (error?.Code is ErrorCodes.BackupRepositoryDamaged or ErrorCodes.BackupCheckFailed)
        {
            await NoteDamageAsync(row.Id);
        }
        var code = state switch
        {
            BackupRunState.Failed => kind switch
            {
                BackupRunKind.Check => CheckFailedCode,
                BackupRunKind.Test => TestFailedCode,
                _ => RunFailedCode,
            },
            BackupRunState.Warning => RunWarningCode,
            _ => null,
        };
        if (code is not null && !known)
        {
            await notifications.CreateForAdministratorsAsync(new NotificationDraft(code, new Dictionary<string, object?>
            {
                ["job"] = row.Name,
                ["jobId"] = row.Id,
                ["warnings"] = report.Warnings,
                ["error"] = error?.Code,
            }, state == BackupRunState.Failed ? NotificationTone.Critical : NotificationTone.Warning), CancellationToken.None);
        }
    }

    private async Task NoteConnectionFailureAsync(long targetId, PithyxException error, CancellationToken cancellationToken)
    {
        if (!await targets.RecordConnectionFailureAsync(targetId, error, cancellationToken))
        {
            return;
        }
        var target = await targets.GetAsync(targetId, cancellationToken);
        await notifications.CreateForAdministratorsAsync(new NotificationDraft(HostKeyChangedCode, new Dictionary<string, object?>
        {
            ["target"] = target.Name,
            ["targetId"] = target.Id,
            ["fingerprint"] = error.Parameters.TryGetValue("fingerprint", out var fingerprint) ? fingerprint : null,
        }, NotificationTone.Critical), cancellationToken);
    }

    private async Task<ResticRepository> LocationAsync(JobRow row, string? cacheDir, CancellationToken cancellationToken)
    {
        var (endpoint, targetPath) = await targets.EndpointAsync(row.TargetId, cancellationToken);
        return new ResticRepository(endpoint, BackupJobRules.RemotePath(targetPath, row.Repository), row.RepositoryKey, (int)row.UploadLimitKib, (int)row.DownloadLimitKib, cacheDir);
    }

    /// <summary>The pool of the job's first folder that is a dataset, or of its apps; null without one.</summary>
    private async Task<string?> SourcePoolAsync(BackupJobSettings settings, CancellationToken cancellationToken)
    {
        var roots = await shares.ListIndexRootsAsync(cancellationToken);
        return settings.Sources.Select(source => roots.FirstOrDefault(root => root.Id == source.ShareId)?.Dataset).FirstOrDefault(dataset => dataset is not null)?.Split('/')[0]
            ?? (settings.Apps is { Count: > 0 } ? apps.Pool : null);
    }

    /// <summary>The job's own excludes and what its apps leave out.</summary>
    private List<string> Excludes(BackupJobSettings settings, IReadOnlyList<ResolvedSource> sources)
    {
        var held = sources.Where(source => source.AppId is not null).ToList();
        return held.Count == 0
            ? [.. settings.Excludes ?? []]
            : [
                .. BackupJobRules.FolderExcludes(settings.Excludes ?? [], [.. sources.Where(source => source.AppId is null).Select(source => source.Path)]),
                .. held.SelectMany(source => apps.Excludes(source.AppId!, source.Path)),
            ];
    }

    /// <summary>restic's cache of the job on the pool of its first source (dataset <c>&lt;pool&gt;/pithyx/backup-cache</c>); null when it cannot be made.</summary>
    private async Task<string?> CacheDirAsync(string pool, long jobId, CancellationToken cancellationToken)
    {
        var result = await commands.RunAsync(Storage.Zfs.ZfsPlans.CreateBackupCacheDataset(pool), cancellationToken);
        if (result.ExitCode != 0)
        {
            LogCacheUnavailable(pool, result.StandardError);
            return null;
        }
        if (await MountpointAsync(pool + "/pithyx/backup-cache", cancellationToken) is not { } root)
        {
            LogCacheUnavailable(pool, "not mounted");
            return null;
        }
        var folder = Path.Combine(root, jobId.ToString(CultureInfo.InvariantCulture));
        try
        {
            if (OperatingSystem.IsLinux())
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            else
            {
                Directory.CreateDirectory(folder);
            }
            return folder;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogCacheUnavailable(pool, exception.Message);
            return null;
        }
    }

    /// <summary>Removes the restic caches of jobs that no longer exist from every pool's backup cache (#401).</summary>
    private async Task SweepCachesAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var jobs = (await connection.QueryAsync<long>(new CommandDefinition("SELECT id FROM backup_jobs", cancellationToken: cancellationToken)))
            .Select(id => id.ToString(CultureInfo.InvariantCulture))
            .ToHashSet(StringComparer.Ordinal);
        var listing = await commands.RunAsync(new CommandRequest("zfs", ["list", "-H", "-o", "name,mounted,mountpoint", "-t", "filesystem"]), cancellationToken);
        if (listing.ExitCode != 0)
        {
            return;
        }
        foreach (var root in BackupJobRules.CacheRoots(listing.StandardOutput))
        {
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(root))
                {
                    var name = Path.GetFileName(folder);
                    if (name.Length > 0 && name.All(char.IsAsciiDigit) && !jobs.Contains(name))
                    {
                        Directory.Delete(folder, recursive: true);
                        LogCacheRemoved(root, name);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                LogCacheUnavailable(root, exception.Message);
            }
        }
    }

    private sealed record ResolvedSource(string Share, string Dataset, string Mountpoint, string Path, string Root, string? AppId = null);

    /// <summary>Rewrites the unreadable items from the live paths restic read to the share's name and the path below it.</summary>
    private static void ShareRelative(ResticReport report, IReadOnlyList<ResolvedSource> sources)
    {
        for (var index = 0; index < report.WarningItems.Count; index++)
        {
            report.WarningItems[index] = report.WarningItems[index] with { Item = ShareRelative(report.WarningItems[index].Item, sources) };
        }
    }

    /// <summary>The job's folders and apps. Throws when one cannot be backed up now, or when nothing is left of them.</summary>
    private async Task<List<ResolvedSource>> ResolveSourcesAsync(BackupJobSettings settings, CancellationToken cancellationToken)
    {
        var result = await ResolveSourcesAsync(settings.Sources, cancellationToken);
        foreach (var appId in settings.Apps ?? [])
        {
            if (apps.Locate(appId) is not { } app)
            {
                continue;
            }
            var name = BackupRestorePaths.AppName(appId);
            var mountpoint = await MountpointAsync(app.Dataset, cancellationToken) ?? throw SourceUnavailable(name, "unavailable", "");
            result.Add(new ResolvedSource(name, app.Dataset, mountpoint, app.Root, app.Root, appId));
        }
        return result.Count > 0 || settings.IsEmpty ? result : throw SourceUnavailable(BackupRestorePaths.AppName(settings.Apps![0]), "missing", "");
    }

    /// <summary>Each source's dataset, its mountpoint and the live folder. Throws when a source cannot be backed up now.</summary>
    private async Task<List<ResolvedSource>> ResolveSourcesAsync(IReadOnlyList<BackupSource> sources, CancellationToken cancellationToken)
    {
        var roots = (await shares.ListIndexRootsAsync(cancellationToken)).ToDictionary(root => root.Id);
        var names = (await shares.ListPathsAsync(cancellationToken)).ToDictionary(share => share.Id, share => DisplayName(share.Name));
        var mountpoints = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<ResolvedSource>();
        foreach (var source in sources)
        {
            var name = names.GetValueOrDefault(source.ShareId) ?? "#" + source.ShareId.ToString(CultureInfo.InvariantCulture);
            if (!roots.TryGetValue(source.ShareId, out var root))
            {
                throw SourceUnavailable(name, "missing", source.Path);
            }
            if (root.Dataset is null)
            {
                throw new PithyxException(ErrorCodes.BackupSourceUnsupported, new Dictionary<string, object?> { ["share"] = name });
            }
            if (!root.Available)
            {
                throw SourceUnavailable(name, "unavailable", source.Path);
            }
            if (!mountpoints.TryGetValue(root.Dataset, out var mountpoint))
            {
                mountpoint = await MountpointAsync(root.Dataset, cancellationToken) ?? throw SourceUnavailable(name, "unavailable", source.Path);
                mountpoints[root.Dataset] = mountpoint;
            }
            var path = source.Path.Length == 0 ? root.Path.TrimEnd('/') : root.Path.TrimEnd('/') + "/" + source.Path;
            var relative = Path.GetRelativePath(mountpoint, path);
            if (relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            {
                throw new PithyxException(ErrorCodes.BackupSourceUnsupported, new Dictionary<string, object?> { ["share"] = name });
            }
            if (!Directory.Exists(path))
            {
                throw SourceUnavailable(name, "missing", source.Path);
            }
            result.Add(new ResolvedSource(name, root.Dataset, mountpoint, path, root.Path.TrimEnd('/')));
        }
        return result;
    }

    /// <summary>A mounted dataset's mountpoint, or null when it is not mounted.</summary>
    private async Task<string?> MountpointAsync(string dataset, CancellationToken cancellationToken)
    {
        var result = await commands.RunAsync(new CommandRequest("zfs", ["get", "-H", "-p", "-o", "value", "mounted,mountpoint", dataset]), cancellationToken);
        var lines = result.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return result.ExitCode == 0 && lines.Length == 2 && lines[0] == "yes" && lines[1].StartsWith('/') ? lines[1] : null;
    }

    /// <summary>
    /// Takes the run's snapshots into <paramref name="mounts"/>: of each source's dataset and of the datasets mounted
    /// below it that hold a part of the source, which the snapshot of the dataset above has only as empty folders.
    /// </summary>
    private async Task TakeSnapshotsAsync(IReadOnlyList<ResolvedSource> sources, List<SnapshotMount> mounts, CancellationToken cancellationToken)
    {
        var listing = await commands.RunAsync(new CommandRequest("zfs", ["list", "-H", "-o", "name,mounted,mountpoint,canmount", "-t", "filesystem"]), cancellationToken);
        if (listing.ExitCode != 0)
        {
            throw SourceUnavailable(sources[0].Share, "unavailable", "");
        }
        var datasets = new Dictionary<string, (string Mountpoint, string Share)>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            datasets.TryAdd(source.Dataset, (source.Mountpoint, source.Share));
            foreach (var below in BackupJobRules.DatasetsBelow(listing.StandardOutput, source.Dataset, source.Path))
            {
                if (!below.Mounted)
                {
                    // Its folder looks empty now: a version without its files, or a mirror that deletes them, must not pass as complete.
                    throw SourceUnavailable(source.Share, "unavailable", Path.GetRelativePath(source.Root, below.Mountpoint));
                }
                datasets.TryAdd(below.Name, (below.Mountpoint, source.Share));
            }
        }
        foreach (var (dataset, (mountpoint, share)) in datasets)
        {
            mounts.Add(await TakeSnapshotAsync(dataset, mountpoint, share, cancellationToken));
        }
    }

    /// <summary>Takes the run's snapshot of a dataset, after dropping backup snapshots a crashed run left there.</summary>
    private async Task<SnapshotMount> TakeSnapshotAsync(string dataset, string mountpoint, string share, CancellationToken cancellationToken)
    {
        var listing = await commands.RunAsync(new CommandRequest("zfs", ["list", "-H", "-o", "name", "-t", "snapshot", "-d", "1", dataset]), cancellationToken);
        foreach (var name in listing.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var at = name.IndexOf('@', StringComparison.Ordinal);
            if (at > 0 && SnapshotNames.KindOf(name[(at + 1)..]) == SnapshotKinds.Backup && !InUse(name))
            {
                await DropSnapshotAsync(name);
            }
        }
        string snapshot;
        lock (_snapshotsInUse)
        {
            var stamp = time.GetUtcNow();
            snapshot = $"{dataset}@{SnapshotNames.For(SnapshotKinds.Backup, stamp)}";
            while (!_snapshotsInUse.Add(snapshot))
            {
                stamp = stamp.AddSeconds(1);
                snapshot = $"{dataset}@{SnapshotNames.For(SnapshotKinds.Backup, stamp)}";
            }
        }
        var result = await commands.RunAsync(Storage.Zfs.SnapshotPlans.Take(dataset, snapshot[(dataset.Length + 1)..]), cancellationToken);
        if (result.ExitCode != 0)
        {
            lock (_snapshotsInUse)
            {
                _snapshotsInUse.Remove(snapshot);
            }
            throw SourceUnavailable(share, "snapshot", "");
        }
        return new SnapshotMount(snapshot, mountpoint);
    }

    private async Task DropSnapshotAsync(string snapshot)
    {
        try
        {
            var at = snapshot.IndexOf('@', StringComparison.Ordinal);
            var result = await commands.RunAsync(Storage.Zfs.SnapshotPlans.Destroy(snapshot[..at], snapshot[(at + 1)..]), CancellationToken.None);
            if (result.ExitCode != 0)
            {
                LogSnapshotLeft(snapshot, result.StandardError);
            }
        }
        finally
        {
            lock (_snapshotsInUse)
            {
                _snapshotsInUse.Remove(snapshot);
            }
        }
    }

    private bool InUse(string snapshot)
    {
        lock (_snapshotsInUse)
        {
            return _snapshotsInUse.Contains(snapshot);
        }
    }

    private async Task CheckSourcesExistAsync(IReadOnlyList<BackupSource> sources, CancellationToken cancellationToken)
    {
        var roots = (await shares.ListIndexRootsAsync(cancellationToken)).Select(root => root.Id).ToHashSet();
        if (sources.Any(source => !roots.Contains(source.ShareId)))
        {
            throw BackupJobRules.Invalid("sources");
        }
    }

    /// <summary>Refuses an app that is not installed; one the job holds already may be gone since.</summary>
    private void CheckAppsExist(IReadOnlyList<string>? wanted, IReadOnlyList<string>? held)
    {
        if ((wanted ?? []).Any(appId => !apps.IsInstalled(appId) && held?.Contains(appId) != true))
        {
            throw BackupJobRules.Invalid("apps");
        }
    }

    private static string DisplayName(string shareName) =>
        shareName.StartsWith(Homes.RowPrefix, StringComparison.Ordinal) ? Homes.AllName + "/" + shareName[Homes.RowPrefix.Length..] : shareName;

    private static PithyxException SourceUnavailable(string share, string reason, string path) =>
        new(ErrorCodes.BackupSourceUnavailable, new Dictionary<string, object?> { ["share"] = share, ["reason"] = reason, ["path"] = path });

    private static PithyxException Busy(string name) => new(ErrorCodes.BackupJobBusy, new Dictionary<string, object?> { ["name"] = name });

    private static PithyxException NameTaken(string name) => new(ErrorCodes.BackupJobNameTaken, new Dictionary<string, object?> { ["name"] = name });

    private static async Task EnsureNameFreeAsync(SqliteConnection connection, string name, long? except, CancellationToken cancellationToken)
    {
        var taken = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM backup_jobs WHERE name = @name COLLATE NOCASE AND id IS NOT @except",
            new { name, except },
            cancellationToken: cancellationToken));
        if (taken > 0)
        {
            throw NameTaken(name);
        }
    }

    private static async Task<JobRow> RowAsync(SqliteConnection connection, long id, CancellationToken cancellationToken) =>
        await connection.QuerySingleOrDefaultAsync<JobRow>(new CommandDefinition(SelectJob + " WHERE id = @id", new { id }, cancellationToken: cancellationToken))
        ?? throw new PithyxException(ErrorCodes.BackupJobNotFound, new Dictionary<string, object?> { ["id"] = id });

    private static async Task<DateTimeOffset?> LastSuccessAsync(SqliteConnection connection, long id, CancellationToken cancellationToken)
    {
        var at = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT max(finished_at) FROM backup_runs WHERE job_id = @id AND kind IN ('backup', 'repair') AND state IN ('succeeded', 'warning')",
            new { id },
            cancellationToken: cancellationToken));
        return at is null ? null : SessionService.Parse(at);
    }

    private async Task<BackupJob> ViewAsync(SqliteConnection connection, JobRow row, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var settings = Settings(row);
        var lastRun = await connection.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(
            SelectRun + " WHERE job_id = @id AND kind IN ('backup', 'repair') ORDER BY id DESC LIMIT 1", new { id = row.Id }, cancellationToken: cancellationToken));
        // What a check or test found before a repair healed it is no longer so.
        var repaired = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT coalesce(max(id), 0) FROM backup_runs WHERE job_id = @id AND kind = 'repair' AND state = 'succeeded'",
            new { id = row.Id },
            cancellationToken: cancellationToken));
        var lastCheck = await connection.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(
            SelectRun + " WHERE job_id = @id AND kind = 'check' AND id > @repaired ORDER BY id DESC LIMIT 1", new { id = row.Id, repaired }, cancellationToken: cancellationToken));
        var lastTest = await connection.QuerySingleOrDefaultAsync<RunRow>(new CommandDefinition(
            SelectRun + " WHERE job_id = @id AND kind = 'test' AND id > @repaired ORDER BY id DESC LIMIT 1", new { id = row.Id, repaired }, cancellationToken: cancellationToken));
        var lastSuccess = await LastSuccessAsync(connection, row.Id, cancellationToken);
        var since = lastSuccess ?? SessionService.Parse(row.CreatedAt);
        var overdue = settings.Enabled && now - since > BackupJobRules.OverdueLimit(settings.Schedule, settings.OverdueHours, now, TimeZoneInfo.Local);
        var protectedBytes = await connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT bytes FROM backup_runs WHERE job_id = @id AND kind IN ('backup', 'repair') AND state IN ('succeeded', 'warning') ORDER BY id DESC LIMIT 1",
            new { id = row.Id },
            cancellationToken: cancellationToken));
        var repositoryBytes = await connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT repository_bytes FROM backup_runs WHERE job_id = @id AND repository_bytes IS NOT NULL ORDER BY id DESC LIMIT 1",
            new { id = row.Id },
            cancellationToken: cancellationToken));
        var next = settings.Enabled ? CronSchedule.Parse(settings.Schedule).Next(now, TimeZoneInfo.Local) : null;
        if (settings.Enabled && await RetryAtAsync(connection, row.Id, cancellationToken) is { } retry && retry > now && !(next <= retry))
        {
            next = retry;
        }
        return new BackupJob(
            row.Id,
            KindOf(row),
            row.TargetId,
            row.Repository,
            settings,
            SessionService.Parse(row.CreatedAt),
            next,
            settings.Enabled && settings.CheckSchedule is not null ? CronSchedule.Parse(settings.CheckSchedule).Next(now, TimeZoneInfo.Local) : null,
            lastRun is null ? null : View(lastRun),
            lastCheck is null ? null : View(lastCheck),
            lastSuccess,
            overdue,
            protectedBytes,
            repositoryBytes,
            PullSettings(row),
            row.DestinationDataset,
            MirrorSettings(row),
            settings.Enabled && settings.TestSchedule is not null ? CronSchedule.Parse(settings.TestSchedule).Next(now, TimeZoneInfo.Local) : null,
            lastTest is null ? null : View(lastTest),
            Damage(row));
    }

    private static BackupDamage? Damage(JobRow row) => row.Damage is null ? null : JsonSerializer.Deserialize<BackupDamage>(row.Damage, _json);

    private static BackupJobSettings Settings(JobRow row) => new(
        row.Name,
        JsonSerializer.Deserialize<List<BackupSource>>(row.Sources, _json) ?? [],
        row.Schedule,
        row.Enabled != 0,
        new BackupRetention((int)row.KeepLast, (int)row.KeepHourly, (int)row.KeepDaily, (int)row.KeepWeekly, (int)row.KeepMonthly, (int)row.KeepYearly),
        JsonSerializer.Deserialize<List<string>>(row.Excludes, _json) ?? [],
        row.CheckSchedule,
        (int)row.CheckReadPercent,
        (int)row.UploadLimitKib,
        (int)row.DownloadLimitKib,
        (int?)row.OverdueHours,
        row.TestSchedule,
        (int)row.TestLimitGib,
        JsonSerializer.Deserialize<List<string>>(row.Apps, _json) ?? []);

    private static DynamicParameters Parameters(BackupJobSettings settings, object extra)
    {
        var parameters = new DynamicParameters(extra);
        parameters.AddDynamicParams(new
        {
            settings.Name,
            sources = JsonSerializer.Serialize(settings.Sources, _json),
            excludes = JsonSerializer.Serialize(settings.Excludes ?? [], _json),
            settings.Schedule,
            settings.Enabled,
            keepLast = settings.Retention.Last,
            keepHourly = settings.Retention.Hourly,
            keepDaily = settings.Retention.Daily,
            keepWeekly = settings.Retention.Weekly,
            keepMonthly = settings.Retention.Monthly,
            keepYearly = settings.Retention.Yearly,
            settings.CheckSchedule,
            settings.CheckReadPercent,
            settings.UploadLimitKib,
            settings.DownloadLimitKib,
            settings.OverdueHours,
            settings.TestSchedule,
            settings.TestLimitGib,
            apps = JsonSerializer.Serialize(settings.Apps ?? [], _json),
        });
        return parameters;
    }

    private static BackupRun View(RunRow row) => new(
        row.Id,
        row.JobId,
        Enum.Parse<BackupRunKind>(row.Kind, ignoreCase: true),
        Enum.Parse<BackupRunTrigger>(row.Trigger, ignoreCase: true),
        row.BoardJobId,
        Enum.Parse<BackupRunState>(row.State, ignoreCase: true),
        SessionService.Parse(row.StartedAt),
        row.FinishedAt is null ? null : SessionService.Parse(row.FinishedAt),
        row.Files,
        row.Bytes,
        row.AddedBytes,
        row.RepositoryBytes,
        row.Snapshot,
        (int)row.Warnings,
        row.ErrorCode,
        row.ErrorParams is null ? null : JsonSerializer.Deserialize<JsonElement>(row.ErrorParams),
        row.Unreadable is null ? [] : JsonSerializer.Deserialize<List<BackupUnreadable>>(row.Unreadable, _json) ?? [],
        row.Compared,
        row.LeftOut);

    private static string Text<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    private sealed class JobRow
    {
        public long Id { get; init; }
        public string Name { get; init; } = "";
        public long TargetId { get; init; }
        public string Repository { get; init; } = "";
        public string RepositoryKey { get; init; } = "";
        public string Sources { get; init; } = "[]";
        public string Excludes { get; init; } = "[]";
        public string Schedule { get; init; } = "";
        public long Enabled { get; init; }
        public long KeepLast { get; init; }
        public long KeepHourly { get; init; }
        public long KeepDaily { get; init; }
        public long KeepWeekly { get; init; }
        public long KeepMonthly { get; init; }
        public long KeepYearly { get; init; }
        public string? CheckSchedule { get; init; }
        public long CheckReadPercent { get; init; }
        public long UploadLimitKib { get; init; }
        public long DownloadLimitKib { get; init; }
        public long? OverdueHours { get; init; }
        public string? OverdueNotifiedAt { get; init; }
        public string CreatedAt { get; init; } = "";
        public string Kind { get; init; } = "versioned";
        public long? DestinationShareId { get; init; }
        public string? DestinationFolder { get; init; }
        public string? DestinationDataset { get; init; }
        public string? RemotePaths { get; init; }
        public long? DeleteRemoved { get; init; }
        public string? PullOwners { get; init; }
        public string? TestSchedule { get; init; }
        public long TestLimitGib { get; init; }
        public string? TestPosition { get; init; }
        public string? Damage { get; init; }
        public string? RepositoryFiles { get; init; }
        public string Apps { get; init; } = "[]";
    }

    private sealed class DayRow
    {
        public long JobId { get; init; }
        public string Kind { get; init; } = "";
        public string State { get; init; } = "";
        public string StartedAt { get; init; } = "";
        public long? AddedBytes { get; init; }
        public long? RepositoryBytes { get; init; }
    }

    private sealed class RunRow
    {
        public long Id { get; init; }
        public long JobId { get; init; }
        public string Kind { get; init; } = "";
        public string Trigger { get; init; } = "";
        public long? BoardJobId { get; init; }
        public string State { get; init; } = "";
        public string StartedAt { get; init; } = "";
        public string? FinishedAt { get; init; }
        public long? Files { get; init; }
        public long? Bytes { get; init; }
        public long? AddedBytes { get; init; }
        public long? RepositoryBytes { get; init; }
        public string? Snapshot { get; init; }
        public long Warnings { get; init; }
        public string? ErrorCode { get; init; }
        public string? ErrorParams { get; init; }
        public string? Unreadable { get; init; }
        public long? Compared { get; init; }
        public long LeftOut { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup job {JobId} added with repository {Repository} (existing: {Existing})")]
    private partial void LogCreated(long jobId, string repository, bool existing);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup job {JobId} removed")]
    private partial void LogDeleted(long jobId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup job {JobId} started {Kind} run {RunId} by {Trigger}")]
    private partial void LogRunStarted(long jobId, long runId, BackupRunKind kind, BackupRunTrigger trigger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup job {JobId} finished run {RunId} as {State} {ErrorCode}")]
    private partial void LogRunFinished(long jobId, long runId, BackupRunState state, string? errorCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Backup job {JobId} run {RunId} failed unexpectedly")]
    private partial void LogRunCrashed(Exception exception, long jobId, long runId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "restic failed for backup job {JobId} with exit code {ExitCode}: {StandardError}")]
    private partial void LogResticFailed(long jobId, int exitCode, string standardError);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Retention of backup job {JobId} failed with exit code {ExitCode}: {StandardError}")]
    private partial void LogForgetFailed(long jobId, int exitCode, string standardError);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backup job {JobId} could not read {Count} files or folders: {Items}")]
    private partial void LogUnreadable(long jobId, int count, string items);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed the restic cache {Job} of a deleted backup job from {Root}")]
    private partial void LogCacheRemoved(string root, string job);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No backup cache on pool {Pool}; restic runs without one: {Reason}")]
    private partial void LogCacheUnavailable(string pool, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backup snapshot {Snapshot} could not be destroyed; the next run of a job on its dataset tries again: {Reason}")]
    private partial void LogSnapshotLeft(string snapshot, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backup job {JobId} had no successful run since {Since}")]
    private partial void LogOverdue(long jobId, DateTimeOffset since);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Looking for restores of apps that were cut off failed")]
    private partial void LogAppsNotRecovered(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Count} backup runs were interrupted by a restart")]
    private partial void LogRecovered(int count);
}
