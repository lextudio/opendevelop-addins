using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// One installed OpenDevelop with one add-in package unpacked into its own -addindir:, its own configuration
/// directory and DevFlow port. Packages come from <c>ODADDIN_DIR</c> or artifacts/odaddin (run ./pack.sh first).
/// </summary>
public sealed class AddInIde : IAsyncDisposable
{
    readonly Process process;
    readonly HttpClient http = new() { Timeout = TimeSpan.FromMinutes(4) };
    readonly StringBuilder output = new();
    readonly string baseUrl;
    readonly string work;

    AddInIde(Process process, int port, string work)
    {
        this.process = process;
        baseUrl = $"http://localhost:{port}";
        this.work = work;
    }

    public string Output { get { lock (output) return output.ToString(); } }

    /// <summary>Directory the package was unpacked to (what -addindir: points at).</summary>
    public string AddInDirectory { get; private init; } = "";

    /// <summary>The IDE's configuration directory (what -configdir: points at).</summary>
    public string ConfigDirectory { get; private init; } = "";

    public static string ApplicationPath()
    {
        string? env = Environment.GetEnvironmentVariable("OPENDEVELOP_APP_PATH");
        if (!string.IsNullOrEmpty(env)) return env;
        if (OperatingSystem.IsMacOS()) return "/Applications/OpenDevelop.app/Contents/MacOS/OpenDevelop";
        if (OperatingSystem.IsWindows()) return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenDevelop", "OpenDevelop.exe");
        return "/opt/OpenDevelop/OpenDevelop";
    }

    public static string PackagePath(string package)
    {
        string? dir = Environment.GetEnvironmentVariable("ODADDIN_DIR");
        if (string.IsNullOrEmpty(dir))
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "addins.txt"))) { dir = Path.Combine(d.FullName, "artifacts", "odaddin"); break; }
        }
        string path = Path.Combine(dir ?? "artifacts/odaddin", package + ".odaddin");
        return File.Exists(path) ? path : throw new FileNotFoundException($"{path} not found; run ./pack.sh {package} first (or set ODADDIN_DIR).");
    }

    /// <param name="configDirectory">An existing configuration directory to start with (for example one holding stored
    /// properties); a fresh one when null. It is the caller's to delete.</param>
    /// <param name="environment">Extra environment variables for the IDE process; a null value removes the variable.</param>
    public static async Task<AddInIde> StartAsync(string package, string? configDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        string app = ApplicationPath();
        if (!File.Exists(app)) throw new FileNotFoundException("OpenDevelop is not installed at " + app + " (set OPENDEVELOP_APP_PATH).");
        string work = Path.Combine(Path.GetTempPath(), "od-addin-it-" + Guid.NewGuid().ToString("N"));
        string addinDir = Path.Combine(work, "addin"), config = configDirectory ?? Path.Combine(work, "config");
        Directory.CreateDirectory(config);
        ZipFile.ExtractToDirectory(PackagePath(package), addinDir);

        int port = FreePort();
        var psi = new ProcessStartInfo(app)
        {
            WorkingDirectory = Path.GetDirectoryName(app)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-configdir:" + config);
        psi.ArgumentList.Add("-addindir:" + addinDir);
        psi.Environment["DEVFLOW_AGENT_PORT"] = port.ToString();
        psi.Environment["OD_TEST_MODE"] = "1";
        psi.Environment["LANG"] = "en_US.UTF-8";
        psi.Environment["LC_ALL"] = "en_US.UTF-8";
        foreach (var (name, value) in environment ?? new Dictionary<string, string?>())
        {
            if (value == null) psi.Environment.Remove(name);
            else psi.Environment[name] = value;
        }

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + app);
        var ide = new AddInIde(proc, port, work) { AddInDirectory = addinDir, ConfigDirectory = config };
        proc.OutputDataReceived += (_, e) => ide.Append(e.Data);
        proc.ErrorDataReceived += (_, e) => ide.Append(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try { await ide.WaitReadyAsync(); }
        catch { await ide.DisposeAsync(); throw; }
        return ide;
    }

    void Append(string? line)
    {
        if (line is null) return;
        lock (output) { output.AppendLine(line); if (output.Length > 200_000) output.Remove(0, 100_000); }
    }

    static int FreePort()
    {
        var l = new TcpListener(System.Net.IPAddress.Loopback, 0);
        l.Start();
        int port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>The agent answers its status endpoint and a workbench-backed action twice in a row.</summary>
    async Task WaitReadyAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
        int stable = 0; string last = "";
        while (DateTime.UtcNow < deadline)
        {
            if (process.HasExited) throw new InvalidOperationException($"OpenDevelop exited during startup (code {process.ExitCode}).\n{Output}");
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                using var status = await http.GetAsync(baseUrl + "/api/v1/agent/status", cts.Token);
                if (status.IsSuccessStatusCode)
                {
                    await InvokeAsync("od.active-view");
                    if (++stable >= 2) return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { stable = 0; last = ex.Message; }
            await Task.Delay(1000);
        }
        throw new TimeoutException($"OpenDevelop did not become ready: {last}\n{Output}");
    }

    public async Task<JsonElement> InvokeAsync(string action, params object[] args)
    {
        using var content = new StringContent(JsonSerializer.Serialize(new { args }), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync($"{baseUrl}/api/v1/invoke/actions/{action}", content);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Action '{action}' failed ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync()}\n{Output}");
        var envelope = await resp.Content.ReadFromJsonAsync<JsonElement>();
        string? raw = envelope.TryGetProperty("returnValue", out var rv) ? rv.GetString() : null;
        if (string.IsNullOrEmpty(raw)) throw new InvalidOperationException($"Action '{action}' returned no value: {envelope}");
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    /// <summary>The IDE's visual tree as the JSON text DevFlow answers with, to look for a text that is on screen.</summary>
    public Task<string> GetUITreeTextAsync() => http.GetStringAsync($"{baseUrl}/api/v1/ui/tree");

    /// <summary>Posts a native input action (press, move, drag-move, release, keydown, keyup) to DevFlow's
    /// /api/v1/ui/actions endpoint, which injects real OS input into the IDE window.</summary>
    public async Task<JsonElement> PostUiActionAsync(string action, object body)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.PostAsync($"{baseUrl}/api/v1/ui/actions/{action}", content);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"ui/actions/{action} failed ({(int)resp.StatusCode}): {await resp.Content.ReadAsStringAsync()}\n{Output}");
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>The add-in entry od.addins reports for a manifest file name (for example "HexEditor.addin"), or null.</summary>
    public async Task<JsonElement?> FindAddInAsync(string manifestFileName)
    {
        var all = await InvokeAsync("od.addins");
        foreach (var a in all.GetProperty("addins").EnumerateArray())
            if ((a.GetProperty("fileName").GetString() ?? "").EndsWith(manifestFileName, StringComparison.OrdinalIgnoreCase))
                return a;
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        process.Dispose();
        http.Dispose();
        for (int i = 0; i < 5; i++)
        {
            try { Directory.Delete(work, true); break; } catch (IOException) { await Task.Delay(500); }
        }
    }
}
