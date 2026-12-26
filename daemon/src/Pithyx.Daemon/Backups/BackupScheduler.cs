using Pithyx.Daemon.Apps.Docker;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Backups;

/// <summary>
/// Starts the enabled jobs' runs and checks on their schedules (cron in the box's time zone) and tells administrators
/// about overdue jobs (D415). It sleeps until the next time something is due or a job changes. What the box missed while
/// it was off runs soon after the start, and a backup that failed for a reason that may pass is tried again (D438).
/// </summary>
public sealed partial class BackupScheduler(BackupJobService jobs, TimeProvider time, ILogger<BackupScheduler> logger) : BackgroundService
{
    /// <summary>The longest sleep, so a changed time zone or clock is seen within an hour.</summary>
    public static readonly TimeSpan MaxSleep = TimeSpan.FromHours(1);

    /// <summary>How long a check or a restore test waits when the job runs already.</summary>
    public static readonly TimeSpan BusyRetry = TimeSpan.FromMinutes(15);

    /// <summary>What is due when; <c>Tried</c> is the last retry that was started, so it is not started twice.</summary>
    private readonly Dictionary<(long Id, BackupRunKind Kind), (string Cron, DateTimeOffset Next, DateTimeOffset? Tried)> _next = [];
    private readonly Lock _wakeLock = new();
    private readonly SemaphoreSlim _ticking = new(1, 1);
    private CancellationTokenSource _wake = new();

    public override void Dispose()
    {
        _wake.Dispose();
        _ticking.Dispose();
        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        jobs.Changed += Wake;
        try
        {
            try
            {
                await jobs.RecoverAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogTickFailed(exception);
            }
            while (!stoppingToken.IsCancellationRequested)
            {
                CancellationToken wake;
                lock (_wakeLock)
                {
                    wake = _wake.Token;
                }
                var due = await TickAsync(stoppingToken);
                var sleep = due - time.GetUtcNow();
                sleep = sleep < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : sleep > MaxSleep ? MaxSleep : sleep;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, wake);
                try
                {
                    await Task.Delay(sleep, time, linked.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    lock (_wakeLock)
                    {
                        _wake.Dispose();
                        _wake = new CancellationTokenSource();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        finally
        {
            jobs.Changed -= Wake;
        }
    }

    /// <summary>Starts what is due now and returns when the next thing is due.</summary>
    public async Task<DateTimeOffset> TickAsync(CancellationToken cancellationToken)
    {
        await _ticking.WaitAsync(cancellationToken);
        var now = time.GetUtcNow();
        var due = now + MaxSleep;
        try
        {
            var schedules = await jobs.SchedulesAsync(cancellationToken);
            var seen = new HashSet<(long, BackupRunKind)>();
            foreach (var schedule in schedules)
            {
                foreach (var (kind, cron) in schedule.Cron)
                {
                    var key = (schedule.Id, kind);
                    seen.Add(key);
                    var retry = kind == BackupRunKind.Backup ? schedule.RetryAt : null;
                    var regular = CronSchedule.Parse(cron).Next(now, TimeZoneInfo.Local) ?? DateTimeOffset.MaxValue;
                    if (!_next.TryGetValue(key, out var entry) || entry.Cron != cron)
                    {
                        // The first look since the box started or the schedule changed.
                        var soon = now + BackupRetries.StartDelay;
                        var late = BackupRetries.Missed(cron, schedule.Since[kind], now, TimeZoneInfo.Local) || retry <= soon;
                        entry = (cron, late && soon < regular ? soon : regular, late ? retry : null);
                    }
                    if (retry is { } at && at != entry.Tried && at < entry.Next)
                    {
                        entry = (cron, at, at);
                    }
                    if (entry.Next <= now)
                    {
                        var started = await StartAsync(schedule.Id, kind, cancellationToken);
                        // A backup comes again soon; a check or test that meets a run would be gone for weeks, so it waits.
                        entry = (cron, started || kind == BackupRunKind.Backup ? regular : now + BusyRetry, entry.Tried);
                    }
                    _next[key] = entry;
                    due = entry.Next < due ? entry.Next : due;
                }
            }
            foreach (var key in _next.Keys.Where(key => !seen.Contains(key)).ToList())
            {
                _next.Remove(key);
            }
            if (await jobs.NotifyOverdueAsync(cancellationToken) is { } overdue && overdue < due)
            {
                due = overdue;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogTickFailed(exception);
            due = now + TimeSpan.FromMinutes(1);
        }
        finally
        {
            _ticking.Release();
        }
        return due;
    }

    private async Task<bool> StartAsync(long id, BackupRunKind kind, CancellationToken cancellationToken)
    {
        try
        {
            await jobs.StartAsync(id, kind, BackupRunTrigger.Schedule, cancellationToken);
            return true;
        }
        catch (PithyxException exception) when (exception.Code is ErrorCodes.BackupJobBusy or ErrorCodes.BackupJobNotFound)
        {
            LogSkipped(id, kind, exception.Code);
            return exception.Code != ErrorCodes.BackupJobBusy;
        }
    }

    private void Wake()
    {
        lock (_wakeLock)
        {
            _wake.Cancel();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduled {Kind} of backup job {JobId} skipped: {Reason}")]
    private partial void LogSkipped(long jobId, BackupRunKind kind, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "The backup scheduler failed; it tries again in a minute")]
    private partial void LogTickFailed(Exception exception);
}
