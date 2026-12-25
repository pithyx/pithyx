using System.Text;
using System.Text.Json;
using Dapper;
using Pithyx.Daemon.Auth;
using Pithyx.Daemon.Database;
using Pithyx.Daemon.Errors;

namespace Pithyx.Daemon.Apps;

/// <summary>
/// The values an app keeps per user (D61, the SDK's <c>storage.*</c>; sandboxed apps have no browser storage): keys of
/// 1 to 128 characters, values of at most 64 KB of JSON, and at most 1 MB of keys and values per app and user.
/// </summary>
public sealed class AppValueStore(SqliteConnectionFactory connections, TimeProvider time)
{
    public const int MaxKeyLength = 128;
    public const int MaxValueBytes = 64 * 1024;
    public const int MaxTotalBytes = 1024 * 1024;

    private const int ExportVersion = 1;

    public async Task<IReadOnlyList<string>> KeysAsync(string appId, long userId, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        return [.. await connection.QueryAsync<string>(
            "SELECT key FROM app_storage WHERE app_id = @appId AND user_id = @userId ORDER BY key",
            new { appId, userId })];
    }

    /// <summary>The stored value, or JSON null.</summary>
    public async Task<JsonElement> GetAsync(string appId, long userId, string? key, CancellationToken cancellationToken)
    {
        CheckKey(key);
        await using var connection = await connections.OpenAsync(cancellationToken);
        var json = await connection.ExecuteScalarAsync<string?>(
            "SELECT value FROM app_storage WHERE app_id = @appId AND user_id = @userId AND key = @key",
            new { appId, userId, key });
        using var document = JsonDocument.Parse(json ?? "null");
        return document.RootElement.Clone();
    }

    public async Task SetAsync(string appId, long userId, string? key, JsonElement value, CancellationToken cancellationToken)
    {
        CheckKey(key);
        var json = value.ValueKind == JsonValueKind.Undefined ? "null" : value.GetRawText();
        var size = Encoding.UTF8.GetByteCount(json);
        if (size > MaxValueBytes)
        {
            throw TooLarge(MaxValueBytes);
        }
        // One statement checks the total and writes, so two writes of the same app and user cannot pass it together.
        await using var connection = await connections.OpenAsync(cancellationToken);
        var written = await connection.ExecuteAsync(
            """
            INSERT INTO app_storage (app_id, user_id, key, value, updated_at)
            SELECT @appId, @userId, @key, @json, @now
            WHERE (SELECT coalesce(sum(length(CAST(key AS BLOB)) + length(CAST(value AS BLOB))), 0)
                   FROM app_storage WHERE app_id = @appId AND user_id = @userId AND key <> @key) + @total <= @max
            ON CONFLICT (app_id, user_id, key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
            """,
            new { appId, userId, key, json, now = SessionService.Format(time.GetUtcNow()), total = Encoding.UTF8.GetByteCount(key!) + size, max = MaxTotalBytes });
        if (written == 0)
        {
            throw TooLarge(MaxTotalBytes);
        }
    }

    public async Task RemoveAsync(string appId, long userId, string? key, CancellationToken cancellationToken)
    {
        CheckKey(key);
        await using var connection = await connections.OpenAsync(cancellationToken);
        await connection.ExecuteAsync("DELETE FROM app_storage WHERE app_id = @appId AND user_id = @userId AND key = @key", new { appId, userId, key });
    }

    /// <summary>Writes what the app keeps for every user as JSON, by user name, for a backup of the app.</summary>
    public async Task ExportAsync(string appId, Stream output, CancellationToken cancellationToken)
    {
        await using var connection = await connections.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<(string Username, string Key, string Value)>(new CommandDefinition(
            "SELECT users.username, app_storage.key, app_storage.value FROM app_storage JOIN users ON users.id = app_storage.user_id WHERE app_id = @appId ORDER BY users.username, app_storage.key",
            new { appId },
            cancellationToken: cancellationToken));
        await using var writer = new Utf8JsonWriter(output);
        writer.WriteStartObject();
        writer.WriteNumber("version", ExportVersion);
        writer.WriteStartObject("users");
        foreach (var user in rows.GroupBy(row => row.Username, StringComparer.Ordinal))
        {
            writer.WriteStartObject(user.Key);
            foreach (var (_, key, value) in user)
            {
                writer.WritePropertyName(key);
                writer.WriteRawValue(value);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    /// <summary>
    /// Reads what <see cref="ExportAsync"/> wrote: the values as JSON by user name and key. Throws
    /// <see cref="InvalidDataException"/> for anything else, such as the file of a later version of the box.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>> ReadExportAsync(Stream input, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(input, cancellationToken: cancellationToken);
            if (document.RootElement.GetProperty("version").GetInt32() != ExportVersion)
            {
                throw new InvalidDataException("The values of an app have an unknown format version");
            }
            return document.RootElement.GetProperty("users").EnumerateObject().ToDictionary(
                user => user.Name,
                user => (IReadOnlyDictionary<string, string>)user.Value.EnumerateObject().ToDictionary(entry => entry.Name, entry => entry.Value.GetRawText(), StringComparer.Ordinal),
                StringComparer.Ordinal);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException("The values of an app cannot be read", exception);
        }
    }

    /// <summary>
    /// Puts exported values back in place of what the app keeps now. Returns for how many users, and how many the box
    /// does not have. A user the export does not name had nothing then and has nothing after it.
    /// </summary>
    public async Task<(int Users, int Unknown)> ImportAsync(string appId, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> users, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(users);
        await using var connection = await connections.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var ids = (await connection.QueryAsync<(string Username, long Id)>("SELECT username, id FROM users", transaction: transaction))
            .ToDictionary(user => user.Username, user => user.Id, StringComparer.Ordinal);
        var now = SessionService.Format(time.GetUtcNow());
        await connection.ExecuteAsync("DELETE FROM app_storage WHERE app_id = @appId", new { appId }, transaction);
        var (known, unknown) = (0, 0);
        foreach (var (name, entries) in users)
        {
            if (!ids.TryGetValue(name, out var userId))
            {
                unknown++;
                continue;
            }
            known++;
            await connection.ExecuteAsync(
                "INSERT INTO app_storage (app_id, user_id, key, value, updated_at) VALUES (@appId, @userId, @key, @value, @now)",
                entries.Select(entry => new { appId, userId, key = entry.Key, value = entry.Value, now }),
                transaction);
        }
        await transaction.CommitAsync(cancellationToken);
        return (known, unknown);
    }

    private static void CheckKey(string? key)
    {
        if (key is not { Length: > 0 and <= MaxKeyLength })
        {
            throw new PithyxException(ErrorCodes.AppStorageKeyInvalid, new Dictionary<string, object?> { ["maxLength"] = MaxKeyLength });
        }
    }

    private static PithyxException TooLarge(int bytes) =>
        new(ErrorCodes.AppStorageTooLarge, new Dictionary<string, object?> { ["maxKb"] = bytes / 1024 });
}
