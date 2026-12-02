using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using HardwareProgram = VoltManager.HardwareService.Program;

namespace VoltManager.Tests;

public sealed class HardwareServiceProtocolTests
{
    [Fact]
    public async Task Named_pipe_protocol_round_trips_requests_and_reports_malformed_input()
    {
        string pipeName = "VoltManager.HardwareService.Tests." + Guid.NewGuid().ToString("N");
        Task server = HardwareProgram.RunServerAsync(
            pipeName,
            (method, _) => method switch
            {
                "ping" => new { ready = true },
                "shutdown" => new { success = true },
                _ => throw new InvalidOperationException("unknown_test_method"),
            },
            CancellationToken.None);

        using var client = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        await client.ConnectAsync();
        using var reader = new StreamReader(client, new UTF8Encoding(false), false, 16 * 1024, leaveOpen: true);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), 16 * 1024, leaveOpen: true) { AutoFlush = true };

        await writer.WriteLineAsync("""{"id":"1","method":"ping","payload":{}}""");
        using (JsonDocument response = await ReadResponseAsync(reader))
        {
            Assert.Equal("1", response.RootElement.GetProperty("id").GetString());
            Assert.True(response.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(response.RootElement.GetProperty("result").GetProperty("ready").GetBoolean());
        }

        await writer.WriteLineAsync("{ definitely-not-json");
        using (JsonDocument response = await ReadResponseAsync(reader))
        {
            Assert.Equal("", response.RootElement.GetProperty("id").GetString());
            Assert.False(response.RootElement.GetProperty("ok").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(response.RootElement.GetProperty("error").GetString()));
        }

        await writer.WriteLineAsync("""{"id":"2","method":"unknown","payload":{}}""");
        using (JsonDocument response = await ReadResponseAsync(reader))
        {
            Assert.Equal("2", response.RootElement.GetProperty("id").GetString());
            Assert.False(response.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("unknown_test_method", response.RootElement.GetProperty("error").GetString());
        }

        await writer.WriteLineAsync("""{"id":"3","method":"shutdown","payload":{}}""");
        using (JsonDocument response = await ReadResponseAsync(reader))
        {
            Assert.Equal("3", response.RootElement.GetProperty("id").GetString());
            Assert.True(response.RootElement.GetProperty("ok").GetBoolean());
        }

        await server;
    }

    [Fact]
    public async Task Named_pipe_wait_for_connection_can_be_cancelled()
    {
        using var shutdown = new CancellationTokenSource();
        string pipeName = "VoltManager.HardwareService.Tests." + Guid.NewGuid().ToString("N");
        Task server = HardwareProgram.RunServerAsync(pipeName, (_, _) => null, shutdown.Token);

        await shutdown.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => server.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Named_pipe_server_exits_cleanly_after_idle_timeout()
    {
        string pipeName = "VoltManager.HardwareService.Tests." + Guid.NewGuid().ToString("N");
        Task server = HardwareProgram.RunServerAsync(
            pipeName,
            (_, _) => new { ready = true },
            CancellationToken.None,
            idleTimeout: TimeSpan.FromMilliseconds(150));

        using var client = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);
        await client.ConnectAsync();
        await server.WaitAsync(TimeSpan.FromSeconds(5));
    }

    public static readonly TheoryData<string[], bool, string?, int> HardwareServiceArgumentCases = new()
    {
        { ["--pipe", "test-pipe", "--parent", "123"], true, "test-pipe", 123 },
        { ["--parent", "123"], false, null, 0 },
        { ["--pipe", "test-pipe", "--parent", "0"], false, null, 0 },
    };

    [Theory]
    [MemberData(nameof(HardwareServiceArgumentCases))]
    public void Hardware_service_arguments_are_validated(
        string[] args,
        bool expected,
        string? expectedPipe,
        int expectedParent)
    {
        bool parsed = HardwareProgram.TryParseArguments(args, out var options);

        Assert.Equal(expected, parsed);
        if (!expected) return;
        Assert.Equal(expectedPipe, options.PipeName);
        Assert.Equal(expectedParent, options.ParentPid);
    }

    [Fact]
    public void Hardware_service_idle_timeout_argument_is_parsed_and_validated()
    {
        Assert.True(HardwareProgram.TryParseArguments(["--pipe", "p", "--parent", "42"], out var defaultOpts));
        Assert.Equal(HardwareProgram.DefaultIdleTimeout, defaultOpts.IdleTimeout);

        Assert.True(HardwareProgram.TryParseArguments(["--pipe", "p", "--parent", "42", "--idle-timeout", "90"], out var customOpts));
        Assert.Equal(TimeSpan.FromSeconds(90), customOpts.IdleTimeout);

        Assert.True(HardwareProgram.TryParseArguments(["--pipe", "p", "--parent", "42", "--idle-timeout", "0"], out var infiniteOpts));
        Assert.Equal(Timeout.InfiniteTimeSpan, infiniteOpts.IdleTimeout);

        Assert.False(HardwareProgram.TryParseArguments(["--pipe", "p", "--parent", "42", "--idle-timeout", "-1"], out _));
        Assert.False(HardwareProgram.TryParseArguments(["--pipe", "p", "--parent", "42", "--idle-timeout", "abc"], out _));
    }

    private static async Task<JsonDocument> ReadResponseAsync(StreamReader reader)
    {
        string? line = await reader.ReadLineAsync();
        Assert.False(string.IsNullOrWhiteSpace(line));
        return JsonDocument.Parse(line);
    }
}
