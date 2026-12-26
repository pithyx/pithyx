using System.Globalization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Files.Search;
using Pithyx.Daemon.Files.Thumbnails;
using Pithyx.Daemon.Hosting;

namespace Pithyx.Daemon.Files;

/// <summary>Files in shares: listings, downloads with range requests, streamed uploads, new folders and renames.</summary>
public static class FileEndpoints
{
    /// <summary>
    /// The policy of a user's file shown inline: it must never run with the desktop's origin, so no scripts and no
    /// plugins, also when its address is opened on its own.
    /// </summary>
    public const string InlinePolicy = "sandbox; default-src 'none'; img-src 'self' data:; media-src 'self'; style-src 'unsafe-inline'";

    private static readonly FileExtensionContentTypeProvider _types = new();

    public static IServiceCollection AddPithyxFiles(this IServiceCollection services)
    {
        services.AddSingleton<FolderCache>();
        services.AddSingleton<FileOwners>();
        services.AddSingleton<FileService>();
        services.AddSingleton<FileOperations>();
        services.AddSingleton<TrashService>();
        services.AddSingleton<PreviousVersions>();
        services.AddSingleton<RecentFiles>();
        services.AddSingleton(provider => RecentFiles.Definition(provider.GetRequiredService<RecentFiles>));
        services.AddHostedService<TrashCleanupService>();
        services.AddSingleton<FolderWatches>();
        services.AddSingleton(provider => FolderWatchPublisher.Definition(
            provider.GetRequiredService<FolderWatches>(),
            provider.GetRequiredService<Shares.ShareService>()));
        services.AddHostedService<FolderWatchPublisher>();
        // Folder shares outside a pool exist only on development machines (and in simulation, whose fixtures say dev).
        services.AddSingleton(provider => new ThumbnailCaches(
            provider.GetRequiredService<Storage.PoolInventory>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<DeploymentEnvironment>().Kind == DeploymentKind.Dev
                ? Path.Combine(provider.GetRequiredService<DaemonPaths>().CacheDirectory, ThumbnailCaches.Folder)
                : null));
        services.AddSingleton(provider => new SearchIndex(
            provider.GetRequiredService<Shares.ShareService>(),
            provider.GetRequiredService<Shares.ShareChanges>(),
            provider.GetRequiredService<Storage.PoolInventory>(),
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<DeploymentEnvironment>().Kind == DeploymentKind.Dev
                ? Path.Combine(provider.GetRequiredService<DaemonPaths>().CacheDirectory, SearchStore.Folder)
                : null,
            provider.GetRequiredService<ILogger<SearchIndex>>()));
        services.AddSingleton<FileSearch>();
        services.AddSingleton<ThumbnailService>();
        services.AddSingleton(provider => ThumbnailService.Definition(provider.GetRequiredService<Shares.ShareService>()));
        if (!BuildTimeDocument.IsGenerating)
        {
            services.AddHostedService(provider => provider.GetRequiredService<ThumbnailService>());
            services.AddHostedService(provider => provider.GetRequiredService<SearchIndex>());
        }
        return services;
    }

    public static void MapFileEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/files/operations", StartOperationAsync)
            .WithTags("Files")
            .WithName("StartFileOperation")
            .WithDescription(
                "Starts copying, moving or deleting as a job and answers 202 with it; follow it on jobs/<id>. Access is "
                + "checked now: read on the sources for copy, write on the sources for move and delete, write on the target. "
                + "Deleting moves to the share's recycle bin unless permanent is true. onConflict decides about names that exist in the target: fail (default), skip, "
                + "overwrite (folders are merged) or rename.");
        api.MapGet("/files/search", SearchAsync)
            .WithTags("Files")
            .WithName("SearchFiles")
            .WithDescription(
                "Files and folders whose name contains every word of q, ignoring case, in the shared folders the caller can read and the caller's own home "
                + "(other users' homes and Apps are not searched, also for administrators). The best matches come first: the whole name, then names that start "
                + $"with the search, then a word in the name. limit defaults to {FileSearch.DefaultLimit} (at most {FileSearch.MaxLimit}). Names only; "
                + "every hit is checked on disk, so size and modified are as the entry is now. complete is false while a place is still being indexed.");
        api.MapGet("/files/recent", ListRecentAsync)
            .WithTags("Files")
            .WithName("ListRecentFiles")
            .WithDescription(
                $"The signed-in user's recently opened files, newest first, at most {RecentFiles.Limit}. Files the user can no longer read "
                + "(access taken away, deleted or moved, pool locked or missing) are left out; size and modified are the file's as it is now.");
        api.MapPost("/files/recent", RecordRecentAsync)
            .WithTags("Files")
            .WithName("RecordRecentFile")
            .WithDescription("Records that the signed-in user opened a file they can read; opening it again moves it to the top of the list.");
        api.MapDelete("/files/recent", ClearRecentAsync)
            .WithTags("Files")
            .WithName("ClearRecentFiles")
            .WithDescription("Forgets the signed-in user's recently opened files.");
        var files = api.MapGroup("/files/{shareId:long}").WithTags("Files");
        files.MapGet("/list", ListAsync)
            .WithName("ListFolder")
            .WithDescription(
                "One page of a folder. Paths are relative to the share with / as separator; \".\" and \"..\" are refused. "
                + "sort is name (natural order, ignoring case), size or modified, order asc or desc; pass nextCursor as cursor for the next page. "
                + "query keeps only the entries whose name contains it, ignoring case, in this folder only; total then counts the matches. "
                + "Subscribe to topic for live changes of the folder.");
        files.MapGet("/entry", StatAsync).WithName("GetFileEntry");
        files.MapGet("/content", DownloadAsync)
            .WithName("DownloadFile")
            .WithDescription(
                "The file's content with range requests (206, 416), ETag and Last-Modified. Sent as an attachment unless "
                + "inline=true; always with Content-Security-Policy: sandbox, so a file is never run as part of the desktop.");
        files.MapPut("/content", UploadAsync)
            .WithName("UploadFile")
            .WithDescription(
                "Streams the request body into the file at path (the body is the raw content). The file appears only when the "
                + "body is complete. Fails with fs.entry.exists if the name is taken, unless overwrite=true.")
            .WithMetadata(new DisableRequestSizeLimitAttribute());
        files.MapPost("/folders", CreateFolderAsync).WithName("CreateFolder");
        files.MapGet("/trash", ListTrashAsync)
            .WithName("ListTrash")
            .WithDescription("The share's recycle bin, newest first, with the share's retention. Deleting a file or folder moves it here unless the delete is permanent.");
        files.MapPost("/trash/restore", RestoreTrashAsync)
            .WithName("RestoreTrash")
            .WithDescription("Starts a job that puts items back where they were, recreating missing folders. onConflict defaults to rename.");
        files.MapPost("/trash/delete", PurgeTrashAsync)
            .WithName("DeleteTrashItems")
            .WithDescription("Starts a job that deletes the given recycle bin items for good.");
        files.MapPost("/trash/empty", EmptyTrashAsync)
            .WithName("EmptyTrash")
            .WithDescription("Starts a job that deletes everything in the share's recycle bin for good.");
        api.MapPut("/shares/{shareId:long}/trash", SetTrashAsync)
            .WithTags("Shares")
            .RequireAuthorization(Policies.Admin)
            .WithName("SetShareTrash")
            .WithDescription("Administrators only. Days the recycle bin keeps deleted items (0 to 3650; 0 keeps them until emptied). Applies to items already in the bin.");
        files.MapGet("/versions", ListVersionsAsync)
            .WithName("ListFileVersions")
            .WithDescription(
                "Earlier versions of a file or folder from the snapshots of the share's dataset, newest first; also for an entry deleted since. "
                + "A file is listed once per distinct content and not while it equals the current file. Empty when the share is not on a ZFS dataset. Needs read access.");
        files.MapPost("/versions/restore", RestoreVersionAsync)
            .WithName("RestoreFileVersion")
            .WithDescription(
                "Starts a job that copies a version back: next to the current entry as \"name (version yyyy-MM-dd HH.mm UTC)\", or over it with overwrite=true "
                + "(files are replaced, folders merged). Needs read-write access.");
        files.MapPost("/thumbnails", ThumbnailsAsync)
            .WithName("RequestThumbnails")
            .WithDescription(
                "Which of the named entries of a folder have a thumbnail (JPEG, PNG, WebP and GIF by content). Answers at once and "
                + "renders nothing itself: missing thumbnails are queued and announced on the returned topic. Only ask for entries on screen.");
        files.MapGet("/thumbnail", ThumbnailAsync)
            .WithName("GetThumbnail")
            .WithDescription(
                "A cached WebP thumbnail of the file as it is now, with the same access check as its download; fs.thumbnail.not_found "
                + "when there is none (yet). v is the version from the thumbnail state and only makes the URL change with the file.");
        files.MapPost("/rename", RenameAsync)
            .WithName("RenameFileEntry")
            .WithDescription("Renames a file or folder within its folder. An existing name is never replaced (fs.entry.exists).");
    }

    private static async Task<Ok<IReadOnlyList<RecentFile>>> ListRecentAsync(RecentFiles recent, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await recent.ListAsync(context.User, cancellationToken));

    private static async Task<Ok<SearchResults>> SearchAsync(string? q, int? limit, FileSearch search, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await search.SearchAsync(context.User, q, limit, cancellationToken));

    private static async Task<NoContent> RecordRecentAsync(RecentFileRequest request, RecentFiles recent, HttpContext context, CancellationToken cancellationToken)
    {
        await recent.RecordAsync(context.User, request, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> ClearRecentAsync(RecentFiles recent, HttpContext context, CancellationToken cancellationToken)
    {
        await recent.ClearAsync(context.User, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<TrashPage>> ListTrashAsync(long shareId, string? cursor, int? limit, TrashService trash, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await trash.ListAsync(context.User, shareId, cursor, limit, cancellationToken));

    private static async Task<Accepted<Jobs.Job>> RestoreTrashAsync(long shareId, TrashItemsRequest request, FileOperations operations, HttpContext context, CancellationToken cancellationToken) =>
        Accepted(await operations.StartRestoreAsync(context.User, shareId, request, cancellationToken));

    private static async Task<Accepted<Jobs.Job>> PurgeTrashAsync(long shareId, TrashItemsRequest request, FileOperations operations, HttpContext context, CancellationToken cancellationToken) =>
        Accepted(await operations.StartPurgeAsync(context.User, shareId, request.Ids, cancellationToken));

    private static async Task<Accepted<Jobs.Job>> EmptyTrashAsync(long shareId, FileOperations operations, HttpContext context, CancellationToken cancellationToken) =>
        Accepted(await operations.StartPurgeAsync(context.User, shareId, null, cancellationToken));

    private static async Task<NoContent> SetTrashAsync(long shareId, TrashSettingsRequest request, TrashService trash, HttpContext context, CancellationToken cancellationToken)
    {
        await trash.SetRetentionAsync(context.User, shareId, request.RetentionDays, cancellationToken);
        return TypedResults.NoContent();
    }

    private static async Task<Ok<FileVersionList>> ListVersionsAsync(long shareId, string path, PreviousVersions versions, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await versions.ListAsync(context.User, shareId, path, cancellationToken));

    private static async Task<Accepted<Jobs.Job>> RestoreVersionAsync(long shareId, FileVersionRestoreRequest request, PreviousVersions versions, HttpContext context, CancellationToken cancellationToken) =>
        Accepted(await versions.StartRestoreAsync(context.User, shareId, request, cancellationToken));

    private static Accepted<Jobs.Job> Accepted(Jobs.Job job) => TypedResults.Accepted($"/api/jobs/{job.Id}", job);

    private static async Task<Accepted<Jobs.Job>> StartOperationAsync(FileOperationRequest request, FileOperations operations, HttpContext context, CancellationToken cancellationToken)
    {
        var job = await operations.StartAsync(context.User, request, cancellationToken);
        return TypedResults.Accepted($"/api/jobs/{job.Id}", job);
    }

    private static async Task<Ok<FolderPage>> ListAsync(
        long shareId,
        string? path,
        string? sort,
        string? order,
        int? limit,
        string? cursor,
        string? query,
        FileService files,
        HttpContext context,
        CancellationToken cancellationToken) =>
        TypedResults.Ok(await files.ListAsync(context.User, shareId, path, Parse(sort, FileSort.Name), Parse(order, SortOrder.Asc), limit, cursor, cancellationToken, query: query));

    // Query values are the same lowercase words as in JSON.
    private static T Parse<T>(string? value, T fallback) where T : struct, Enum =>
        value is null ? fallback : Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) && !char.IsAsciiDigit(value[0])
            ? parsed
            : throw new PithyxException(ErrorCodes.FsOperationInvalid);

    private static async Task<Ok<FileEntry>> StatAsync(long shareId, string path, FileService files, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await files.StatAsync(context.User, shareId, path, cancellationToken));

    private static async Task<FileStreamHttpResult> DownloadAsync(
        long shareId,
        string path,
        bool? inline,
        FileService files,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var (stream, stat, name) = await files.OpenReadAsync(context.User, shareId, path, cancellationToken);
        context.Response.RegisterForDispose(stream);
        var headers = context.Response.Headers;
        headers[HeaderNames.ContentSecurityPolicy] = InlinePolicy;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.CacheControl] = "private, no-cache";
        var disposition = new ContentDispositionHeaderValue(inline == true ? "inline" : "attachment");
        disposition.SetHttpFileName(name);
        headers[HeaderNames.ContentDisposition] = disposition.ToString();
        var type = inline == true ? InlineType(name) : "application/octet-stream";
        var tag = new EntityTagHeaderValue(string.Create(CultureInfo.InvariantCulture, $"\"{stat.Id}-{stat.Modified.UtcTicks:x}-{stat.Size:x}\""));
        return TypedResults.Stream(stream, type, fileDownloadName: null, lastModified: stat.Modified, entityTag: tag, enableRangeProcessing: true);
    }

    private static async Task<Ok<ThumbnailStates>> ThumbnailsAsync(long shareId, ThumbnailRequest request, ThumbnailService thumbnails, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await thumbnails.RequestAsync(context.User, shareId, request, cancellationToken));

    private static async Task<PhysicalFileHttpResult> ThumbnailAsync(
        long shareId,
        string path,
        string? size,
        string? v,
        ThumbnailService thumbnails,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        var found = await thumbnails.FindAsync(context.User, shareId, path, Parse(size, ThumbnailSize.Large), cancellationToken)
            ?? throw new PithyxException(ErrorCodes.FsThumbnailNotFound);
        var headers = context.Response.Headers;
        headers[HeaderNames.ContentSecurityPolicy] = "sandbox; default-src 'none'";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        // Checked again on every use: after access is taken away, a cached copy must not be shown.
        headers[HeaderNames.CacheControl] = "private, no-cache";
        return TypedResults.PhysicalFile(found.File, "image/webp", entityTag: new EntityTagHeaderValue($"\"{found.Version}\""));
    }

    /// <summary>
    /// The type a file is shown inline as. Images, PDF, audio and video keep theirs (SVG only ever renders inside the
    /// sandbox policy, which blocks its scripts); every text type, HTML and XML included, is plain text, so a page
    /// in a share is shown as its source and never rendered; anything else stays a download.
    /// </summary>
    public static string InlineType(string name)
    {
        if (!_types.TryGetContentType(name, out var type))
        {
            return "application/octet-stream";
        }
        if (type.StartsWith("image/", StringComparison.Ordinal) || type.StartsWith("audio/", StringComparison.Ordinal)
            || type.StartsWith("video/", StringComparison.Ordinal) || type == "application/pdf")
        {
            return type;
        }
        return type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml" or "application/javascript"
            || type.EndsWith("+xml", StringComparison.Ordinal)
            ? "text/plain; charset=utf-8"
            : "application/octet-stream";
    }

    private static async Task<Created<FileEntry>> UploadAsync(
        long shareId,
        string path,
        bool? overwrite,
        FileService files,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        // Uploads have no size limit of their own; the pool's free space is the limit.
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = null;
        }
        var entry = await files.UploadAsync(context.User, shareId, path, context.Request.Body, context.Request.ContentLength, overwrite == true, cancellationToken);
        return TypedResults.Created((string?)null, entry);
    }

    private static async Task<Created<FileEntry>> CreateFolderAsync(long shareId, NewFolderRequest request, FileService files, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Created((string?)null, await files.CreateFolderAsync(context.User, shareId, request.Path, cancellationToken));

    private static async Task<Ok<FileEntry>> RenameAsync(long shareId, RenameRequest request, FileService files, HttpContext context, CancellationToken cancellationToken) =>
        TypedResults.Ok(await files.RenameAsync(context.User, shareId, request.Path, request.Name, cancellationToken));
}
