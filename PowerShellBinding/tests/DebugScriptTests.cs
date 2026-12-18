using System.Text;
using System.Text.Json;
using OpenDevelop.PowerShellBinding;
using Xunit;

public sealed class DebugScriptTests
{
    static byte[] Frame(string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        return [.. Encoding.ASCII.GetBytes("Content-Length: " + body.Length + "\r\n\r\n"), .. body];
    }

    [Fact]
    public void Scanner_NamesEvents_AcrossSplitReads()
    {
        byte[] stream = [
            .. Frame("""{"seq":1,"type":"response","command":"launch","success":true}"""),
            .. Frame("""{"seq":2,"type":"event","event":"powerShell/sendKeyPress","body":{"text":"é"}}"""),
            .. Frame("""{"seq":3,"type":"event","event":"stopped","body":{}}"""),
        ];
        // Every split point: a read can end inside a header or a body.
        for (int split = 1; split < stream.Length; split++) {
            var scanner = new DapEventScanner();
            var events = scanner.Feed(stream.AsSpan(0, split)).Concat(scanner.Feed(stream.AsSpan(split))).ToList();
            Assert.Equal(["powerShell/sendKeyPress", "stopped"], events);
        }
    }

    [Fact]
    public void Scanner_SkipsWhatIsNotAMessage()
    {
        var scanner = new DapEventScanner();
        Assert.Empty(scanner.Feed("noise\r\n\r\n"u8));
        Assert.Empty(scanner.Feed(Frame("not json")));
        Assert.Equal(["exited"], scanner.Feed(Frame("""{"type":"event","event":"exited"}""")));
    }

    [Fact]
    public async Task Bridge_PassesTrafficUnchanged_AndPressesAKeyWhenAsked()
    {
        byte[] fromConsole = [
            .. Frame("""{"seq":1,"type":"event","event":"initialized"}"""),
            .. Frame("""{"seq":2,"type":"event","event":"powerShell/sendKeyPress"}"""),
            .. Frame("""{"seq":3,"type":"event","event":"terminated"}"""),
        ];
        var console = new MemoryStream(fromConsole);
        var ide = new IdeEnd();
        int presses = 0;

        await DebugBridge.PumpAsync(ide, console, () => { presses++; return Task.CompletedTask; }).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(fromConsole, ide.Written.ToArray());
        Assert.Equal(1, presses);
    }

    [Fact]
    public async Task Bridge_OverARealPipe_EndsTheConsoleWhenTheSessionEnds()
    {
        var session = DebugSession.Create(Path.GetTempPath());
        byte[] fromConsole = Frame("""{"seq":1,"type":"event","event":"terminated"}""");
        var server = new System.IO.Pipes.NamedPipeServerStream(session.BridgePipe, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        var ended = new TaskCompletionSource();
        var bridge = DebugBridge.RunAsync(server, new MemoryStream(fromConsole), TimeSpan.FromSeconds(10),
            () => Task.CompletedTask, () => { ended.SetResult(); return Task.CompletedTask; });

        using var relay = new System.IO.Pipes.NamedPipeClientStream(".", session.BridgePipe, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
        await relay.ConnectAsync(10000, TestContext.Current.CancellationToken);
        var received = new byte[fromConsole.Length];
        await relay.ReadExactlyAsync(received, TestContext.Current.CancellationToken);
        Assert.Equal(fromConsole, received);

        await bridge.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(ended.Task.IsCompleted);
    }

    [Fact]
    public async Task Bridge_EndsTheConsole_WhenTheRelayNeverComes()
    {
        var session = DebugSession.Create(Path.GetTempPath());
        var server = new System.IO.Pipes.NamedPipeServerStream(session.BridgePipe, System.IO.Pipes.PipeDirection.InOut, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
        bool ended = false;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DebugBridge.RunAsync(server, new MemoryStream(), TimeSpan.FromMilliseconds(200),
            () => Task.CompletedTask, () => { ended = true; return Task.CompletedTask; }));
        Assert.True(ended);
    }

    [Fact]
    public void SessionDetails_GiveThePipeOnceStarted()
    {
        Assert.Equal("/tmp/CoreFxPipe_PSES_x", SessionDetails.TryReadDebugPipe(
            """{"status":"started","debugServiceTransport":"NamedPipe","debugServicePipeName":"/tmp/CoreFxPipe_PSES_x"}"""));
        Assert.Equal("PSES_x", SessionDetails.TryReadDebugPipe(
            """{"status":"started","debugServicePipeName":"\\\\.\\pipe\\PSES_x"}"""));
        Assert.Null(SessionDetails.TryReadDebugPipe("""{"status":"failed","reason":"unsupported"}"""));
        Assert.Null(SessionDetails.TryReadDebugPipe("""{"status":"star"""));
    }

    [Fact]
    public void DebugConsole_IsInteractive_AndServesOnlyTheDebugger()
    {
        var arguments = EditorServicesLaunch.DebugConsoleArguments("/b", "/s/d.log", "/s/d.json", isWindows: false, "1.2.3");

        Assert.Equal(["-NoLogo", "-NoProfile", "-Command"], arguments.Take(3));
        Assert.DoesNotContain("-NonInteractive", arguments);
        string command = arguments[3];
        Assert.Contains(" -LogPath '/s/d.log'", command, StringComparison.Ordinal);
        Assert.Contains(" -SessionDetailsPath '/s/d.json'", command, StringComparison.Ordinal);
        Assert.Contains(" -DebugServiceOnly -EnableConsoleRepl ", command, StringComparison.Ordinal);
        Assert.DoesNotContain("-Stdio", command, StringComparison.Ordinal);
        Assert.Equal(["-NoLogo", "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command"],
            EditorServicesLaunch.DebugConsoleArguments("/b", "/s/d.log", "/s/d.json", isWindows: true, "1.2.3").Take(5));
    }

    [Fact]
    public void TheAdapterIsTheRelay_LaunchingTheScript()
    {
        string script = Path.Combine(Path.GetTempPath(), "my scripts", "build.ps1");
        var launch = DebugScriptCommand.CreateLaunch("/usr/bin/pwsh", "/addin/DebugRelay.ps1", "od-ps-abc", script);

        Assert.Equal("/usr/bin/pwsh", launch.Executable);
        Assert.Equal(["-File", "/addin/DebugRelay.ps1", "-PipeName", "od-ps-abc"], launch.Arguments.TakeLast(4));
        Assert.Equal("launch", launch.Request);
        Assert.Equal("PowerShell", launch.AdapterId);
        Assert.Equal(ScriptRun.WorkingDirectory(script), launch.WorkingDirectory);
        Assert.Equal([".ps1", ".psm1"], launch.BreakpointExtensions!);
        using var configuration = JsonDocument.Parse(launch.Configuration);
        Assert.Equal(script, configuration.RootElement.GetProperty("script").GetString());
        Assert.Equal(ScriptRun.WorkingDirectory(script), configuration.RootElement.GetProperty("cwd").GetString());
        Assert.False(configuration.RootElement.GetProperty("createTemporaryIntegratedConsole").GetBoolean());
        Assert.Equal(0, configuration.RootElement.GetProperty("args").GetArrayLength());

        var withArguments = DebugScriptCommand.CreateLaunch("/usr/bin/pwsh", "/addin/DebugRelay.ps1", "od-ps-abc", script, " -Name 'a b' ");
        using var told = JsonDocument.Parse(withArguments.Configuration);
        Assert.Equal("-Name 'a b'", told.RootElement.GetProperty("args")[0].GetString());
    }

    [Fact]
    public void EachRun_HasItsOwnTerminalPipeAndFiles()
    {
        var a = DebugSession.Create("/s");
        var b = DebugSession.Create("/s");
        Assert.NotEqual(a.TerminalKey, b.TerminalKey);
        Assert.NotEqual(a.BridgePipe, b.BridgePipe);
        Assert.NotEqual(a.DetailsPath, b.DetailsPath);
        Assert.StartsWith("powershell:debug:", a.TerminalKey, StringComparison.Ordinal);
        // macOS limits a socket path to 104 characters, and .NET puts the pipe in the temporary folder.
        Assert.True(Path.Combine(Path.GetTempPath(), "CoreFxPipe_" + a.BridgePipe).Length <= 104, a.BridgePipe);
        Assert.Equal("/s", Path.GetDirectoryName(a.DetailsPath));
    }

    [Fact]
    public void TheBuildShipsTheRelay()
    {
        Assert.True(File.Exists(DebugScriptCommand.RelayScript), DebugScriptCommand.RelayScript);
    }

    /// <summary>The IDE's side: sends nothing until the test ends, and records what it is given.</summary>
    sealed class IdeEnd : Stream
    {
        public readonly MemoryStream Written = new();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Written.Write(buffer, offset, count);
    }
}
