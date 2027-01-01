using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Errors;
using Pithyx.Daemon.Hosting;
using Pithyx.Daemon.Jobs;
using Pithyx.Daemon.Logs;

namespace Pithyx.Daemon.Containers;

/// <summary>Compose projects and containers (#522, D447), for administrators.</summary>
public static class ContainerEndpoints
{
    /// <param name="services">The daemon's services; the store apps, which bring Docker, are added next to them.</param>
    /// <param name="runtime">Where the shared folders of running projects are mounted.</param>
    /// <param name="compose">Where a Compose file lies while it is checked.</param>
    public static IServiceCollection AddPithyxContainers(this IServiceCollection services, ProjectRuntimeOptions runtime, ComposeConfigOptions compose)
    {
        services.AddSingleton(runtime);
        services.AddSingleton(compose);
        services.AddSingleton<ComposeConfig>();
        services.AddSingleton<ContainerStates>();
        services.AddSingleton<ProjectRegistry>();
        services.AddSingleton<ProjectStorage>();
        services.AddSingleton<ProjectRuntime>();
        services.AddSingleton<ContainerWatcher>();
        services.AddSingleton<ProjectSupervisor>();
        services.AddSingleton<ContainerOverviews>();
        services.AddSingleton(provider => provider.GetRequiredService<ContainerOverviews>().Definition());
        services.AddSingleton(provider => ContainerUsageMonitor.Definition(provider.GetRequiredService<ContainerUsageSampler>()));
        services.AddSingleton<ContainerUsageSampler>();
        services.AddSingleton<ContainerOutputs>();
        services.AddSingleton(_ => ContainerOutputs.Definition);
        services.AddSingleton<ContainerTerminals>();
        services.AddSingleton<ProjectIcons>();
        services.AddSingleton<ProjectService>();
        if (!BuildTimeDocument.IsGenerating)
        {
            services.AddHostedService(provider => provider.GetRequiredService<ContainerWatcher>());
            services.AddHostedService(provider => provider.GetRequiredService<ProjectSupervisor>());
            services.AddHostedService<ContainerChangePublisher>();
            services.AddHostedService<ContainerUsageMonitor>();
            services.AddHostedService(provider => provider.GetRequiredService<ContainerOutputs>());
        }
        return services;
    }

    public static void MapContainerEndpoints(this RouteGroupBuilder api)
    {
        var containers = api.MapGroup("/containers").WithTags("Containers").RequireAuthorization(Policies.Admin);
        containers.MapGet("", (ContainerOverviews overviews) => TypedResults.Ok(overviews.Current()))
            .WithName("ListContainers")
            .WithDescription("Administrators only. Every Compose project with its state and every container on the box, also those of store apps (appId). The topic containers carries the same and its changes.");
        containers.MapPut("/settings", async Task<NoContent> (ContainerSettings request, ProjectRegistry projects, CancellationToken cancellationToken) =>
            {
                ArgumentNullException.ThrowIfNull(request);
                await projects.SetSettingsAsync(request, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("SetContainerSettings")
            .WithDescription("Administrators only. Whether the app also shows the containers the box runs by itself (those of the store apps). They are in the list and the topic either way. outputMb is how much output a container keeps whose project says nothing about it.");
        containers.MapPost("/projects/check", async Task<Ok<ProjectCheck>> (ProjectCheckRequest request, ProjectService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CheckAsync(request, cancellationToken)))
            .WithName("CheckContainerProject")
            .WithDescription("Administrators only. Reads a Compose file with its .env without saving anything: its services, the rights it asks for beyond the isolation with their risk tier, the shared folders it mounts and the variables without a value.");
        containers.MapPost("/projects", async Task<Accepted<Job>> (CreateProjectRequest request, ProjectService service, StepUps stepUps, HttpContext context, CancellationToken cancellationToken) =>
            {
                ArgumentNullException.ThrowIfNull(request);
                await StepUpAsync(stepUps, context, request.Password, request.TotpCode, cancellationToken);
                return Started(await service.CreateAsync(context.User, request, cancellationToken));
            })
            .WithName("CreateContainerProject")
            .WithDescription("Administrators only. Creates a project from a Compose file as a job, whose result names its id, and starts it unless start is false. The first app or project needs pool. Every right the file asks for must be in rights (containers.project.rights_required otherwise); high and critical ones need a step-up (password, or one of this session made in the last five minutes), a critical one also the project's name in confirmCritical.");
        containers.MapGet("/projects/{id:long}", async Task<Ok<ProjectDetails>> (long id, ProjectService service, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.DetailsAsync(id, cancellationToken)))
            .WithName("GetContainerProject")
            .WithDescription("Administrators only. A project with its Compose file, its .env and its folder on the box.");
        containers.MapPut("/projects/{id:long}", async Task<Accepted<Job>> (long id, UpdateProjectRequest request, ProjectService service, StepUps stepUps, HttpContext context, CancellationToken cancellationToken) =>
            {
                ArgumentNullException.ThrowIfNull(request);
                await StepUpAsync(stepUps, context, request.Password, request.TotpCode, cancellationToken);
                return Started(await service.UpdateAsync(context.User, id, request, cancellationToken));
            })
            .WithName("UpdateContainerProject")
            .WithDescription("Administrators only. Replaces a project's Compose file, .env and settings as a job; a project that should run applies them at once, and only containers that changed are made again. Rights the project does not hold yet ask for the same consent as at its creation.");
        containers.MapPost("/projects/{id:long}/start", async Task<Accepted<Job>> (long id, ProjectService service, HttpContext context, CancellationToken cancellationToken) =>
                Started(await service.StartProjectAsync(context.User, id, cancellationToken)))
            .WithName("StartContainerProject")
            .WithDescription("Administrators only. Starts a project as a job: downloads missing images, then makes and starts its containers. It starts again with the box from then on.");
        containers.MapPost("/projects/{id:long}/stop", async Task<Accepted<Job>> (long id, ProjectService service, HttpContext context, CancellationToken cancellationToken) =>
                Started(await service.StopProjectAsync(context.User, id, cancellationToken)))
            .WithName("StopContainerProject")
            .WithDescription("Administrators only. Stops a project's containers as a job; they stay with their output, and the project stays stopped when the box restarts.");
        containers.MapPost("/projects/{id:long}/restart", async Task<Accepted<Job>> (long id, ProjectService service, HttpContext context, CancellationToken cancellationToken) =>
                Started(await service.RestartProjectAsync(context.User, id, cancellationToken)))
            .WithName("RestartContainerProject")
            .WithDescription("Administrators only. Stops a project and starts it again as a job.");
        containers.MapDelete("/projects/{id:long}", async Task<Accepted<Job>> (long id, [FromQuery] string data, ProjectService service, HttpContext context, CancellationToken cancellationToken) =>
            {
                if (!(data is "keep" or "delete" && Enum.TryParse<ProjectDataChoice>(data, ignoreCase: true, out var choice)))
                {
                    throw new PithyxException(ErrorCodes.RequestBodyInvalid);
                }
                return Started(await service.RemoveAsync(context.User, id, choice, cancellationToken));
            })
            .WithName("RemoveContainerProject")
            .WithDescription("Administrators only. Removes a project with its containers and networks as a job: data=keep leaves its files and volumes on the app pool for a later project with the same name, data=delete destroys them with every snapshot. Shared folders are never touched.");
        containers.MapGet("/projects/{id:long}/icon", IconAsync)
            .WithName("GetContainerProjectIcon")
            .WithDescription("Administrators only. The picture of a project (the address in its icon), served so that nothing in it can run or load anything.");
        containers.MapPut("/projects/{id:long}/icon", async Task<NoContent> (long id, ProjectIcons icons, HttpContext context, CancellationToken cancellationToken) =>
            {
                await icons.SetPictureAsync(id, context.Request.Body, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("UploadContainerProjectIcon")
            .WithDescription("Administrators only. Shows a project with a picture, the raw body: PNG, JPEG, WebP, GIF, ICO or SVG, at most 512 KB.");
        containers.MapPut("/projects/{id:long}/icon/symbol", async Task<NoContent> (long id, ProjectSymbolRequest request, ProjectIcons icons, CancellationToken cancellationToken) =>
            {
                ArgumentNullException.ThrowIfNull(request);
                await icons.SetSymbolAsync(id, request.Symbol, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("SetContainerProjectSymbol")
            .WithDescription("Administrators only. Shows a project with one of the desktop's symbols, or with null the default; its picture goes.");
        containers.MapPost("/projects/{id:long}/icon/fetch", async Task<NoContent> (long id, ProjectIcons icons, CancellationToken cancellationToken) =>
            {
                await icons.FetchAsync(id, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("FetchContainerProjectIcon")
            .WithDescription("Administrators only. Takes the icon the project's web interface names, asked on the published ports of its running containers and nowhere else.");
        containers.MapGet("/{containerId}/output", async (
                string containerId,
                ContainerOutputs outputs,
                CancellationToken cancellationToken,
                [FromQuery] DateTimeOffset? before = null,
                [FromQuery] string[]? level = null,
                [FromQuery] string? search = null,
                [FromQuery] int? limit = null) =>
                TypedResults.Ok(await outputs.PageAsync(containerId, before, search, LogEndpoints.Levels(level), limit ?? 500, cancellationToken)))
            .WithName("GetContainerOutput")
            .WithDescription("Administrators only. What a container wrote, oldest first: the newest lines before the time before (or the newest of all) that match level (repeat for several: debug, info, warn, error) and search (text in the line). limit is 1 to 2000 (default 500); more says whether older lines match too. New lines arrive on the topic containers/output/<id>.");
        containers.MapDelete("/{containerId}/output", async Task<NoContent> (string containerId, ContainerOutputs outputs, CancellationToken cancellationToken) =>
            {
                await outputs.ClearAsync(containerId, cancellationToken);
                return TypedResults.NoContent();
            })
            .WithName("ClearContainerOutput")
            .WithDescription("Administrators only. Hides everything a container wrote up to now, for every administrator. Docker drops the lines by itself when newer ones need the space; the Log Center keeps what it took.");
        containers.MapGet("/{containerId}/output/file", (string containerId, ContainerStates states, ContainerOutputs outputs, TimeProvider time, HttpContext context) =>
            {
                var container = states.Find(containerId) ?? throw ContainerOutputs.NotFound(containerId);
                return TypedResults.Stream(
                    stream => outputs.WriteTextAsync(container.Id, stream, context.RequestAborted),
                    "text/plain; charset=utf-8",
                    FormattableString.Invariant($"{container.Name}-{time.GetUtcNow():yyyyMMdd-HHmmss}.log"));
            })
            .WithName("DownloadContainerOutput")
            .WithDescription("Administrators only. Everything Docker still holds of a container's output as a text file, a line with its time each.");
        containers.MapPost("/{containerId}/terminals", async Task<Ok<TerminalTicket>> (string containerId, OpenTerminalRequest request, ContainerTerminals terminals, HttpContext context, CancellationToken cancellationToken) =>
                TypedResults.Ok(await terminals.PrepareAsync(context, containerId, request, cancellationToken)))
            .WithName("OpenContainerTerminal")
            .WithDescription("Administrators only. Prepares a terminal in a running container and answers with a ticket for one WebSocket to /ws/containers/terminal?pithyx-ticket=<ticket> within 30 seconds, from the same session. Binary messages are keys and output, text messages are JSON: the client sends {type: resize, columns, rows}, the box sends {type: exit, exitCode} before it closes. Containers of store apps and of projects with a high or critical right need a step-up (password, or one of this session made in the last five minutes). Every opened terminal is in the audit log.");
        foreach (var (action, name, description) in new[]
        {
            ("start", "StartContainer", "Starts a container as a job."),
            ("stop", "StopContainer", "Stops a container as a job; it gets 30 seconds to end by itself. Its project keeps whether it should run, so its next start brings the container back."),
            ("restart", "RestartContainer", "Stops a container and starts it again as a job."),
        })
        {
            containers.MapPost("/{containerId}/" + action, async Task<Accepted<Job>> (string containerId, ProjectService service, HttpContext context, CancellationToken cancellationToken) =>
                    Started(await service.ControlAsync(context.User, containerId, action, cancellationToken)))
                .WithName(name)
                .WithDescription("Administrators only. " + description);
        }
    }

    /// <summary>The WebSocket of a terminal, next to the one for pushed data (D448).</summary>
    public static void MapContainerTerminals(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.Map(ContainerTerminals.Path, (HttpContext context, ContainerTerminals terminals) => terminals.HandleAsync(context)).ExcludeFromDescription();
    }

    private static async Task<FileContentHttpResult> IconAsync(long id, ProjectIcons icons, HttpContext context, CancellationToken cancellationToken)
    {
        var picture = await icons.PictureAsync(id, cancellationToken);
        var headers = context.Response.Headers;
        headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        // The address carries the picture's version.
        headers[HeaderNames.CacheControl] = "private, max-age=86400";
        return TypedResults.File(picture.Data, picture.ContentType);
    }

    private static Accepted<Job> Started(Job job) => TypedResults.Accepted($"/api/jobs/{job.Id}", job);

    private static async Task StepUpAsync(StepUps stepUps, HttpContext context, string? password, string? totpCode, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(password))
        {
            await stepUps.EnsureAsync(context, password, totpCode, cancellationToken);
        }
    }
}
