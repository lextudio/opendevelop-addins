using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenDevelop.PowerShellBinding;
using Xunit;

/// <summary>Starts the bundled PowerShell Editor Services with the add-in's own command line, as the IDE's LSP client does.</summary>
public sealed class EditorServicesStartTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("od-pses-").FullName;

    public void Dispose()
    {
        try {
            Directory.Delete(root, true);
        } catch (IOException) {
            // The server may still hold its log for a moment after it is killed.
        }
    }

    [Fact]
    public async Task TheServerStarts_AndReportsScriptAnalyzerWarnings()
    {
        string? shell = PwshLocator.Locate();
        if (shell == null)
            Assert.Skip("No PowerShell is installed.");
        string session = Directory.CreateDirectory(Path.Combine(root, "session")).FullName;
        var start = new ProcessStartInfo(shell) {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = root,
        };
        foreach (string argument in EditorServicesLaunch.Arguments(EditorServicesLaunch.BundleFolder, session, OperatingSystem.IsWindows(), "1.0.0"))
            start.ArgumentList.Add(argument);
        using var server = Process.Start(start)!;
        server.ErrorDataReceived += (_, _) => { };
        server.BeginErrorReadLine();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try {
            string uri = new Uri(Path.Combine(root, "a.ps1")).AbsoluteUri;
            await SendAsync(server, new JsonObject {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
                ["params"] = new JsonObject {
                    ["processId"] = Environment.ProcessId,
                    ["rootUri"] = new Uri(root).AbsoluteUri,
                    ["capabilities"] = new JsonObject(),
                },
            });
            await ReadUntilAsync(server, message => message["id"]?.GetValue<int>() == 1, timeout.Token);
            await SendAsync(server, new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "initialized", ["params"] = new JsonObject() });
            await SendAsync(server, new JsonObject {
                ["jsonrpc"] = "2.0", ["method"] = "textDocument/didOpen",
                ["params"] = new JsonObject {
                    ["textDocument"] = new JsonObject {
                        ["uri"] = uri, ["languageId"] = "powershell", ["version"] = 1,
                        ["text"] = "function Get-Thing {\n    $unused = 5\n    Write-Output 1\n}\n",
                    },
                },
            });
            var published = await ReadUntilAsync(server, message =>
                (string?)message["method"] == "textDocument/publishDiagnostics"
                && message["params"]!["diagnostics"]!.AsArray().Count > 0, timeout.Token);
            Assert.Contains(published["params"]!["diagnostics"]!.AsArray(),
                diagnostic => (string?)diagnostic!["code"] == "PSUseDeclaredVarsMoreThanAssignments");
        } finally {
            server.Kill(entireProcessTree: true);
        }
    }

    static async Task SendAsync(Process server, JsonObject message)
    {
        byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var stream = server.StandardInput.BaseStream;
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    /// <summary>Reads messages until one matches; requests from the server are answered with null.</summary>
    static async Task<JsonNode> ReadUntilAsync(Process server, Func<JsonNode, bool> match, CancellationToken cancellationToken)
    {
        var stream = server.StandardOutput.BaseStream;
        while (true) {
            int length = 0;
            string line;
            while ((line = await ReadLineAsync(stream, cancellationToken)).Length > 0)
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line["Content-Length:".Length..].Trim());
            byte[] body = new byte[length];
            await stream.ReadExactlyAsync(body, cancellationToken);
            var message = JsonNode.Parse(body)!;
            if (message["method"] != null && message["id"] != null) {
                JsonNode? result = (string?)message["method"] == "workspace/configuration"
                    ? new JsonArray(message["params"]!["items"]!.AsArray().Select(_ => (JsonNode?)null).ToArray())
                    : null;
                await SendAsync(server, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = message["id"]!.DeepClone(), ["result"] = result });
            }
            if (match(message))
                return message;
        }
    }

    static async Task<string> ReadLineAsync(Stream stream, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        byte[] one = new byte[1];
        while (true) {
            if (await stream.ReadAsync(one, cancellationToken) == 0)
                throw new EndOfStreamException("The server ended.");
            if (one[0] == '\n')
                return line.ToString().TrimEnd('\r');
            line.Append((char)one[0]);
        }
    }
}
