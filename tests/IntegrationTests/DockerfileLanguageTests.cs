using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// Dockerfiles in the installed IDE with the Container Manager add-in: the grammar, the Error List message when the language
/// server is missing, and a server installed while the IDE runs. The server is a stand-in that answers one completion.
/// </summary>
public sealed class DockerfileLanguageTests() : AddInTestBase("ContainerManager", "ContainerManager.addin")
{
    const string Server = """
        #!/usr/bin/env node
        let buffer = Buffer.alloc(0), languageId = '';
        function send(value) {
          const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', ...value }));
          process.stdout.write(`Content-Length: ${body.length}\r\n\r\n`);
          process.stdout.write(body);
        }
        process.stdin.on('data', chunk => {
          buffer = Buffer.concat([buffer, chunk]);
          while (true) {
            const end = buffer.indexOf('\r\n\r\n');
            if (end < 0) return;
            const length = Number(/Content-Length:\s*(\d+)/i.exec(buffer.subarray(0, end).toString())[1]);
            if (buffer.length < end + 4 + length) return;
            const message = JSON.parse(buffer.subarray(end + 4, end + 4 + length));
            buffer = buffer.subarray(end + 4 + length);
            if (message.method === 'initialize') send({ id: message.id, result: { capabilities: { textDocumentSync: 1, completionProvider: {} } } });
            else if (message.method === 'textDocument/didOpen') languageId = message.params.textDocument.languageId;
            else if (message.method === 'textDocument/completion') send({ id: message.id, result: [{ label: 'WORKDIR-' + languageId }] });
            else if (message.method === 'exit') process.exit(0);
            else if (message.id !== undefined && message.method) send({ id: message.id, result: null });
          }
        });
        """;

    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-Dockerfile-").FullName;
    string ServerPath => Path.Combine(directory, "docker-langserver");

    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package,
        environment: new Dictionary<string, string?> { ["OD_DOCKERFILE_LSP_BIN"] = ServerPath });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    async Task<JsonElement> WaitAsync(string what, Func<Task<JsonElement>> read, Func<JsonElement, bool> done)
    {
        JsonElement last = default;
        for (int i = 0; i < 100; i++) {
            last = await read();
            if (done(last)) return last;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{what}: {last}\n{Ide.Output}");
        return last;
    }

    [Fact]
    public async Task Dockerfile_IsHighlighted_SaysWhatIsMissing_AndIsServedOnceInstalled()
    {
        var ct = TestContext.Current.CancellationToken;
        string dockerfile = Path.Combine(directory, "Dockerfile"), variant = Path.Combine(directory, "Dockerfile.dev");
        await File.WriteAllTextAsync(dockerfile, "FROM alpine:3\nRUN echo hello\n", ct);
        await File.WriteAllTextAsync(variant, "FROM alpine:3\n\n", ct);

        await OpenAsync(dockerfile);
        var textMate = await WaitAsync("highlighting", () => Ide.InvokeAsync("od.active-editor.textmate"), r => r.GetProperty("usesTextMate").GetBoolean());
        Assert.Equal("dockerfile", textMate.GetProperty("languageId").GetString());
        Assert.True(textMate.GetProperty("tokens").EnumerateArray().Select(t => t.GetProperty("foreground").ToString()).Distinct().Count() > 1, textMate.ToString());

        // Not installed: a message in the Error List, with the manual page as its help link.
        await WaitAsync("missing-server message", () => Ide.InvokeAsync("od.error-list"),
            r => r.ToString().Contains("dockerfile-language-server-nodejs", StringComparison.Ordinal) && r.ToString().Contains("https://opendevelop.net/manual/dockerfile", StringComparison.Ordinal));

        // Installed while the IDE runs: the next Dockerfile that opens is served, and the message goes.
        await File.WriteAllTextAsync(ServerPath, Server.ReplaceLineEndings("\n"), ct);
        await OpenAsync(variant);
        await WaitAsync("message removed", () => Ide.InvokeAsync("od.error-list"), r => !r.ToString().Contains("dockerfile-language-server-nodejs", StringComparison.Ordinal));
        foreach (string path in new[] { variant, dockerfile })
            await WaitAsync("completion in " + path, () => Ide.InvokeAsync("od.completions", path, 2, 1), r => r.ToString().Contains("WORKDIR-dockerfile", StringComparison.Ordinal));

        // Ctrl+Space in the editor itself: the file type's completion binding is attached by the file's name.
        await OpenAsync(dockerfile);
        await Ide.InvokeAsync("od.editor.complete");
        await WaitAsync("completion window", () => Ide.InvokeAsync("od.editor.completion-status"), r => r.GetProperty("open").GetBoolean());
    }
}
