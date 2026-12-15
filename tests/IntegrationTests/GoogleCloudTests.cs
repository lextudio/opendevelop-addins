using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Google Cloud add-in in the installed IDE: an out-of-process OpenDevelop.Extensibility extension. Neither journey needs a
/// Google account or gcloud; the logic is covered by the unit tests behind a fake command runner.
/// </summary>
public sealed class GoogleCloudTests() : AddInTestBase("GoogleCloud", "GoogleCloud.addin")
{
    const string Window = "ICSharpCode.GoogleCloud.GoogleCloudToolWindow";
    const string ServicesJson = """
        [{"apiVersion":"serving.knative.dev/v1","kind":"Service","metadata":{"name":"web","labels":{"cloud.googleapis.com/location":"us-central1"}},
          "status":{"url":"https://web-abc-uc.a.run.app","latestReadyRevisionName":"web-00001-abc","conditions":[{"type":"Ready","status":"True"}]}},
         {"apiVersion":"serving.knative.dev/v1","kind":"Service","metadata":{"name":"api","labels":{"cloud.googleapis.com/location":"europe-west1"}},
          "status":{"url":"https://api-abc-ew.a.run.app","latestReadyRevisionName":"api-00002-def","conditions":[{"type":"Ready","status":"False"}]}}]
        """;

    // A shell script standing in for gcloud (Linux and macOS): the IDE and the add-in host run for real, only the CLI is canned. The file "mode"
    // beside it switches the answers, so one IDE can show the success and the failure of the same window.
    readonly string fakeDirectory = Path.Combine(Path.GetTempPath(), "od-fake-gcloud-" + Guid.NewGuid().ToString("N"));

    string FakeGcloud => Path.Combine(fakeDirectory, "gcloud");

    protected override Task<AddInIde> StartIdeAsync()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The canned gcloud is a shell script.");
        Directory.CreateDirectory(fakeDirectory);
        File.WriteAllText(Path.Combine(fakeDirectory, "services.json"), ServicesJson);
        File.WriteAllText(FakeGcloud, """
            #!/bin/sh
            dir=$(dirname "$0")
            case "$1" in
              --version) echo "Google Cloud SDK 999.0.0"; echo "core 2026.01.01" ;;
              config) echo '{"core":{"account":"dev@example.com","project":"demo-project"},"run":{"region":"us-central1"}}' ;;
              auth) echo '[{"account":"dev@example.com","status":"ACTIVE"}]' ;;
              run)
                if [ "$(cat "$dir/mode" 2>/dev/null)" = "fail" ]; then
                  echo "ERROR: (gcloud.run) PERMISSION_DENIED: Cloud Run Admin API has not been used in project demo-project before." >&2
                  exit 1
                fi
                case "$2 $3" in
                  "services list") cat "$dir/services.json" ;;
                  "services logs") echo "2026-01-01 request GET /"; echo "2026-01-01 listening on 8080" ;;
                esac ;;
              *) echo "unexpected: $*" >&2; exit 2 ;;
            esac
            """.Replace("\r", "") + "\n");
        File.SetUnixFileMode(FakeGcloud, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return AddInIde.StartAsync(Package, environment: new Dictionary<string, string?> { ["OD_GCLOUD"] = FakeGcloud });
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
    public async Task GoogleCloud_ShowsServicesLogsAndGcloudErrors_FromACannedGcloud()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.GoogleCloud.ShowGoogleCloudCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        var status = await ReadAsync("StatusText", t => t.Contains("Account: dev@example.com"));
        Assert.Contains("gcloud 999.0.0", status);
        Assert.Contains("Project: demo-project", status);
        Assert.Contains("Region: us-central1", status);
        Assert.Equal("2 Cloud Run services. Deploy with Tools > Deploy to Cloud Run.", await ReadAsync("FooterText", t => t.Length > 0 && !t.StartsWith("0 ")));

        // Services are sorted by name, so "api" is first.
        var selected = await Ide.InvokeAsync("od.extension-tool-window.select", Window, "ServiceList", 1);
        Assert.Equal(2, selected.GetProperty("count").GetInt32());
        Assert.Equal(1, selected.GetProperty("selected").GetInt32());
        Assert.Equal("web\n\nRegion: us-central1\nURL: https://web-abc-uc.a.run.app\nReady: Yes\nLatest revision: web-00001-abc",
            await ReadAsync("DetailsText", t => t.StartsWith("web")));
        await Ide.InvokeAsync("od.extension-tool-window.select", Window, "ServiceList", 0);
        Assert.Contains("Ready: No", await ReadAsync("DetailsText", t => t.StartsWith("api")));

        await Ide.InvokeAsync("od.extension-tool-window.select", Window, "ServiceList", 1);
        await ReadAsync("DetailsText", t => t.StartsWith("web"));
        var clicked = await Ide.InvokeAsync("od.extension-tool-window.click", Window, "LogsButton");
        Assert.True(clicked.GetProperty("executed").GetBoolean(), clicked.ToString());
        var output = "";
        for (int i = 0; i < 100 && !output.Contains("listening on 8080"); i++) {
            output = (await Ide.InvokeAsync("od.output-text", "Google Cloud")).ToString();
            if (!output.Contains("listening on 8080")) await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.Contains("--- web (us-central1) ---", output);
        Assert.Contains("listening on 8080", output);

        // gcloud failing shows its own message instead of an empty list.
        File.WriteAllText(Path.Combine(fakeDirectory, "mode"), "fail");
        await Ide.InvokeAsync("od.extension-tool-window.click", Window, "RefreshButton");
        Assert.Contains("PERMISSION_DENIED", await ReadAsync("FooterText", t => t.Contains("PERMISSION_DENIED")));
    }

    [Fact]
    public async Task GoogleCloud_Opens_AsAnExtensionToolWindow()
    {
        // Tools > Google Cloud shows the Remote UI window; its status line reports gcloud's state from the add-in host,
        // whether or not gcloud is installed on this machine.
        const string window = "ICSharpCode.GoogleCloud.GoogleCloudToolWindow";
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.GoogleCloud.ShowGoogleCloudCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The Google Cloud command did not run: " + ran);
        JsonElement status = default;
        for (int i = 0; i < 100; i++) {
            status = await Ide.InvokeAsync("od.extension-tool-window.read", window, "StatusText");
            // The window exists before the add-in host's data reaches it, and then the text is still empty.
            if (status.GetProperty("success").GetBoolean() && status.GetProperty("text").GetString() != "")
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(status.GetProperty("success").GetBoolean(), "The Google Cloud window did not show: " + status);
        Assert.StartsWith("gcloud", status.GetProperty("text").GetString());
        var details = await Ide.InvokeAsync("od.extension-tool-window.read", window, "DetailsText");
        Assert.Equal("Select a service to see its details.", details.GetProperty("text").GetString());
    }

    [Fact]
    public async Task GoogleCloud_UsesTheGcloudChosenInOptions()
    {
        // OD_GCLOUD names a gcloud of version 999.0.0; the Options page chooses another, which must win over it.
        var chosen = Path.Combine(fakeDirectory, "chosen-gcloud");
        File.WriteAllText(chosen, "#!/bin/sh\nif [ \"$1\" = \"--version\" ]; then echo 'Google Cloud SDK 777.0.0'; exit 0; fi\nexec \"$(dirname \"$0\")/gcloud\" \"$@\"\n");
        File.SetUnixFileMode(chosen, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        const string page = "ICSharpCode.GoogleCloud.GoogleCloudOptionsPage";

        var saved = await Ide.InvokeAsync("od.options.extension-options-page", page, "PathBox", chosen);
        Assert.True(saved.GetProperty("saved").GetBoolean(), saved.ToString());
        // The page writes its settings without awaiting them; the window's Refresh then reads the new value.
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "ICSharpCode.GoogleCloud.ShowGoogleCloudCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        await ReadAsync("StatusText", t => t.Contains("gcloud "));
        await Ide.InvokeAsync("od.extension-tool-window.click", Window, "RefreshButton");
        Assert.Contains("gcloud 777.0.0", await ReadAsync("StatusText", t => t.Contains("gcloud 777.0.0")));
    }
}
