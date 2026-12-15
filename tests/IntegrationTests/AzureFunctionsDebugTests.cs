using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// Debugging an Azure Function in the IDE: <c>func start --dotnet-isolated-debug</c> makes the isolated worker wait, the IDE attaches its
/// debugger to the worker's process (Debug &gt; Attach to Process; od.debug.attach here), a breakpoint in the function is hit by an HTTP
/// call, and the call finishes after Continue. The add-in itself is not involved yet: the extension API has no way to attach a
/// debugger, so this documents what the IDE can already do (docs/design.md, section 11). Needs a real func (OD_FUNC) and Azurite
/// (OD_AZURITE) and the .NET SDK, and runs on macOS and Linux (it lists processes with ps); skipped without them or when a port is taken.
/// </summary>
public sealed class AzureFunctionsDebugTests() : AddInTestBase("AzureFunctions", "AzureFunctions.addin")
{
    const int HostPort = 7072;
    readonly string work = Path.Combine(Path.GetTempPath(), "od-azf-debug-" + Guid.NewGuid().ToString("N"));

    static string? Tool(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } path && File.Exists(path) ? path : null;

    static bool PortInUse(int port)
    {
        try { using var client = new TcpClient(); client.Connect("127.0.0.1", port); return true; } catch (SocketException) { return false; }
    }

    static async Task RunAsync(string exe, string workingDirectory, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = workingDirectory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(psi)!;
        var text = process.StandardOutput.ReadToEndAsync(ct);
        var error = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        Assert.True(process.ExitCode == 0, $"{Path.GetFileName(exe)} {string.Join(' ', args)} failed: {await text}{await error}");
    }

    [Fact]
    public async Task AzureFunctions_TheIdeDebuggerStopsInAFunction_OfTheIsolatedWorker()
    {
        var func = Tool("OD_FUNC");
        var azurite = Tool("OD_AZURITE");
        Assert.SkipWhen(func == null || azurite == null, "OD_FUNC and OD_AZURITE must name a real func and azurite.");
        Assert.SkipWhen(new[] { HostPort, 10000, 10001, 10002 }.Any(PortInUse), "Port 7072 or an Azurite port is in use.");
        var cancel = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(work);

        // A project made by func itself, so the test needs no sample files: one HTTP function.
        var project = Path.Combine(work, "DebugApp");
        await RunAsync(func!, work, cancel, "init", project, "--worker-runtime", "dotnet-isolated", "--target-framework", "net10.0");
        await RunAsync(func!, project, cancel, "new", "--template", "Http Trigger", "--name", "Function1");
        var source = Path.Combine(project, "Function1.cs");
        int line = File.ReadAllLines(source).Select((l, i) => (l, i)).First(t => t.l.Contains("LogInformation")).i + 1;

        var storage = Process.Start(new ProcessStartInfo(azurite!, new[] { "--silent", "--location", Path.Combine(work, "azurite") }) { UseShellExecute = false })!;
        Process? host = null;
        try {
            for (int i = 0; i < 60 && !PortInUse(10000); i++)
                await Task.Delay(500, cancel);
            var opened = await Ide.InvokeAsync("od.open-solution", Path.Combine(project, "DebugApp.csproj"));
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            var breakpoint = await Ide.InvokeAsync("od.debug.set-breakpoint", source, line);
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

            // The worker's own log reaches the console only after it has connected to the host, which it does after the debugger is
            // attached, so its process id cannot be read from func's output. It is a child of the host: "dotnet <app>.dll --host ... --workerId ...".
            var output = new StringBuilder();
            host = Process.Start(new ProcessStartInfo(func!, new[] { "start", "--dotnet-isolated-debug", "--verbose", "--port", HostPort.ToString() }) {
                WorkingDirectory = project, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            host.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            host.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
            host.BeginOutputReadLine();
            host.BeginErrorReadLine();
            int pid = 0;
            var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
            while (pid == 0 && DateTime.UtcNow < deadline) {
                using var ps = Process.Start(new ProcessStartInfo("ps", new[] { "-axo", "pid,ppid,command" }) { RedirectStandardOutput = true, UseShellExecute = false })!;
                var table = await ps.StandardOutput.ReadToEndAsync(cancel);
                foreach (var row in table.Split('\n')) {
                    var match = Regex.Match(row.Trim(), @"^(\d+)\s+(\d+)\s+\S*dotnet .*\.dll .*--workerId");
                    if (match.Success && int.Parse(match.Groups[2].Value) == host.Id)
                        pid = int.Parse(match.Groups[1].Value);
                }
                if (pid == 0) await Task.Delay(500, cancel);
            }
            string tail; lock (output) tail = string.Join("\n", output.ToString().Split('\n').TakeLast(40));
            Assert.True(pid != 0, "The host did not start a worker process. Its output ended with:\n" + tail);

            // The host waits only about a minute for the worker, so attach straight away.
            var attached = await Ide.InvokeAsync("od.debug.attach", pid, false, 30);
            Assert.True(attached.GetProperty("attached").GetBoolean(), attached.ToString());

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var call = Task.Run(async () => {
                // The host listens only a moment after the worker is released: retry until it answers.
                while (true) {
                    try { return await http.GetAsync($"http://localhost:{HostPort}/api/Function1", cancel); }
                    catch (HttpRequestException) { await Task.Delay(500, cancel); }
                }
            }, cancel);
            string? file = null;
            int stoppedLine = 0;
            deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            while (DateTime.UtcNow < deadline && file == null) {
                var location = await Ide.InvokeAsync("od.debug.location");
                if (location.TryGetProperty("stopped", out var stopped) && stopped.GetBoolean() && location.TryGetProperty("currentFile", out var f)) {
                    file = f.GetString();
                    stoppedLine = location.GetProperty("currentLine").GetInt32();
                } else {
                    await Task.Delay(1000, cancel);
                }
            }
            Assert.True(file != null, "The debugger did not stop in the function.");
            Assert.EndsWith("Function1.cs", file);
            Assert.Equal(line, stoppedLine);

            await Ide.InvokeAsync("od.debug.continue");
            var response = await call;
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            await Ide.InvokeAsync("od.debug.stop");
        } finally {
            if (host != null && !host.HasExited) { try { host.Kill(true); } catch (InvalidOperationException) { } }
            try { storage.Kill(true); } catch (InvalidOperationException) { }
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
