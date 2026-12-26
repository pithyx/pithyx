using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Net.Http.Headers;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files;

namespace Pithyx.Daemon.Backups;

/// <summary>The backup app's API (#392, D414). Administrators only.</summary>
public static class BackupEndpoints
{
    public static IServiceCollection AddPithyxBackups(this IServiceCollection services, BackupBrowserOptions browse, BackupSmbOptions shares) =>
        services.AddSingleton<BackupSsh>()
            .AddSingleton(shares)
            .AddSingleton<BackupSmb>()
            .AddHostedService(provider => provider.GetRequiredService<BackupSmb>())
            .AddSingleton<BackupTargetAccess>()
            .AddSingleton<BackupTargetService>()
            .AddSingleton<BackupRestic>()
            .AddSingleton(browse)
            .AddSingleton<BackupBrowser>()
            .AddHostedService(provider => provider.GetRequiredService<BackupBrowser>())
            .AddSingleton<BackupApps>()
            .AddSingleton<BackupJobService>()
            .AddSingleton<BackupScheduler>()
            .AddHostedService(provider => provider.GetRequiredService<BackupScheduler>());

    public static void MapBackupTargetEndpoints(this RouteGroupBuilder api)
    {
        var targets = api.MapGroup("/backups/targets").WithTags("Backups").RequireAuthorization(Policies.Admin);
        targets.MapGet("", async Task<Ok<BackupTargetList>> (BackupTargetService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ListAsync(cancellationToken)))
            .WithName("ListBackupTargets")
            .WithDescription("Administrators only. Every backup target with its confirmed host key, the public half of its SSH key and its last connection test.");
        targets.MapPost("/host-keys", async Task<Ok<BackupHostKeyScan>> (BackupHostKeyScanRequest request, BackupTargetService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ScanAsync(request, cancellationToken)))
            .WithName("ScanBackupHostKeys")
            .WithDescription("Administrators only. Reads the host keys the server offers, with their SHA-256 fingerprints, for the administrator to compare before a target is saved. Nothing is stored.");
        targets.MapPost("", async Task<Created<BackupTarget>> (BackupTargetRequest request, BackupTargetService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                var target = await service.CreateAsync(context.User, request, cancellationToken);
                return TypedResults.Created($"/api/backups/targets/{target.Id}", target);
            })
            .WithName("CreateBackupTarget")
            .WithDescription("Administrators only. Saves a target with the host key the administrator confirmed and makes its own SSH key; its public half goes into the server's authorized_keys. With password the box adds it there itself (one SFTP sign-in, the password is not stored; backup.target.password_refused and nothing saved when it fails) and tests the connection. With kind smb a shared folder: share and password are required, the target is saved only after a test that passed, and the password is stored.");
        targets.MapPut("/{id:long}", async Task<Ok<BackupTarget>> (long id, BackupTargetRequest request, BackupTargetService service, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.UpdateAsync(context.User, id, request, cancellationToken)))
            .WithName("UpdateBackupTarget")
            .WithDescription("Administrators only. Changes a target. A new host or port needs the new server's confirmed host key; the SSH key stays. For an smb target a new host, port or user needs the password again; otherwise it stays when left out.");
        targets.MapPut("/{id:long}/host-key", async Task<Ok<BackupTarget>> (long id, BackupHostKeyRequest request, BackupTargetService service, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SetHostKeyAsync(context.User, id, request, cancellationToken)))
            .WithName("SetBackupTargetHostKey")
            .WithDescription("Administrators only. Pins a new host key after the administrator compared its fingerprint, for example after the server was reinstalled.");
        targets.MapGet("/{id:long}/repositories", async Task<Ok<BackupRepositoryList>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.RepositoriesAsync(id, cancellationToken)))
            .WithName("ListBackupRepositories")
            .WithDescription("Administrators only. Signs in to the target and looks for backups there, of this box or another, at most two folders below the target's path. One is opened with its key by a new job with existingKey, which may have no folders while it is switched off.");
        targets.MapPost("/{id:long}/test", async Task<Ok<BackupTarget>> (long id, BackupTargetService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.TestAsync(id, cancellationToken)))
            .WithName("TestBackupTarget")
            .WithDescription("Administrators only. Signs in to the target with its key, creates its folder if missing, writes and removes a test file, and keeps the outcome in lastTest.");
        targets.MapPost("/{id:long}/authorize", async Task<Ok<BackupTarget>> (long id, BackupTargetPassword request, BackupTargetService service, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.AuthorizeAsync(context.User, id, request, cancellationToken)))
            .WithName("AuthorizeBackupTarget")
            .WithDescription("Administrators only. Signs in to the target once with the user's password over SFTP, adds the target's public key to authorized_keys if it is missing, and tests the connection. The password is not stored or logged. backup.target.password_refused says whether it was wrong or the server takes none.");
        targets.MapDelete("/{id:long}", async Task<NoContent> (long id, BackupTargetService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                await service.DeleteAsync(context.User, id, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("DeleteBackupTarget")
            .WithDescription("Administrators only. Removes the target and its SSH key. The public key stays in the server's authorized_keys until it is removed there. Refused with backup.target.in_use while jobs use it.");
    }

    public static void MapBackupJobEndpoints(this RouteGroupBuilder api)
    {
        var backups = api.MapGroup("/backups").WithTags("Backups").RequireAuthorization(Policies.Admin);
        backups.MapGet("/sources", async Task<Ok<BackupSourceList>> (BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SourcesAsync(cancellationToken)))
            .WithName("ListBackupSources")
            .WithDescription("Administrators only. Every shared folder and home, and whether a job can back it up: only datasets of a pool can be backed up from a snapshot. Also every installed app, whose data a versioned backup can hold.");
        backups.MapGet("/runs", async Task<Ok<BackupRunList>> (BackupJobService service, CancellationToken cancellationToken, long? jobId, string? kind, string? state, DateTimeOffset? since, DateTimeOffset? until, long? before, int? limit) =>
                TypedResults.Ok(await service.HistoryAsync(new BackupRunQuery(jobId, Filter<BackupRunKind>(kind), Filter<BackupRunState>(state), since, until, before, limit ?? 200), cancellationToken)))
            .WithName("ListBackupHistory")
            .WithDescription("Administrators only. The runs and checks of every job (or of jobId), newest first, optionally only of one kind, one state (the values of kind and state in a run), started at or after since and before until; before is the id of the last run of the previous page. At most limit (default 200, up to 2000).");
        backups.MapGet("/days", async Task<Ok<BackupDayList>> (BackupJobService service, CancellationToken cancellationToken, string? from, string? to) =>
                TypedResults.Ok(await service.DaysAsync(from, to, cancellationToken)))
            .WithName("ListBackupDays")
            .WithDescription("Administrators only. The runs and checks of every job per day in the box's time zone (each with its start and end in UTC) from from to to (yyyy-MM-dd, both included, at most 400 days; left out, the last 30 days): how many succeeded, had warnings or failed, how many jobs ran and how many of them without a failure, the bytes added, and what the repositories took on their targets at the end of the day.");
        var jobs = backups.MapGroup("/jobs");
        jobs.MapGet("", async Task<Ok<BackupJobList>> (BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ListAsync(cancellationToken)))
            .WithName("ListBackupJobs")
            .WithDescription("Administrators only. Every backup job with its settings, next times, last run, last check and whether it is overdue. Repository keys are never returned.");
        jobs.MapGet("/{id:long}", async Task<Ok<BackupJob>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetAsync(id, cancellationToken)))
            .WithName("GetBackupJob")
            .WithDescription("Administrators only. One backup job, as in the list.");
        jobs.MapPost("", async Task<Created<BackupJobCreated>> (BackupJobCreateRequest request, BackupJobService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                var created = await service.CreateAsync(context.User, request, cancellationToken);
                return TypedResults.Created($"/api/backups/jobs/{created.Job.Id}", created);
            })
            .WithName("CreateBackupJob")
            .WithDescription("Administrators only. Makes the job's restic repository on the target with a new key, returned only in this answer, or connects to an existing repository with existingKey.");
        jobs.MapPut("/{id:long}", async Task<Ok<BackupJob>> (long id, BackupJobSettings request, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.UpdateAsync(id, request, cancellationToken)))
            .WithName("UpdateBackupJob")
            .WithDescription("Administrators only. Changes what a job backs up and when; its target, repository and key stay.");
        jobs.MapDelete("/{id:long}", async Task<NoContent> (long id, BackupJobService service, HttpContext context, CancellationToken cancellationToken, bool? data) =>
            {
                await service.DeleteAsync(context.User, id, cancellationToken, data == true);
                return TypedResults.NoContent();
            })
            .WithName("DeleteBackupJob")
            .WithDescription("Administrators only. Deletes the job, its runs and its key. The repository stays on the target; without the key nobody can read it. A server backup's folder stays in its shared folder with its versions, unless data=true destroys it with them.");
        var pulls = backups.MapGroup("/pulls");
        pulls.MapPost("", async Task<Created<BackupJobCreated>> (BackupPullCreateRequest request, BackupJobService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                var created = await service.CreatePullAsync(context.User, request, cancellationToken);
                return TypedResults.Created($"/api/backups/jobs/{created.Job.Id}", created);
            })
            .WithName("CreateBackupPull")
            .WithDescription("Administrators only. Makes a server backup (#396): its folder in the shared folder as a dataset of its own, given the shared folder's owner, mode and ACL, which rsync over SSH fills from the server on its schedule. The server is a backup target of the purpose server. The answer's key is always null.");
        pulls.MapPut("/{id:long}", async Task<Ok<BackupJob>> (long id, BackupPullUpdateRequest request, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.UpdatePullAsync(id, request, cancellationToken)))
            .WithName("UpdateBackupPull")
            .WithDescription("Administrators only. Changes what a server backup pulls and when; its server and its folder stay (shareId and folder are ignored).");
        var mirrors = backups.MapGroup("/mirrors");
        mirrors.MapPost("", async Task<Created<BackupJobCreated>> (BackupMirrorCreateRequest request, BackupJobService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                var created = await service.CreateMirrorAsync(context.User, request, cancellationToken);
                return TypedResults.Created($"/api/backups/jobs/{created.Job.Id}", created);
            })
            .WithName("CreateBackupMirror")
            .WithDescription("Administrators only. Makes a mirror (#397): its folder on the target over SFTP, then checks that rsync runs there over SSH (backup.target.rsync_missing for a target that offers only SFTP). Each run copies the folders from their snapshots with rsync, below the shared folder's or home's name, without versions. The answer's key is always null.");
        mirrors.MapPut("/{id:long}", async Task<Ok<BackupJob>> (long id, BackupMirrorUpdateRequest request, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.UpdateMirrorAsync(id, request, cancellationToken)))
            .WithName("UpdateBackupMirror")
            .WithDescription("Administrators only. Changes what a mirror copies and when, and whether deletions on the box reach the copy; its target and folder stay.");
        jobs.MapGet("/{id:long}/runs", async Task<Ok<BackupRunList>> (long id, BackupJobService service, CancellationToken cancellationToken, int? limit) =>
                TypedResults.Ok(await service.RunsAsync(id, limit ?? 50, cancellationToken)))
            .WithName("ListBackupRuns")
            .WithDescription("Administrators only. The job's runs and checks, newest first, at most limit (default 50, up to 500).");
        jobs.MapPost("/{id:long}/run", async Task<Accepted<Jobs.Job>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
            {
                var job = await service.StartAsync(id, BackupRunKind.Backup, BackupRunTrigger.Manual, cancellationToken);
                return TypedResults.Accepted($"/api/jobs/{job.Id}", job);
            })
            .WithName("RunBackupJob")
            .WithDescription("Administrators only. Starts a run now as a box job; its progress is in the job's topic and it is cancelled through the jobs API. Refused with backup.job.busy while a run or check goes on.");
        jobs.MapPost("/{id:long}/check", async Task<Accepted<Jobs.Job>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
            {
                var job = await service.StartAsync(id, BackupRunKind.Check, BackupRunTrigger.Manual, cancellationToken);
                return TypedResults.Accepted($"/api/jobs/{job.Id}", job);
            })
            .WithName("CheckBackupJob")
            .WithDescription("Administrators only. Starts the integrity check of the job's repository now as a box job, reading back the job's share of the data. For a mirror it compares the copy with the originals by content and copies damaged files again, a warning with backup.mirror.repaired.");
        jobs.MapPost("/{id:long}/test", async Task<Accepted<Jobs.Job>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
            {
                var job = await service.StartAsync(id, BackupRunKind.Test, BackupRunTrigger.Manual, cancellationToken);
                return TypedResults.Accepted($"/api/jobs/{job.Id}", job);
            })
            .WithName("TestBackupJob")
            .WithDescription("Administrators only. Starts a restore test of a box backup now as a box job: restores the newest version from the target without the box's cache into a private folder of the pool, portion by portion, compares it with the originals that did not change since and removes it. At most the job's testLimitGib, going on where the last test stopped. Fails with backup.test.failed when a file does not come back as it was.");
        jobs.MapPost("/{id:long}/repair", async Task<Accepted<Jobs.Job>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
            {
                var job = await service.StartAsync(id, BackupRunKind.Repair, BackupRunTrigger.Manual, cancellationToken);
                return TypedResults.Accepted($"/api/jobs/{job.Id}", job);
            })
            .WithName("RepairBackupJob")
            .WithDescription("Administrators only. Repairs a damaged repository now as a box job: puts its config and key files back from the box's copy when needed, reads everything back once, removes damaged data and backs up again, which heals the older versions as far as the box still has their files. Ends as a warning with backup.repair.incomplete when places in older versions stay damaged.");
        jobs.MapGet("/{id:long}/versions", async Task<Ok<BackupVersionList>> (long id, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.VersionsAsync(id, cancellationToken)))
            .WithName("ListBackupVersions")
            .WithDescription("Administrators only. The versions in the job's repository, newest first, as the box saw them after its last run or change: size, files, what each added, why the retention kept it, whether it is protected, and for the newest the files that changed against the one before (at most 100). Reads nothing from the target.");
        jobs.MapPut("/{id:long}/versions/{versionId:long}/protection", async Task<Ok<BackupVersion>> (long id, long versionId, BackupVersionProtection request, BackupJobService service, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ProtectAsync(context.User, id, versionId, request.Protected, cancellationToken)))
            .WithName("ProtectBackupVersion")
            .WithDescription("Administrators only. Protects a version so the retention never deletes it, or releases it again (restic's tag pithyx-protected). Refused with backup.job.busy while a run or check goes on.");
        jobs.MapPost("/{id:long}/browse", async Task<NoContent> (long id, BackupJobService service, CancellationToken cancellationToken) =>
            {
                await service.BrowseAsync(id, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("BrowseBackupJob")
            .WithDescription("Administrators only. A server backup needs no session and this only checks that its folder is there. Opens a box backup's repository for browsing, or keeps an open session for another ten minutes: reads its versions again and mounts it read-only on the box. A session ends ten minutes after its last request and before a run, a check or a change of a version; reading then answers backup.browse.closed. Refused with backup.job.busy while a run or check goes on.");
        jobs.MapGet("/{id:long}/versions/{versionId:long}/files", async Task<Ok<BackupFileList>> (long id, long versionId, string? path, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ReadVersionsAsync(id, () => service.FilesAsync(id, versionId, path, cancellationToken))))
            .WithName("ListBackupVersionFiles")
            .WithDescription("Administrators only. A folder of a version (path as the shared folder's or home's name and the path below it; empty for the folders the version holds), each entry marked added or modified against the version before. A box backup needs a browse session.");
        jobs.MapGet("/{id:long}/history", async Task<Ok<BackupFileHistory>> (long id, string path, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ReadVersionsAsync(id, () => service.HistoryAsync(id, path, cancellationToken))))
            .WithName("GetBackupFileHistory")
            .WithDescription("Administrators only. A file or folder in every version of the job, newest first, with size, time, owner and mode, and as it is on the box now. A box backup needs a browse session.");
        jobs.MapGet("/{id:long}/names", async Task<Ok<BackupNameResults>> (long id, string q, BackupJobService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.SearchNamesAsync(id, q, cancellationToken)))
            .WithName("SearchBackupNames")
            .WithDescription("Administrators only. The files and folders in every version of a box backup whose names contain every word of q (at most 200 characters), with the newest version that has each and since when it is gone. Reads an index of names each run adds its version to, so it needs no browse session and no connection to the target; complete is false until the next run read the names of every version.");
        jobs.MapGet("/{id:long}/versions/{versionId:long}/content", DownloadAsync)
            .WithName("DownloadBackupVersionEntry")
            .WithDescription("Administrators only. A file of a version, or a folder as a zip of its files and folders (symlinks and devices left out). With inline=true a file is sent for a preview, with range requests (206, 416): images, PDF and text inline (every text type, HTML and XML included, as plain text), everything else still as an attachment; always with Content-Security-Policy: sandbox. Logged, a preview once per file until nobody looked at it for ten minutes. A box backup needs a browse session.");
        jobs.MapPost("/{id:long}/restore", async Task<Accepted<Jobs.Job>> (long id, BackupRestoreRequest request, BackupJobService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                var job = await service.RestoreAsync(context.User, id, request, cancellationToken);
                return TypedResults.Accepted($"/api/jobs/{job.Id}", job);
            })
            .WithName("RestoreBackupVersion")
            .WithDescription("Administrators only. Restores files and folders of a version as a box job of the caller: where they were (with the folders above them) or into a folder, with owners, modes, ACLs and times. Folders in place are merged; a file in place is kept next to the restored one (keepBoth, the restored one named after the version's time), replaced (overwrite) or left (skip). With server, the entries of a server backup go back onto the server with that user's password, which is not stored; a file replaced there stays with .before-restore-<time> behind its name. Logged. Refused with backup.job.busy while a run or check goes on.");
        jobs.MapPost("/{id:long}/key", RevealKeyAsync)
            .WithName("RevealBackupJobKey")
            .WithDescription("Administrators only. The job's repository key, for an administrator who lost the copy shown at creation. Needs the password again and, with two-factor sign-in on, a current authenticator code; failures count like failed sign-ins. Logged without the key.");
    }

    private static async Task<Ok<BackupJobKey>> RevealKeyAsync(
        long id,
        StepUpRequest request,
        BackupJobService service,
        AuthService auth,
        LoginRateLimiter limiter,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var username = context.User.Identity?.Name ?? "";
        limiter.EnsureAllowed(context, username);
        await AuthEndpoints.CountFailuresAsync(limiter, context, username, async () =>
        {
            await auth.ConfirmStepUpAsync(CurrentUser.Id(context.User), request.Password, request.TotpCode, cancellationToken);
            return true;
        });
        return TypedResults.Ok(await service.RevealKeyAsync(context.User, id, cancellationToken));
    }

    private static async Task<IResult> DownloadAsync(long id, long versionId, string path, bool? inline, BackupJobService service, HttpContext context, CancellationToken cancellationToken)
    {
        var (handle, stat, name) = await service.ReadVersionsAsync(id, () => service.OpenVersionEntryAsync(context.User, id, versionId, path, inline == true, cancellationToken));
        var headers = context.Response.Headers;
        // A file from a backup must never run with the desktop's origin.
        headers[HeaderNames.ContentSecurityPolicy] = "sandbox; default-src 'none'";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.CacheControl] = "private, no-store";
        if (stat.Kind == FsKind.Folder)
        {
            context.Response.RegisterForDispose(handle);
            return TypedResults.Stream(output => BackupJobService.WriteZipAsync(handle, name, output, cancellationToken), "application/zip", name + ".zip");
        }
        var stream = new FileStream(handle, FileAccess.Read, 1, isAsync: false);
        context.Response.RegisterForDispose(stream);
        if (inline != true)
        {
            return TypedResults.Stream(stream, "application/octet-stream", name, lastModified: stat.Modified);
        }
        var type = PreviewType(name);
        headers[HeaderNames.ContentSecurityPolicy] = FileEndpoints.InlinePolicy;
        var disposition = new ContentDispositionHeaderValue(type is null ? "attachment" : "inline");
        disposition.SetHttpFileName(name);
        headers[HeaderNames.ContentDisposition] = disposition.ToString();
        return TypedResults.Stream(stream, type ?? "application/octet-stream", lastModified: stat.Modified, enableRangeProcessing: true);
    }

    /// <summary>The type a file of a version is previewed as, or null for what stays a download, audio and video included.</summary>
    private static string? PreviewType(string name) => FileEndpoints.InlineType(name) switch
    {
        var type when type.StartsWith("image/", StringComparison.Ordinal) || type.StartsWith("text/plain", StringComparison.Ordinal) || type == "application/pdf" => type,
        _ => null,
    };

    // Query values are the lowercase names the API returns; the default binding would want the C# names.
    private static T? Filter<T>(string? value) where T : struct, Enum =>
        value is null ? null
        : Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && !char.IsAsciiDigit(value[0]) ? parsed
        : throw new PithyxException(ErrorCodes.RequestBodyInvalid);
}
