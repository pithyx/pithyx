using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pithyx.Daemon.Logs;

namespace Pithyx.Daemon.Containers;

/// <summary>A line a container wrote.</summary>
/// <param name="At">When Docker received it.</param>
/// <param name="Level">Its level, as far as the line names one; an unnamed one is <c>info</c>.</param>
/// <param name="Text">The line without terminal colors, at most 8 KB.</param>
public sealed record ContainerLine(DateTimeOffset At, LogLevelName Level, string Text);

/// <summary>
/// Reads the answer of the Engine to <c>GET /containers/&lt;id&gt;/logs?timestamps=1</c>: frames with a header of eight
/// bytes, or plain text from a container with a terminal (<c>tty</c>).
/// </summary>
public static partial class ContainerOutput
{
    public const int MaxLineCharacters = 8 * 1024;

    /// <summary>A frame holds at most 16 KB of a line and its time; anything far larger is no frame.</summary>
    private const int MaxFrameBytes = 1024 * 1024;

    public static async IAsyncEnumerable<ContainerLine> ReadAsync(Stream stream, bool terminal, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        // Both outputs come mixed, each with its own unfinished line.
        var outputs = new[] { new Assembler(), new Assembler() };
        var header = new byte[8];
        var buffer = new byte[32 * 1024];
        while (true)
        {
            int length;
            var output = outputs[0];
            if (terminal)
            {
                length = await stream.ReadAsync(buffer, cancellationToken);
                if (length == 0)
                {
                    break;
                }
            }
            else
            {
                if (await stream.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken) < header.Length)
                {
                    break;
                }
                var size = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
                if (size > MaxFrameBytes)
                {
                    throw new InvalidDataException("Docker's output is not in frames.");
                }
                length = (int)size;
                if (length > buffer.Length)
                {
                    buffer = new byte[length];
                }
                if (await stream.ReadAtLeastAsync(buffer.AsMemory(0, length), length, throwOnEndOfStream: false, cancellationToken) < length)
                {
                    break;
                }
                output = outputs[header[0] == 2 ? 1 : 0];
            }
            foreach (var line in output.Add(buffer.AsSpan(0, length)))
            {
                yield return line;
            }
        }
        foreach (var line in outputs.Select(output => output.Rest()).OfType<ContainerLine>().OrderBy(line => line.At))
        {
            yield return line;
        }
    }

    /// <summary>A line as Docker sends it: its time, a space and the text. Null without a time.</summary>
    public static ContainerLine? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var space = line.IndexOf(' ', StringComparison.Ordinal);
        if (!TryTime(space < 0 ? line : line[..space], out var at))
        {
            return null;
        }
        var text = Clean(space < 0 ? "" : line[(space + 1)..]);
        return new ContainerLine(at, LevelOf(text), text);
    }

    /// <summary>
    /// The level a line names: the <c>level</c> of a JSON object or <c>level=</c>, otherwise the first level word in
    /// capitals, brackets or before a colon near its start. Which output it came on says nothing: many programs write
    /// everything to the error output.
    /// </summary>
    public static LogLevelName LevelOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.StartsWith('{') && JsonLevel(text) is { } named)
        {
            return named;
        }
        var start = text.Length > 160 ? text[..160] : text;
        var match = LevelWord().Match(start);
        return match.Success ? Name(match.Groups["level"].Value) ?? LogLevelName.Info : LogLevelName.Info;
    }

    private static LogLevelName? JsonLevel(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            foreach (var key in (string[])["level", "severity", "lvl", "@l"])
            {
                if (document.RootElement.TryGetProperty(key, out var value))
                {
                    return value.ValueKind switch
                    {
                        JsonValueKind.String => Name(value.GetString()!),
                        // The numbers of pino and bunyan.
                        JsonValueKind.Number when value.TryGetInt32(out var number) => number >= 50 ? LogLevelName.Error : number >= 40 ? LogLevelName.Warn : number >= 30 ? LogLevelName.Info : LogLevelName.Debug,
                        _ => null,
                    };
                }
            }
        }
        catch (JsonException)
        {
            // Only looks like JSON.
        }
        return null;
    }

    private static LogLevelName? Name(string word) => word.ToUpperInvariant() switch
    {
        "TRACE" or "TRC" or "VERBOSE" or "DEBUG" or "DBG" => LogLevelName.Debug,
        "INFO" or "INF" or "INFORMATION" or "NOTICE" or "LOG" => LogLevelName.Info,
        "WARN" or "WRN" or "WARNING" => LogLevelName.Warn,
        "ERROR" or "ERR" or "FATAL" or "FTL" or "CRITICAL" or "CRIT" or "PANIC" or "ALERT" or "EMERG" => LogLevelName.Error,
        _ => null,
    };

    /// <summary>Takes out terminal colors and other control characters, and cuts a very long line.</summary>
    private static string Clean(string text)
    {
        var plain = text.Contains('\e', StringComparison.Ordinal) ? Escape().Replace(text, "") : text;
        plain = plain.TrimEnd('\r');
        // A progress bar writes over its own line; what it showed last counts.
        plain = plain[(plain.LastIndexOf('\r') + 1)..];
        if (plain.Any(character => char.IsControl(character) && character != '\t'))
        {
            plain = string.Concat(plain.Where(character => !char.IsControl(character) || character == '\t'));
        }
        return plain.Length > MaxLineCharacters ? plain[..MaxLineCharacters] + "…" : plain;
    }

    private static bool TryTime(ReadOnlySpan<char> text, out DateTimeOffset at)
    {
        at = default;
        return text.Length is >= 20 and <= 35 && text[4] == '-' && text[10] == 'T'
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at);
    }

    [GeneratedRegex(@"\blevel=""?(?<level>[a-z]+)|\[\s*(?<level>trace|debug|info|notice|warn|warning|error|err|fatal|critical|crit|panic|alert|emerg)\s*\]|\b(?<level>TRACE|DEBUG|DBG|INFO|INF|NOTICE|LOG|WARN|WRN|WARNING|ERROR|ERR|FATAL|FTL|CRITICAL|CRIT|PANIC)\b|^(?<level>debug|info|notice|warn|warning|error|fatal|panic)\s*:|\b(?<level>Warning|Error|Fatal)\s*:", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LevelWord();

    [GeneratedRegex(@"\e(?:\[[0-?]*[ -/]*[@-~]|\][^\a\e]*(?:\a|\e\\)?|[@-Z\\^_])", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Escape();

    /// <summary>Puts the lines of one output together again; Docker cuts long ones into parts.</summary>
    private sealed class Assembler
    {
        // Enough for the cut text, its time and colors; the rest of an endless line is not kept.
        private const int MaxBytes = MaxLineCharacters * 4 + 1024;

        private readonly List<byte> _line = [];

        public List<ContainerLine> Add(ReadOnlySpan<byte> data)
        {
            var lines = new List<ContainerLine>();
            if (_line.Count > 0)
            {
                // Every part of a long line brings the time again.
                data = WithoutTime(data);
            }
            while (data.IndexOf((byte)'\n') is var end and >= 0)
            {
                Keep(data[..end]);
                if (Rest() is { } line)
                {
                    lines.Add(line);
                }
                data = data[(end + 1)..];
            }
            Keep(data);
            return lines;
        }

        public ContainerLine? Rest()
        {
            if (_line.Count == 0)
            {
                return null;
            }
            var line = Parse(Encoding.UTF8.GetString([.. _line]));
            _line.Clear();
            return line;
        }

        private void Keep(ReadOnlySpan<byte> data)
        {
            var room = MaxBytes - _line.Count;
            _line.AddRange(data.Length > room ? data[..room] : data);
        }

        private static ReadOnlySpan<byte> WithoutTime(ReadOnlySpan<byte> data)
        {
            var space = data.IndexOf((byte)' ');
            return space is >= 20 and <= 35 && TryTime(Encoding.ASCII.GetString(data[..space]), out _) ? data[(space + 1)..] : data;
        }
    }
}
