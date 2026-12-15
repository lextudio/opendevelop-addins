using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The AWS Lambda add-in in the installed IDE: an out-of-process OpenDevelop.Extensibility extension. The journey needs no AWS
/// account and no aws; the logic is covered by the unit tests behind a fake command runner. A real deploy is a manual check.
/// </summary>
public sealed class AwsLambdaTests() : AddInTestBase("AwsLambda", "AwsLambda.addin")
{
    const string Window = "ICSharpCode.AwsLambda.AwsLambdaToolWindow";
    const string FunctionsJson = """
        {"Functions":[{"FunctionName":"web","Runtime":"dotnet10","FunctionArn":"arn:aws:lambda:eu-west-1:123456789012:function:web","MemorySize":512,"State":"Active","LastModified":"2026-01-01T00:00:00.000+0000"},
                      {"FunctionName":"api","Runtime":"dotnet8","FunctionArn":"arn:aws:lambda:eu-west-1:123456789012:function:api","MemorySize":256,"State":"Failed"}]}
        """;

    // A shell script standing in for aws (Linux and macOS): the IDE and the add-in host run for real, only the CLI is canned.
    // The file "mode" beside it switches the answers, so one IDE can show the success and the failure of the same window.
    readonly string fakeDirectory = Path.Combine(Path.GetTempPath(), "od-fake-aws-" + Guid.NewGuid().ToString("N"));

    string FakeAws => Path.Combine(fakeDirectory, "aws");

    protected override Task<AddInIde> StartIdeAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The canned aws is a shell script.");
        Directory.CreateDirectory(fakeDirectory);
        File.WriteAllText(Path.Combine(fakeDirectory, "functions.json"), FunctionsJson);
        File.WriteAllText(FakeAws, """
            #!/bin/sh
            dir=$(dirname "$0")
            case "$1" in
              --version) echo "aws-cli/2.99.0 Python/3.13 Test/1 exe/x86_64" ;;
              configure) echo "eu-west-1" ;;
              sts) echo '{"UserId":"AIDA","Account":"123456789012","Arn":"arn:aws:iam::123456789012:user/dev"}' ;;
              lambda)
                if [ "$(cat "$dir/mode" 2>/dev/null)" = "fail" ]; then
                  echo "An error occurred (AccessDeniedException) when calling the ListFunctions operation" >&2
                  exit 254
                fi
                cat "$dir/functions.json" ;;
              logs) echo "2026-01-01T00:00:00 START RequestId: 1"; echo "2026-01-01T00:00:01 END RequestId: 1" ;;
              *) echo "unexpected: $*" >&2; exit 2 ;;
            esac
            """.Replace("\r", "") + "\n");
        File.SetUnixFileMode(FakeAws, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> { ["OD_AWS"] = FakeAws });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try { Directory.Delete(fakeDirectory, recursive: true); } catch (IOException) { }
    }

    async Task<string> ReadAsync(string element, Func<string, bool> ready)
    {
        JsonElement read = default;
        for (int i = 0; i < 100; i++) {
            read = await Ide.InvokeAsync("od.extension-tool-window.read", Window, element);
            if (read.GetProperty("success").GetBoolean() && read.GetProperty("text").GetString() is { } text && ready(text))
                return text;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Fail($"{element} never showed the expected text: {read}");
        return "";
    }

    [Fact]
    public async Task AwsLambda_ShowsFunctionsLogsAndAwsErrors_FromACannedAws()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.AwsLambda.ShowAwsLambdaCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        var status = await ReadAsync("StatusText", t => t.Contains("Account: 123456789012"));
        Assert.Contains("aws 2.99.0", status);
        Assert.Contains("Region: eu-west-1", status);
        Assert.Equal("2 Lambda functions. Deploy with Tools > Deploy to Lambda.", await ReadAsync("FooterText", t => t.Length > 0 && !t.StartsWith("0 ")));

        // Functions are sorted by name, so "api" is first.
        var selected = await Ide.InvokeAsync("od.extension-tool-window.select", Window, "FunctionList", 1);
        Assert.Equal(2, selected.GetProperty("count").GetInt32());
        Assert.Contains("Runtime: dotnet10", await ReadAsync("DetailsText", t => t.StartsWith("web")));
        await Ide.InvokeAsync("od.extension-tool-window.select", Window, "FunctionList", 0);
        Assert.Contains("State: Failed", await ReadAsync("DetailsText", t => t.StartsWith("api")));

        await Ide.InvokeAsync("od.extension-tool-window.select", Window, "FunctionList", 1);
        await ReadAsync("DetailsText", t => t.StartsWith("web"));
        var clicked = await Ide.InvokeAsync("od.extension-tool-window.click", Window, "LogsButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), clicked.ToString());
        var output = "";
        for (int i = 0; i < 100 && !output.Contains("END RequestId"); i++) {
            output = (await Ide.InvokeAsync("od.output-text", "AWS Lambda")).ToString();
            if (!output.Contains("END RequestId")) await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Contains("--- web (eu-west-1) ---", output);

        // aws failing shows its own message instead of an empty list.
        File.WriteAllText(Path.Combine(fakeDirectory, "mode"), "fail");
        await Ide.InvokeAsync("od.extension-tool-window.click", Window, "RefreshButton");
        Assert.Contains("AccessDeniedException", await ReadAsync("FooterText", t => t.Contains("AccessDeniedException")));
    }
}
