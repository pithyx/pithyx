using System.Buffers.Binary;
using System.Text;
using Pithyx.Daemon.Containers;
using Pithyx.Daemon.Logs;
using Pithyx.Daemon.Tests.Support;

namespace Pithyx.Daemon.Tests.Containers;

public sealed class ContainerOutputTests
{
    private const string Time = "2027-01-01T18:00:00.123456789Z";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Frame(byte output, string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var frame = new byte[8 + data.Length];
        frame[0] = output;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(4), (uint)data.Length);
        data.CopyTo(frame, 8);
        return frame;
    }

    private static async Task<List<ContainerLine>> ReadAsync(bool terminal, params byte[][] parts)
    {
        // One byte at a time: a socket cuts where it wants.
        using var stream = new SlowStream([.. parts.SelectMany(part => part)]);
        return await ContainerOutput.ReadAsync(stream, terminal, Token).ToListAsync(Token);
    }

    /// <summary>The bytes a real Engine (Debian's Docker) sent for the writer and the screen of <see cref="ProjectDockerTests"/>.</summary>
    [Fact]
    public async Task TheAnswerOfARealEngineIsRead()
    {
        var lines = await ReadAsync(false, Fixture("output.bin"));
        var screen = await ReadAsync(true, Fixture("output-tty.bin"));

        Assert.Equal(
            [(LogLevelName.Error, "ERROR: broken"), (LogLevelName.Info, "started"), (LogLevelName.Warn, "{\"level\":\"warning\",\"msg\":\"slow disk\"}"), (LogLevelName.Info, "grün")],
            lines.Where(line => !line.Text.StartsWith('x')).Take(4).Select(line => (line.Level, line.Text)));
        // Docker cut the line of 40000 characters into three frames.
        Assert.Equal(ContainerOutput.MaxLineCharacters + 1, Assert.Single(lines, line => line.Text.StartsWith('x')).Text.Length);
        Assert.Equal(30, lines.Count(line => int.TryParse(line.Text, out _)));
        Assert.Equal("green", Assert.Single(screen).Text);
    }

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(RepositoryFiles.Root, "daemon", "tests", "fixtures", "containers", name));

    [Fact]
    public async Task LinesOfBothOutputsAreSplitAndPutTogether()
    {
        var lines = await ReadAsync(
            false,
            Frame(1, $"{Time} first\n"),
            Frame(1, $"{Time} long "),
            Frame(2, $"{Time} ERROR: between\n"),
            Frame(1, $"{Time} line\n"),
            Frame(1, $"{Time} \n"),
            Frame(1, $"{Time} without an end"));
        Assert.Equal(["first", "ERROR: between", "long line", "", "without an end"], lines.Select(line => line.Text));
        Assert.Equal(LogLevelName.Error, lines[1].Level);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 18, 0, 0, TimeSpan.Zero).AddTicks(1234568), lines[0].At);
    }

    [Fact]
    public async Task ATerminalHasNoFramesButColors()
    {
        var lines = await ReadAsync(true, Encoding.UTF8.GetBytes($"{Time} \e[32mgrün\e[0m\r\n{Time} 10%\r 99%\r\n"));
        Assert.Equal(["grün", " 99%"], lines.Select(line => line.Text));
    }

    [Fact]
    public async Task AnEndlessLineIsCut()
    {
        var part = new string('x', 16 * 1024);
        var lines = await ReadAsync(false, [.. Enumerable.Repeat(Frame(1, $"{Time} {part}"), 20), Frame(1, $"{Time} end\n"), Frame(1, $"{Time} next\n")]);
        Assert.Equal(2, lines.Count);
        Assert.Equal(ContainerOutput.MaxLineCharacters + 1, lines[0].Text.Length);
        Assert.Equal("next", lines[1].Text);
    }

    [Theory]
    [InlineData("[INFO] [paperless.consumer] Consuming error.pdf", LogLevelName.Info)]
    [InlineData("[WARNING] [paperless.mail] Mail account answered slowly", LogLevelName.Warn)]
    [InlineData("2027-01-01 15:20:02.123 UTC [27] LOG:  checkpoint starting: time", LogLevelName.Info)]
    [InlineData("2027-01-01 15:20:02.123 UTC [27] FATAL:  password authentication failed", LogLevelName.Error)]
    [InlineData("2027/01/01 15:20:02 [error] 31#31: *1 open() failed (2: No such file or directory)", LogLevelName.Error)]
    [InlineData("time=\"2027-01-01T15:20:02Z\" level=warning msg=\"slow\"", LogLevelName.Warn)]
    [InlineData("{\"level\":\"error\",\"msg\":\"no\"}", LogLevelName.Error)]
    [InlineData("{\"level\":40,\"msg\":\"pino\"}", LogLevelName.Warn)]
    [InlineData("{\"level\":{},\"msg\":\"odd\"}", LogLevelName.Info)]
    [InlineData("{not json WARN}", LogLevelName.Warn)]
    [InlineData("warn: Microsoft.AspNetCore[3]", LogLevelName.Warn)]
    [InlineData("The errors were fixed without an error", LogLevelName.Info)]
    [InlineData("", LogLevelName.Info)]
    public void ALineNamesItsLevel(string text, LogLevelName expected) => Assert.Equal(expected, ContainerOutput.LevelOf(text));

    private sealed class SlowStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1 + (int)(Position % 7))], cancellationToken);
    }
}
