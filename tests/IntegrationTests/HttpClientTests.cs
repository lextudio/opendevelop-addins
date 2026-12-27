using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

public sealed class HttpClientTests() : AddInTestBase("HttpClient", "OpenDevelop.HttpClient.addin")
{
    const string ToolsMenu = "/SharpDevelop/Workbench/MainMenu/Tools/OpenDevelop.HttpClient.HttpClientExtension.ToolsMenu";
    const string EditorMenu = "/SharpDevelop/ViewContent/TextEditor/ContextMenu";

    readonly string folder = Directory.CreateTempSubdirectory("od-it-").FullName;

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(folder, true); } catch (IOException) { }
    }

    /// <summary>The editor colors a request file with the grammar the add-in ships.</summary>
    [Fact]
    public async Task HttpFile_IsHighlighted()
    {
        string file = await WriteAsync("highlight.http", "### First\nPOST http://localhost/{{path}}\nContent-Type: application/json\n\n{ \"id\": \"{{id}}\" }\n");
        var view = await OpenAsync(file);
        Assert.Equal("http", view.GetProperty("syntaxHighlighting").GetString());
        Assert.Contains("POST", await TokensAsync(2));
        Assert.Contains("{{path}}", await TokensAsync(2));
        Assert.Contains("Content-Type", await TokensAsync(3));
        // The variable shows inside the body's own language too.
        Assert.Contains("{{id}}", await TokensAsync(5));
    }

    /// <summary>The send command is enabled for a request file only, sends the request at the caret with its variables
    /// resolved and opens the response.</summary>
    [Fact]
    public async Task SendRequest_OpensTheResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        var idle = await Ide.InvokeAsync("od.menu.invoke-path", ToolsMenu, "SendHttpRequest");
        Assert.False(idle.GetProperty("ran").GetBoolean(), idle.ToString());

        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        Task<string> received = AnswerOnceAsync(server, "{\"answer\":42}", ct);

        await WriteAsync("http-client.env.json", "{ \"$shared\": { \"path\": \"items\" } }");
        await OpenAsync(await WriteAsync("send.http",
            $"POST http://127.0.0.1:{port}/{{{{path}}}}\nContent-Type: application/json\n\n{{\"name\":\"test\"}}\n"));
        var menu = await Ide.InvokeAsync("od.menu.describe-path", EditorMenu);
        Assert.Contains("Send HTTP Request", menu.ToString());

        JsonElement ran = default;
        for (int i = 0; i < 100; i++) {
            ran = await Ide.InvokeAsync("od.menu.invoke-path", ToolsMenu, "SendHttpRequest");
            if (ran.GetProperty("ran").GetBoolean())
                break;
            await Task.Delay(100, ct);
        }
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());

        string text = "";
        for (int i = 0; i < 100 && !text.Contains("\"answer\""); i++) {
            var view = await Ide.InvokeAsync("od.active-view");
            text = view.TryGetProperty("textPreview", out var preview) ? preview.GetString() ?? "" : "";
            await Task.Delay(100, ct);
        }
        Assert.True(text.Contains("\"answer\""), text + "\n" + await Ide.InvokeAsync("od.test.suppressed-dialogs") + "\n" + Ide.Output);
        Assert.StartsWith("HTTP/1.1 200 OK", text);
        string request = await received.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.StartsWith("POST /items HTTP/1.1", request);
        Assert.Contains("{\"name\":\"test\"}", request);
    }

    /// <summary>The editor asks the extension for Ctrl+Space's completion and for the tooltip of a variable.</summary>
    [Fact]
    public async Task Editor_CompletesNames_AndShowsAVariablesValue()
    {
        await WriteAsync("http-client.env.json", "{ \"$shared\": { \"path\": \"items\" } }");
        const string text = "GET http://localhost/{{$timestamp}}\n";
        await OpenAsync(await WriteAsync("tooltip.http", text));
        JsonElement toolTip = default;
        for (int i = 0; i < 100; i++) {
            toolTip = await Ide.InvokeAsync("od.editor.tooltip", text.IndexOf("timestamp", StringComparison.Ordinal));
            if (toolTip.GetProperty("success").GetBoolean() && toolTip.GetProperty("handled").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.StartsWith("$timestamp = ", toolTip.GetProperty("text").GetString());

        // "{{$time" at the end of the document is completed as a whole.
        await Ide.InvokeAsync("od.editor.type-text", "{{$time", text.Length);
        JsonElement status = default;
        await Ide.InvokeAsync("od.editor.complete");
        for (int i = 0; i < 100; i++) {
            status = await Ide.InvokeAsync("od.editor.completion-status");
            // The window selects its item once it is shown.
            if (status.GetProperty("open").GetBoolean() && status.GetProperty("selected").ValueKind == JsonValueKind.String)
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(status.GetProperty("open").GetBoolean(), status.ToString());
        Assert.Equal("{{$time", status.GetProperty("typed").GetString());
        Assert.Equal("{{$timestamp}}", status.GetProperty("selected").GetString());
    }

    /// <summary>Formatting keeps everything but the JSON body, and the end of the file.</summary>
    [Fact]
    public async Task FormatRequestBody_IndentsTheJsonBody()
    {
        await OpenAsync(await WriteAsync("format.http", "POST http://localhost/\n\n{\"a\":1}\n"));
        JsonElement ran = default;
        for (int i = 0; i < 100; i++) {
            ran = await Ide.InvokeAsync("od.menu.invoke-path", ToolsMenu, "FormatHttpBody");
            if (ran.GetProperty("ran").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        var view = await Ide.InvokeAsync("od.active-view");
        Assert.Equal("POST http://localhost/\n\n{\n  \"a\": 1\n}\n", view.GetProperty("textPreview").GetString()!.ReplaceLineEndings("\n"));
    }

    async Task<string> WriteAsync(string name, string content)
    {
        string file = Path.Combine(folder, name);
        await File.WriteAllTextAsync(file, content);
        return file;
    }

    /// <summary>The texts the TextMate highlighter colors on a line, once it has.</summary>
    async Task<string[]> TokensAsync(int line)
    {
        string[] texts = [];
        for (int i = 0; i < 50 && texts.Length == 0; i++) {
            var state = await Ide.InvokeAsync("od.active-editor.textmate", line);
            if (state.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Array)
                texts = [.. tokens.EnumerateArray().Select(t => t.GetProperty("text").GetString() ?? "")];
            if (texts.Length == 0)
                await Task.Delay(100);
        }
        return texts;
    }

    /// <summary>Answers one request with a JSON body and returns what it received.</summary>
    static async Task<string> AnswerOnceAsync(TcpListener server, string json, CancellationToken ct)
    {
        using var client = await server.AcceptTcpClientAsync(ct);
        var stream = client.GetStream();
        var received = new StringBuilder();
        var buffer = new byte[4096];
        while (true) {
            int read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
                break;
            received.Append(Encoding.UTF8.GetString(buffer, 0, read));
            string text = received.ToString();
            int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (headerEnd >= 0 && text.Length > headerEnd + 4)
                break;
        }
        await stream.WriteAsync(Encoding.UTF8.GetBytes(
            $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {json.Length}\r\nConnection: close\r\n\r\n{json}"), ct);
        return received.ToString();
    }
}
