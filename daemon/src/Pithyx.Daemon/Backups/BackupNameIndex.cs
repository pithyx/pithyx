using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Pithyx.Daemon.Files.Search;

namespace Pithyx.Daemon.Backups;

/// <summary>A name that matched a search in a backup's versions.</summary>
/// <param name="Path">Its path as restic stored it.</param>
/// <param name="Folder">Whether it was a folder in the last version that has it.</param>
/// <param name="Origins">The versions that have it, by the id they were made with, newest first.</param>
/// <param name="GoneIn">The first version without it; null when the newest one has it.</param>
internal sealed record IndexedMatch(string Path, bool Folder, IReadOnlyList<string> Origins, string? GoneIn);

/// <summary>
/// The names in every version of a box backup (#415, D425): a SQLite file next to restic's cache of the backup, so it
/// sits on the pool, leaves with the backup or the pool, and is in no support bundle or configuration backup. A name is
/// one row with the first and the last version that have it in a row, not one per version, so sixty versions of the same
/// million files take little more than one. The versions are added oldest first from <c>restic ls</c> (the first one) and
/// <c>restic diff</c>, each in one transaction. It is derived data: a file of another schema or a broken one is made again.
/// </summary>
internal sealed class BackupNameIndex : IDisposable
{
    public const string FileName = "names.db";

    private const int Version = 1;
    private const int BrokenFile = 11;
    private const int NoDatabase = 26;

    /// <summary>Folder ids kept in memory while a version is added.</summary>
    private const int KnownFolders = 10_000;

    // `key` is what a search compares (composed, lower case) and is left out when the name is that already.
    private const string Schema = """
        CREATE TABLE versions (
            seq INTEGER PRIMARY KEY,
            origin TEXT NOT NULL UNIQUE,
            readable INTEGER NOT NULL
        ) STRICT;
        CREATE TABLE folders (id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE) STRICT;
        CREATE TABLE names (
            folder INTEGER NOT NULL,
            name TEXT NOT NULL,
            first INTEGER NOT NULL,
            last INTEGER,
            directory INTEGER NOT NULL,
            key TEXT,
            PRIMARY KEY (folder, name, first)
        ) STRICT, WITHOUT ROWID;
        CREATE INDEX names_ended ON names (last, first) WHERE last IS NOT NULL;
        CREATE TABLE listed (
            folder INTEGER NOT NULL,
            name TEXT NOT NULL,
            directory INTEGER NOT NULL,
            key TEXT,
            PRIMARY KEY (folder, name)
        ) STRICT, WITHOUT ROWID;
        """;

    private readonly SqliteConnection _connection;

    private BackupNameIndex(SqliteConnection connection) => _connection = connection;

    /// <summary>Opens the index for writing and makes it when it is missing, broken or of another version.</summary>
    public static BackupNameIndex Open(string directory)
    {
        var file = Path.Combine(directory, FileName);
        try
        {
            return OpenOrMake(file);
        }
        catch (SqliteException error) when (IsBroken(error))
        {
            Delete(directory);
            return OpenOrMake(file);
        }
    }

    /// <summary>Opens the index for a search; null when there is none.</summary>
    public static BackupNameIndex? OpenForReading(string directory)
    {
        var file = Path.Combine(directory, FileName);
        if (!File.Exists(file))
        {
            return null;
        }
        var connection = Connect(file, SqliteOpenMode.ReadOnly);
        if (Scalar(connection, "PRAGMA user_version") == Version)
        {
            return new BackupNameIndex(connection);
        }
        connection.Dispose();
        return null;
    }

    /// <summary>Whether the file itself is damaged, so only making it again helps.</summary>
    public static bool IsBroken(SqliteException error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.SqliteErrorCode is BrokenFile or NoDatabase;
    }

    public static void Delete(string directory)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(Path.Combine(directory, FileName + suffix));
        }
    }

    /// <summary>
    /// Forgets the versions the repository no longer has and returns how many of <paramref name="origins"/> (the
    /// repository's versions, oldest first) the index holds; the ones after them are to be added in order. A version
    /// that turned up before one it holds makes it start over.
    /// </summary>
    public int Keep(IReadOnlyList<string> origins)
    {
        ArgumentNullException.ThrowIfNull(origins);
        using var transaction = _connection.BeginTransaction();
        var held = Versions();
        var kept = held.Where(version => origins.Contains(version.Origin)).ToList();
        if (kept.Count == 0 || !kept.Select(version => version.Origin).SequenceEqual(origins.Take(kept.Count)))
        {
            Execute("DELETE FROM names; DELETE FROM folders; DELETE FROM versions;");
            transaction.Commit();
            return 0;
        }
        if (kept.Count < held.Count)
        {
            var gone = held.Except(kept).ToList();
            foreach (var version in gone)
            {
                Execute("DELETE FROM versions WHERE seq = $seq", ("$seq", version.Seq));
            }
            // The next version is compared with the newest one left, so the names go back to what that one has.
            var newest = kept[^1].Seq;
            Execute("DELETE FROM names WHERE first > $newest", ("$newest", newest));
            Execute("UPDATE names SET last = NULL WHERE last >= $newest", ("$newest", newest));
            Execute(
                """
                DELETE FROM names WHERE last IS NOT NULL
                    AND NOT EXISTS (SELECT 1 FROM versions WHERE seq BETWEEN names.first AND names.last);
                DELETE FROM folders WHERE NOT EXISTS (SELECT 1 FROM names WHERE names.folder = folders.id);
                """);
        }
        transaction.Commit();
        return kept.Count;
    }

    /// <summary>The newest version it could read, which the next one is compared with; null for the first.</summary>
    public string? Newest() => Versions().LastOrDefault(version => version.Readable).Origin;

    /// <summary>Starts adding a version, after every one it holds. Nothing is kept until <see cref="Adding.Commit"/>.</summary>
    /// <param name="origin">The id the version was made with.</param>
    /// <param name="roots">The folders the version holds, as restic stored them; only names below them count.</param>
    /// <param name="complete">Every name of the version follows, not only what changed.</param>
    public Adding Add(string origin, IReadOnlyList<string> roots, bool complete) => new(this, origin, roots, complete);

    /// <summary>Notes a version restic could not read, so it is not tried again with every run.</summary>
    public void Skip(string origin) =>
        Execute("INSERT INTO versions (seq, origin, readable) VALUES ((SELECT coalesce(max(seq), 0) + 1 FROM versions), $origin, 0)", ("$origin", origin));

    /// <summary>The versions a search covers.</summary>
    public IReadOnlyList<string> Readable() => [.. Versions().Where(version => version.Readable).Select(version => version.Origin)];

    /// <summary>
    /// The names that contain every one of <paramref name="terms"/> (keys of <see cref="SearchStore.KeyOf"/>): those that
    /// start with the first term first, then the shorter ones, at most <paramref name="limit"/>.
    /// </summary>
    public IReadOnlyList<IndexedMatch> Find(IReadOnlyList<string> terms, int limit)
    {
        ArgumentNullException.ThrowIfNull(terms);
        // One read transaction, so a version added meanwhile does not show up halfway.
        using var transaction = _connection.BeginTransaction(deferred: true);
        var versions = Versions().Where(version => version.Readable).ToList();
        using var search = _connection.CreateCommand();
        var filter = new StringBuilder();
        for (var index = 0; index < terms.Count; index++)
        {
            filter.Append(index == 0 ? "" : " AND ").Append(CultureInfo.InvariantCulture, $"instr(coalesce(key, name), $term{index}) > 0");
            search.Parameters.AddWithValue($"$term{index}", terms[index]);
        }
        search.CommandText =
            $"""
            SELECT found.folder, folders.path, found.name
            FROM (
                SELECT folder, name FROM names WHERE {filter}
                GROUP BY folder, name
                ORDER BY instr(coalesce(key, name), $term0) > 1, length(name), name, folder
                LIMIT $limit
            ) found JOIN folders ON folders.id = found.folder
            """;
        search.Parameters.AddWithValue("$limit", limit);
        var found = new List<(long Folder, string Path, string Name)>();
        using (var reader = search.ExecuteReader())
        {
            while (reader.Read())
            {
                found.Add((reader.GetInt64(0), reader.GetString(1), reader.GetString(2)));
            }
        }
        using var spans = _connection.CreateCommand();
        spans.CommandText = "SELECT first, last, directory FROM names WHERE folder = $folder AND name = $name ORDER BY first";
        var folder = spans.Parameters.Add("$folder", SqliteType.Integer);
        var name = spans.Parameters.Add("$name", SqliteType.Text);
        var result = new List<IndexedMatch>(found.Count);
        foreach (var match in found)
        {
            (folder.Value, name.Value) = (match.Folder, match.Name);
            var held = new List<(long First, long Last)>();
            var directory = false;
            using (var reader = spans.ExecuteReader())
            {
                while (reader.Read())
                {
                    held.Add((reader.GetInt64(0), reader.IsDBNull(1) ? long.MaxValue : reader.GetInt64(1)));
                    directory = reader.GetInt64(2) == 1;
                }
            }
            var origins = versions.Where(version => held.Any(span => version.Seq >= span.First && version.Seq <= span.Last)).Select(version => version.Origin).Reverse().ToList();
            if (origins.Count > 0)
            {
                var gone = versions.FirstOrDefault(version => version.Seq > held[^1].Last);
                result.Add(new IndexedMatch(match.Path + "/" + match.Name, directory, origins, gone.Origin));
            }
        }
        return result;
    }

    public void Dispose() => _connection.Dispose();

    private List<(long Seq, string Origin, bool Readable)> Versions()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT seq, origin, readable FROM versions ORDER BY seq";
        using var reader = command.ExecuteReader();
        var result = new List<(long, string, bool)>();
        while (reader.Read())
        {
            result.Add((reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2) == 1));
        }
        return result;
    }

    private void Execute(string sql, params ReadOnlySpan<(string Name, object Value)> parameters)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        command.ExecuteNonQuery();
    }

    private static long Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static BackupNameIndex OpenOrMake(string file)
    {
        var connection = Connect(file, SqliteOpenMode.ReadWriteCreate);
        try
        {
            var version = Scalar(connection, "PRAGMA user_version");
            if (version is not 0 and not Version)
            {
                connection.Dispose();
                Delete(Path.GetDirectoryName(file)!);
                connection = Connect(file, SqliteOpenMode.ReadWriteCreate);
                version = 0;
            }
            var index = new BackupNameIndex(connection);
            // A search reads while a version is added. Losing the last transaction in a power cut costs reading a version again.
            index.Execute("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;");
            if (version == 0)
            {
                index.Execute($"{Schema} PRAGMA user_version = {Version};");
            }
            return index;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    // Without pooling a closed connection really closes the file, so the dataset can be unmounted.
    private static SqliteConnection Connect(string file, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = mode, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>A version while its names are added, one transaction.</summary>
    internal sealed class Adding : IDisposable
    {
        private readonly BackupNameIndex _index;
        private readonly SqliteTransaction _transaction;
        private readonly IReadOnlyList<string> _roots;
        private readonly Dictionary<string, long> _folders = new(StringComparer.Ordinal);
        private readonly SqliteCommand _folder;
        private readonly SqliteCommand _add;
        private readonly SqliteCommand _remove;
        private readonly long _seq;
        private readonly bool _merge;

        internal Adding(BackupNameIndex index, string origin, IReadOnlyList<string> roots, bool complete)
        {
            _index = index;
            _roots = roots;
            _transaction = index._connection.BeginTransaction();
            var previous = Scalar(index._connection, "SELECT coalesce(max(seq), 0) FROM versions WHERE readable = 1");
            _seq = Scalar(index._connection, "SELECT coalesce(max(seq), 0) + 1 FROM versions");
            index.Execute("INSERT INTO versions (seq, origin, readable) VALUES ($seq, $origin, 1)", ("$seq", _seq), ("$origin", origin));
            // Every name of a later version goes to `listed` first, to be compared with what the version before has.
            _merge = complete && previous > 0;
            _folder = Command("INSERT INTO folders (path) VALUES ($path) ON CONFLICT (path) DO UPDATE SET path = path RETURNING id", "$path");
            _add = _merge
                ? Command("INSERT OR IGNORE INTO listed (folder, name, directory, key) VALUES ($folder, $name, $directory, $key)", "$folder", "$name", "$directory", "$key")
                : Command(
                    $"""
                    INSERT OR IGNORE INTO names (folder, name, first, directory, key)
                    SELECT $folder, $name, {_seq}, $directory, $key
                    WHERE NOT EXISTS (SELECT 1 FROM names WHERE folder = $folder AND name = $name AND last IS NULL)
                    """,
                    "$folder", "$name", "$directory", "$key");
            _remove = Command($"UPDATE names SET last = {previous} WHERE folder = $folder AND name = $name AND last IS NULL", "$folder", "$name");
            Previous = previous;
        }

        private long Previous { get; }

        /// <summary>A name the version has, new against the one before unless every name is listed.</summary>
        public void Has(string path, bool folder)
        {
            if (!_roots.Any(root => path.Length > root.Length + 1 && path[root.Length] == '/' && path.StartsWith(root, StringComparison.Ordinal)))
            {
                return;
            }
            var slash = path.LastIndexOf('/');
            var name = path[(slash + 1)..];
            var key = SearchStore.KeyOf(name);
            _add.Parameters[0].Value = FolderId(path[..slash]);
            _add.Parameters[1].Value = name;
            _add.Parameters[2].Value = folder ? 1 : 0;
            _add.Parameters[3].Value = key == name ? DBNull.Value : key;
            _add.ExecuteNonQuery();
        }

        /// <summary>A name the version before has and this one does not.</summary>
        public void Lacks(string path)
        {
            ArgumentNullException.ThrowIfNull(path);
            var slash = path.LastIndexOf('/');
            if (slash <= 0)
            {
                return;
            }
            _remove.Parameters[0].Value = FolderId(path[..slash]);
            _remove.Parameters[1].Value = path[(slash + 1)..];
            _remove.ExecuteNonQuery();
        }

        public void Commit()
        {
            if (_merge)
            {
                _index.Execute(
                    """
                    UPDATE names SET last = $previous WHERE last IS NULL AND NOT EXISTS (
                        SELECT 1 FROM listed WHERE listed.folder = names.folder AND listed.name = names.name AND listed.directory = names.directory);
                    INSERT INTO names (folder, name, first, directory, key)
                        SELECT folder, name, $seq, directory, key FROM listed WHERE NOT EXISTS (
                            SELECT 1 FROM names WHERE names.folder = listed.folder AND names.name = listed.name AND names.last IS NULL);
                    DELETE FROM listed;
                    """,
                    ("$previous", Previous), ("$seq", _seq));
            }
            _transaction.Commit();
        }

        public void Dispose()
        {
            _folder.Dispose();
            _add.Dispose();
            _remove.Dispose();
            _transaction.Dispose();
        }

        private long FolderId(string path)
        {
            if (_folders.TryGetValue(path, out var known))
            {
                return known;
            }
            if (_folders.Count >= KnownFolders)
            {
                _folders.Clear();
            }
            _folder.Parameters[0].Value = path;
            var id = Convert.ToInt64(_folder.ExecuteScalar(), CultureInfo.InvariantCulture);
            _folders[path] = id;
            return id;
        }

        private SqliteCommand Command(string sql, params ReadOnlySpan<string> parameters)
        {
            var command = _index._connection.CreateCommand();
            command.CommandText = sql;
            command.Transaction = _transaction;
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(new SqliteParameter { ParameterName = parameter });
            }
            command.Prepare();
            return command;
        }
    }
}
