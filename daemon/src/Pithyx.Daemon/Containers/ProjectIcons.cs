using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Dapper;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Containers;

/// <summary>A project's picture.</summary>
/// <param name="Data">The file.</param>
/// <param name="ContentType">Its media type, from its content.</param>
public sealed record ProjectPicture(byte[] Data, string ContentType);

/// <summary>
/// The icons of the projects (#523): a symbol of the desktop, an uploaded picture, or the one the project's own web
/// interface shows in a browser tab. The box asks for that one only on the project's published ports and only when an
/// administrator wants it, and follows no address that leads anywhere else.
/// </summary>
public sealed partial class ProjectIcons(ProjectRegistry projects, ContainerStates states, SqliteConnectionFactory connections) : IDisposable
{
    public const int MaxBytes = 512 * 1024;

    private const int MaxPageBytes = 1024 * 1024;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan _fileLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _searchLimit = TimeSpan.FromSeconds(30);

    private static readonly string[] _schemes = ["http", "https"];
    private static readonly string[] _usualPaths = ["/favicon.svg", "/favicon.ico", "/favicon.png", "/apple-touch-icon.png"];

    private readonly HttpClient _http = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(3),
        // The port is one of the box's own; containers have certificates of their own making.
#pragma warning disable CA5359
        SslOptions = { RemoteCertificateValidationCallback = static (_, _, _, _) => true },
#pragma warning restore CA5359
    })
    {
        // It would end only the wait for the headers; GetAsync limits the whole file.
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public void Dispose() => _http.Dispose();

    /// <summary>Shows a project with a symbol of the desktop, or with null its default.</summary>
    public async Task SetSymbolAsync(long id, string? symbol, CancellationToken cancellationToken)
    {
        if (symbol is not null && !SymbolName().IsMatch(symbol))
        {
            throw new PithyxException(ErrorCodes.RequestBodyInvalid);
        }
        await SaveAsync(id, symbol, null, cancellationToken);
    }

    /// <summary>Shows a project with an uploaded picture.</summary>
    public async Task SetPictureAsync(long id, Stream body, CancellationToken cancellationToken)
    {
        Require(id);
        await SaveAsync(id, null, await ReadAsync(body, MaxBytes, cancellationToken) is { } data ? PictureOf(data) ?? throw Invalid() : throw Invalid(), cancellationToken);
    }

    /// <summary>Takes the icon of the project's web interface.</summary>
    public async Task FetchAsync(long id, CancellationToken cancellationToken)
    {
        Require(id);
        var picture = await SearchAsync(id, cancellationToken) ?? throw new PithyxException(ErrorCodes.ContainersIconNotFound);
        await SaveAsync(id, null, picture, cancellationToken);
    }

    private async Task<ProjectPicture?> SearchAsync(long id, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(_searchLimit);
        try
        {
            foreach (var origin in OriginsOf(states.Of(id)))
            {
                if (await FindAsync(origin, limit.Token) is { } picture)
                {
                    return picture;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Many ports that answer slowly or not at all.
        }
        return null;
    }

    public async Task<ProjectPicture> PictureAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var row = await connection.QuerySingleOrDefaultAsync<(byte[]? Data, string? Type)>(new CommandDefinition(
            "SELECT icon_image, icon_type FROM container_projects WHERE id = @id", new { id }, cancellationToken: cancellationToken));
        return row is { Data: { } data, Type: { } type } ? new ProjectPicture(data, type) : throw new PithyxException(ErrorCodes.ContainersIconNotFound);
    }

    /// <summary>The picture in a file when it is one of the kinds browsers show, by its content and never by its name.</summary>
    public static ProjectPicture? PictureOf(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ReadOnlySpan<byte> bytes = data;
        var type = bytes.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]) ? "image/png"
            : bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? "image/jpeg"
            : bytes.StartsWith("GIF8"u8) ? "image/gif"
            : bytes.Length > 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8) ? "image/webp"
            : bytes.Length > 6 && bytes.StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0]) ? "image/x-icon"
            : IsSvg(data) ? "image/svg+xml"
            : null;
        return type is null ? null : new ProjectPicture(data, type);
    }

    /// <summary>The icons a page names, the best first: drawings, then the largest picture.</summary>
    public static IReadOnlyList<string> IconLinks(string page)
    {
        ArgumentNullException.ThrowIfNull(page);
        try
        {
            return LinksOf(page);
        }
        catch (RegexMatchTimeoutException)
        {
            // Written to keep the box busy, not to be shown.
            return [];
        }
    }

    private static IReadOnlyList<string> LinksOf(string page) =>
        [.. LinkTag().Matches(page)
            .Select(tag => Attribute().Matches(tag.Value)
                .GroupBy(attribute => attribute.Groups["name"].Value.ToUpperInvariant(), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => WebUtility.HtmlDecode(group.First().Groups["value"].Value.Trim('"', '\'')), StringComparer.Ordinal))
            .Where(link => link.ContainsKey("HREF") && link.TryGetValue("REL", out var rel)
                && rel.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(word => word.Equals("icon", StringComparison.OrdinalIgnoreCase) || word.StartsWith("apple-touch-icon", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(Size)
            .Select(link => link["HREF"])
            .Distinct(StringComparer.Ordinal)];

    private static int Size(Dictionary<string, string> link)
    {
        if (link["HREF"].Contains(".svg", StringComparison.OrdinalIgnoreCase) || link.GetValueOrDefault("TYPE") == "image/svg+xml")
        {
            return int.MaxValue;
        }
        var sizes = (link.GetValueOrDefault("SIZES") ?? "").Split([' ', 'x', 'X'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : 0);
        // Apple's has no size and is 180 pixels wide by default.
        return sizes.Append(link["REL"].StartsWith("apple", StringComparison.OrdinalIgnoreCase) ? 180 : 0).Max();
    }

    /// <summary>Where the web interface may be: every port of a running container published over TCP, encrypted or not.</summary>
    private static IEnumerable<Uri> OriginsOf(IReadOnlyList<ContainerInfo> containers) =>
        containers.Where(container => container.State == "running")
            .SelectMany(container => container.Ports)
            .Where(port => port is { Protocol: "tcp", HostPort: not null })
            .Select(port => (Address: port.HostIp is { } ip && IPAddress.TryParse(ip, out var address) ? address : IPAddress.Loopback, Port: port.HostPort!.Value))
            .Distinct()
            .OrderBy(port => port.Port)
            .SelectMany(port => _schemes.Select(scheme => new UriBuilder(scheme, port.Address.ToString(), port.Port).Uri));

    private async Task<ProjectPicture?> FindAsync(Uri origin, CancellationToken cancellationToken)
    {
        if (await GetAsync(origin, MaxPageBytes, cancellationToken) is not { } page)
        {
            return null;
        }
        foreach (var link in IconLinks(Encoding.UTF8.GetString(page.Data)).Concat(_usualPaths).Take(12))
        {
            if (Uri.TryCreate(page.Address, link, out var address)
                && await GetAsync(address, MaxBytes, cancellationToken, origin) is { } file && PictureOf(file.Data) is { } picture)
            {
                return picture;
            }
        }
        return null;
    }

    /// <summary>A file of the web interface, or null when it does not answer with one, is too large or leads to another place.</summary>
    private async Task<(Uri Address, byte[] Data)?> GetAsync(Uri address, int limit, CancellationToken cancellationToken, Uri? origin = null)
    {
        origin ??= address;
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        time.CancelAfter(_fileLimit);
        try
        {
            for (var redirects = 0; redirects <= MaxRedirects; redirects++)
            {
                if (address.GetLeftPart(UriPartial.Authority) != origin.GetLeftPart(UriPartial.Authority))
                {
                    return null;
                }
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                request.Headers.Accept.ParseAdd("text/html, image/*, */*");
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token);
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    address = new Uri(address, location);
                    continue;
                }
                // A sign-in page may come with an error status and still names its icon.
                await using var body = await response.Content.ReadAsStreamAsync(time.Token);
                return await ReadAsync(body, limit, time.Token) is { } data ? (address, data) : null;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UriFormatException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // Nothing answers there, or not with HTTP.
        }
        return null;
    }

    private static async Task<byte[]?> ReadAsync(Stream stream, int limit, CancellationToken cancellationToken)
    {
        using var data = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (data.Length + read > limit)
            {
                return null;
            }
            data.Write(buffer, 0, read);
        }
        return data.ToArray();
    }

    private static bool IsSvg(byte[] data)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "svg";
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private void Require(long id)
    {
        if (projects.Find(id) is null)
        {
            throw ProjectSupervisor.NotFound(id);
        }
    }

    private async Task SaveAsync(long id, string? symbol, ProjectPicture? picture, CancellationToken cancellationToken)
    {
        Require(id);
        await using (var connection = await connections.OpenAsync(cancellationToken))
        {
            await connection.ExecuteAsync(new CommandDefinition(
                "UPDATE container_projects SET icon_symbol = @symbol, icon_image = @data, icon_type = @type, icon_version = @version WHERE id = @id",
                new { id, symbol, data = picture?.Data, type = picture?.ContentType, version = picture is null ? null : Convert.ToHexStringLower(SHA256.HashData(picture.Data))[..12] },
                cancellationToken: cancellationToken));
        }
        await projects.ReloadAsync(cancellationToken);
    }

    private static PithyxException Invalid() => new(ErrorCodes.ContainersIconInvalid, new Dictionary<string, object?> { ["maxKb"] = MaxBytes / 1024 });

    [GeneratedRegex(@"^[a-z0-9-]{1,40}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SymbolName();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LinkTag();

    [GeneratedRegex(@"(?<name>[a-z-]+)\s*=\s*(?<value>""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Attribute();
}
