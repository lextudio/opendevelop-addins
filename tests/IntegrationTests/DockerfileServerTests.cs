using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The real docker-langserver in the installed IDE. Opt-in: OD_DOCKERFILE_LSP_TEST_BIN names an installed server, such as
/// the one <c>npm install --global --prefix DIR dockerfile-language-server-nodejs</c> puts at DIR/bin/docker-langserver.
/// </summary>
public sealed class DockerfileServerTests() : AddInTestBase("ContainerManager", "ContainerManager.addin")
{
    const string Dockerfile = """
        ARG VERSION=3
        FROM alpine:$VERSION AS build
        MAINTAINER someone
        FROM scratch
        COPY --from=build /etc/hosts /hosts
        EXPOSE 8080
        FOO bar
        RUN echo a && \
        echo b

        """;

    static string? Server => Environment.GetEnvironmentVariable("OD_DOCKERFILE_LSP_TEST_BIN");
    readonly string directory = Directory.CreateTempSubdirectory("OpenDevelop-DockerServer-").FullName;

    public override async ValueTask InitializeAsync()
    {
        Assert.SkipUnless(File.Exists(Server), "OD_DOCKERFILE_LSP_TEST_BIN names no docker-langserver.");
        await base.InitializeAsync();
    }

    // Found on the PATH, as after a global npm install, and not through OD_DOCKERFILE_LSP_BIN.
    protected override Task<AddInIde> StartIdeAsync() => AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> {
        ["OD_DOCKERFILE_LSP_BIN"] = null,
        ["PATH"] = Path.GetDirectoryName(Server) + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"),
    });

    public override async ValueTask DisposeAsync()
    {
        if (Ide != null) await base.DisposeAsync();
        try { Directory.Delete(directory, true); } catch (IOException) { }
    }

    async Task<string> WaitAsync(string what, Func<Task<JsonElement>> read, Func<string, bool> done)
    {
        string last = "";
        for (int i = 0; i < 100; i++) {
            last = (await read()).ToString();
            if (done(last)) return last;
            await Task.Delay(200, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{what}: {last}\n{Ide.Output}");
        return last;
    }

    [Fact]
    public async Task EveryFeature_WorksWithTheRealServer()
    {
        string path = Path.Combine(directory, "Dockerfile");
        string text = Dockerfile.ReplaceLineEndings("\n");
        await File.WriteAllTextAsync(path, text, TestContext.Current.CancellationToken);
        await OpenAsync(path);

        // Checks: in the service, the Error List and the editor; gone again once the text is right.
        await WaitAsync("problems", () => Ide.InvokeAsync("od.error-list"), r => r.Contains("Unknown instruction: FOO", StringComparison.Ordinal) && r.Contains("MAINTAINER", StringComparison.Ordinal));
        await WaitAsync("squiggle", () => Ide.InvokeAsync("od.editor.error-tags"), r => r.Contains("Unknown instruction: FOO", StringComparison.Ordinal));
        Assert.DoesNotContain("dockerfile-language-server-nodejs", (await Ide.InvokeAsync("od.error-list")).ToString());

        // Completion, also while typing in the editor.
        string completions = (await Ide.InvokeAsync("od.completions", path, 10, 1)).ToString();
        Assert.Contains("\"WORKDIR\"", completions);
        Assert.Contains("\"HEALTHCHECK CMD\"", completions);
        Assert.Contains("--from=", (await Ide.InvokeAsync("od.completions", path, 5, 6)).ToString());

        Assert.Contains("docs.docker.com", (await Ide.InvokeAsync("od.quick-info", path, 6, 3)).ToString());
        var definition = (await Ide.InvokeAsync("od.go-to-definition", path, 5, 14)).GetProperty("targets")[0];
        Assert.Equal(2, definition.GetProperty("line").GetInt32());
        var format = (await Ide.InvokeAsync("od.format", path)).GetProperty("edits")[0];
        Assert.Equal((9, "    "), (format.GetProperty("startLine").GetInt32(), format.GetProperty("newText").GetString()));
        Assert.True((await Ide.InvokeAsync("od.semantic-tokens", path)).GetProperty("count").GetInt32() > 10);

        await Ide.InvokeAsync("od.show-pad", "Outline");
        await WaitAsync("outline pad", () => Ide.InvokeAsync("od.outline-pad.content"), r => r.Contains("EXPOSE", StringComparison.Ordinal));

        await Ide.InvokeAsync("od.editor.type-text", "WOR", text.Length);
        await WaitAsync("completion window", () => Ide.InvokeAsync("od.editor.completion-status"), r => r.Contains("\"selected\":\"WORKDIR\"", StringComparison.Ordinal));

        var replaced = await Ide.InvokeAsync("od.file.replace-text", path, "FOO bar\n", "");
        await WaitAsync("problem gone after the edit (" + replaced + ")", () => Ide.InvokeAsync("od.error-list"), r => !r.Contains("FOO", StringComparison.Ordinal));

        // A variant is served by the same rules.
        string variant = Path.Combine(directory, "Dockerfile.dev");
        await File.WriteAllTextAsync(variant, "FROM alpine\nBAR x\n", TestContext.Current.CancellationToken);
        await OpenAsync(variant);
        await WaitAsync("problem in the variant", () => Ide.InvokeAsync("od.error-list"), r => r.Contains("Unknown instruction: BAR", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RenameAndQuickFixes_WorkWithTheRealServer()
    {
        var ct = TestContext.Current.CancellationToken;
        string fixes = Path.Combine(directory, "Dockerfile.fixes");
        await File.WriteAllTextAsync(fixes, "from alpine\n", ct);
        await OpenAsync(fixes);
        await WaitAsync("casing problem", () => Ide.InvokeAsync("od.error-list"), r => r.Contains("uppercase", StringComparison.OrdinalIgnoreCase));
        // The light bulb offers the server's fix at the caret and applies it to the editor.
        string offered = await WaitAsync("light bulb", () => Ide.InvokeAsync("od.editor.bulb-actions", fixes, 1), r => r.Contains("uppercase", StringComparison.OrdinalIgnoreCase));
        string title = System.Text.RegularExpressions.Regex.Match(offered, "\"([^\"]*uppercase[^\"]*)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
        var executed = await Ide.InvokeAsync("od.editor.bulb-actions", fixes, 1, title);
        await WaitAsync("fixed text (" + executed + ")", () => Ide.InvokeAsync("od.active-view"), r => r.Contains("FROM alpine", StringComparison.Ordinal));
        await WaitAsync("casing problem gone", () => Ide.InvokeAsync("od.error-list"), r => !r.Contains("uppercase", StringComparison.OrdinalIgnoreCase));

        // A stage is renamed where it is declared and where it is used; an instruction is no name.
        string stages = Path.Combine(directory, "Dockerfile.stages");
        await File.WriteAllTextAsync(stages, "FROM alpine AS build\nFROM scratch\nCOPY --from=build /etc/hosts /hosts\n", ct);
        await OpenAsync(stages);
        Assert.False((await Ide.InvokeAsync("od.rename-symbol", stages, 2, 2, "x")).GetProperty("success").GetBoolean());
        var renamed = await Ide.InvokeAsync("od.rename-symbol", stages, 1, 17, "base");
        Assert.True(renamed.GetProperty("success").GetBoolean(), renamed.ToString());
        Assert.Equal("build", renamed.GetProperty("oldName").GetString());
        Assert.Equal("FROM alpine AS base\nFROM scratch\nCOPY --from=base /etc/hosts /hosts\n", await File.ReadAllTextAsync(stages, ct));
    }
}
