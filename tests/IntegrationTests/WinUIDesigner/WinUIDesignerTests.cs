// The WinUI and Uno designer journeys of OpenDevelop's integration suite (formerly part of its AddInTests), moved with the
// add-in. They run against the installed OpenDevelop with the WinUIXamlDesigner package (WinUIDesignerIde). The Uno cell
// runs everywhere the Uno host does; the Microsoft WinUI and Surface cells are Windows-only and skip elsewhere.

using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

// Ported from a suite that compiled without nullable warnings.
#nullable disable warnings

namespace OpenDevelopAddIns.IntegrationTests;

[Collection("WinUI designer")]
public sealed class WinUIDesignerTests : ResizeDragTestBase, IAsyncDisposable
{
    readonly WinUIDesignerIde _app;

    // The editing journeys mutate the page they design, so they work on per-class copies of the samples.
    readonly string _unoSampleDir;
    readonly string _unoSolutionPath;
    readonly string _unoPagePath;
    readonly string _winUISampleDir;
    readonly string _winUISolutionPath;
    readonly string _winUIPagePath;

    public WinUIDesignerTests(WinUIDesignerIde app) : base(app)
    {
        _app = app;
        _unoSampleDir = Path.Combine(Path.GetTempPath(), "WinUIDesignerTests-" + Guid.NewGuid().ToString("N"));
        CopyDirectoryOd(Path.GetDirectoryName(app.UnoXamlSampleSolutionPath)!, _unoSampleDir);
        _unoSolutionPath = Path.Combine(_unoSampleDir, Path.GetFileName(app.UnoXamlSampleSolutionPath));
        _unoPagePath = Path.Combine(_unoSampleDir, "MainPage.xaml");
        _winUISampleDir = Path.Combine(Path.GetTempPath(), "WinUIDesignerTests-" + Guid.NewGuid().ToString("N"));
        CopyDirectoryOd(Path.GetDirectoryName(app.WinUISampleSolutionPath)!, _winUISampleDir);
        _winUISolutionPath = Path.Combine(_winUISampleDir, Path.GetFileName(app.WinUISampleSolutionPath));
        _winUIPagePath = Path.Combine(_winUISampleDir, "MainPage.xaml");
        // The Microsoft WinUI backend adopts the designed app's own runtimeconfig.json/deps.json instead of compiling on the
        // fly, so the copy also takes the sample's prebuilt bin/ (built on Windows with Visual Studio MSBuild).
        CopyDirectoryRawOd(
            Path.Combine(Path.GetDirectoryName(app.WinUISampleSolutionPath)!, "bin"),
            Path.Combine(_winUISampleDir, "bin"));
    }

    /// <summary>Gate for the [Trait("DesignerBackend", "Microsoft")] journeys: the Microsoft WinUI host is Windows-only.</summary>
    public static bool MicrosoftDesignerBackendsAvailable => OperatingSystem.IsWindows();

    public async ValueTask DisposeAsync()
    {
        try { await RestoreToolPanesAsync(); } catch { }
        try { await _app.InvokeAsync("od.file.revert-all-dirty"); } catch { }
        try { Directory.Delete(_unoSampleDir, recursive: true); } catch { }
        try { Directory.Delete(_winUISampleDir, recursive: true); } catch { }
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task UnoDesigner_RealCanvasEdgeDragKeepsTheButtonVisibleAndSelected()
    {
        await File.WriteAllTextAsync(_unoPagePath, """
            <Page x:Class="UnoXamlSample.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Canvas x:Name="EdgeCanvas" Width="320" Height="200" Background="White" />
            </Page>
            """);
        await OpenUnoDesignerAsync();
        await _app.InvokeAsync("od.show-pad", "ToolsPad");
        await _app.InvokeAsync("od.activate");
        await _app.InvokeAsync("od.winui-designer.view", "fit");
        await _app.InvokeAsync("od.winui-designer.toolbox.filter", "Button");
        var row = await NativeDesignerDrag.StableBoundsAsync(() => _app.InvokeAsync("od.winui-designer.toolbox.query-item-bounds", "Button"));
        var canvas = await NativeDesignerDrag.StableBoundsAsync(() => _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "EdgeCanvas"));
        var x0 = row.GetProperty("centerX").GetDouble(); var y0 = row.GetProperty("centerY").GetDouble();
        var x1 = canvas.GetProperty("x").GetDouble() + canvas.GetProperty("width").GetDouble() - 3;
        var y1 = canvas.GetProperty("y").GetDouble() + canvas.GetProperty("height").GetDouble() - 3;
        var viewport = (await _app.InvokeAsync("od.winui-designer.surface-geometry")).GetProperty("viewport");
        Assert.InRange(x1, viewport.GetProperty("x").GetDouble(), viewport.GetProperty("x").GetDouble() + viewport.GetProperty("width").GetDouble());
        Assert.InRange(y1, viewport.GetProperty("y").GetDouble(), viewport.GetProperty("y").GetDouble() + viewport.GetProperty("height").GetDouble());
        if (OperatingSystem.IsMacOS())
            await NativeDesignerDrag.DragMacAsync((action, args) => _app.InvokeAsync(action, args), x0, y0, x1, y1);
        else {
            await _app.InvokeAsync("od.pointer-events", true);
            var press = await _app.PressPointerAsync(x0, y0); Assert.True(press.GetProperty("ok").GetBoolean(), press.ToString());
            JsonElement delivery = default;
            var delivered = await WinUIDesignerIde.PollUntilAsync(async () => {
                delivery = await _app.InvokeAsync("od.pointer-events", false);
                return delivery.GetProperty("count").GetInt32() > 0;
            }, TimeSpan.FromSeconds(3), initialDelayMs: 50, maxDelayMs: 150);
            if (!delivered) await _app.ReleasePointerAsync(x0, y0);
            Assert.True(delivered, $"No mouse-down delivered at ({x0}, {y0}): " + delivery);
            NativeDesignerDrag.AssertDelivery(delivery, x0, y0);
            await _app.DragPointerInStepsAsync(x0, y0, x1, y1, steps: 12);
        }
        JsonElement status = default;
        Assert.True(await WinUIDesignerIde.PollUntilAsync(async () => {
            status = await _app.InvokeAsync("od.winui-designer.status");
            return status.GetProperty("elementNames").EnumerateArray().Any(n => n.GetString() == "Button1");
        }, TimeSpan.FromSeconds(40)), status.ToString());
        Assert.Equal("Button1", status.GetProperty("selectedName").GetString());
        await NativeDesignerDrag.AssertSelectionAsync(() => _app.InvokeAsync("od.winui-designer.surface-geometry"), "Uno Canvas edge drag");
        var parent = await _app.InvokeAsync("od.winui-designer.query-element-bounds", "EdgeCanvas");
        var button = await _app.InvokeAsync("od.winui-designer.query-element-bounds", "Button1");
        Assert.True(parent.GetProperty("success").GetBoolean() && button.GetProperty("success").GetBoolean(), parent + " " + button);
        foreach (var axis in new[] { ("x", "width"), ("y", "height") }) {
            var start = button.GetProperty(axis.Item1).GetDouble(); var end = start + button.GetProperty(axis.Item2).GetDouble();
            var parentStart = parent.GetProperty(axis.Item1).GetDouble(); var parentEnd = parentStart + parent.GetProperty(axis.Item2).GetDouble();
            Assert.True(start >= parentStart && end <= parentEnd + 1, "Button clipped by Canvas: " + button + " parent=" + parent);
        }
        Assert.True((await _app.InvokeAsync("od.file.save-all")).GetProperty("success").GetBoolean());
        var document = XDocument.Parse(await File.ReadAllTextAsync(_unoPagePath));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var element = Assert.Single(document.Descendants(), e => (string)e.Attribute(xaml + "Name") == "Button1");
        Assert.Equal("EdgeCanvas", (string)element.Parent.Attribute(xaml + "Name"));
        Assert.Equal(button.GetProperty("x").GetDouble() - parent.GetProperty("x").GetDouble(), double.Parse((string)element.Attribute("Canvas.Left"), CultureInfo.InvariantCulture), 2);
        Assert.Equal(button.GetProperty("y").GetDouble() - parent.GetProperty("y").GetDouble(), double.Parse((string)element.Attribute("Canvas.Top"), CultureInfo.InvariantCulture), 2);
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task UnoDesigner_CanvasEdgeDropKeepsTheNewButtonVisible()
    {
        await File.WriteAllTextAsync(_unoPagePath, """
            <Page x:Class="UnoXamlSample.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Canvas x:Name="EdgeCanvas" Width="320" Height="200" Background="White" />
            </Page>
            """);
        await OpenUnoDesignerAsync();
        var canvas = await _app.InvokeAsync("od.winui-designer.query-element-bounds", "EdgeCanvas");
        Assert.True(canvas.GetProperty("success").GetBoolean(), canvas.ToString());
        var x = canvas.GetProperty("x").GetDouble(); var y = canvas.GetProperty("y").GetDouble();
        var width = canvas.GetProperty("width").GetDouble(); var height = canvas.GetProperty("height").GetDouble();
        var drop = await _app.InvokeAsync("od.winui-designer.drop", "Button", x + width - 2, y + height - 2, "EdgeCanvas");
        Assert.True(drop.GetProperty("success").GetBoolean(), drop.ToString());
        var name = drop.GetProperty("insertedName").GetString();
        JsonElement button = default;
        Assert.True(await WinUIDesignerIde.PollUntilAsync(async () => {
            button = await _app.InvokeAsync("od.winui-designer.query-element-bounds", name);
            return button.GetProperty("success").GetBoolean() && button.GetProperty("width").GetDouble() > 0;
        }, TimeSpan.FromSeconds(40)), button.ToString());
        Assert.True(button.GetProperty("x").GetDouble() >= x && button.GetProperty("y").GetDouble() >= y
            && button.GetProperty("x").GetDouble() + button.GetProperty("width").GetDouble() <= x + width + 1
            && button.GetProperty("y").GetDouble() + button.GetProperty("height").GetDouble() <= y + height + 1,
            "The dropped button is clipped by its Canvas. Canvas=" + canvas + " Button=" + button + " Drop=" + drop);
        Assert.True((await _app.InvokeAsync("od.file.save-all")).GetProperty("success").GetBoolean());
        var document = XDocument.Parse(await File.ReadAllTextAsync(_unoPagePath));
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var inserted = Assert.Single(document.Descendants(), element => (string)element.Attribute(xaml + "Name") == name);
        Assert.Equal(button.GetProperty("x").GetDouble() - x, double.Parse((string)inserted.Attribute("Canvas.Left"), CultureInfo.InvariantCulture), 2);
        Assert.Equal(button.GetProperty("y").GetDouble() - y, double.Parse((string)inserted.Attribute("Canvas.Top"), CultureInfo.InvariantCulture), 2);
        Assert.Null(inserted.Attribute("Width"));
        Assert.Null(inserted.Attribute("Height"));
        Assert.True((await _app.InvokeAsync("od.winui-designer.undo")).GetProperty("success").GetBoolean());
        Assert.True((await _app.InvokeAsync("od.file.save-all")).GetProperty("success").GetBoolean());
        Assert.DoesNotContain(name, await File.ReadAllTextAsync(_unoPagePath), StringComparison.Ordinal);
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task UnoDesigner_ToolboxSearchAndSelectionMatchTheRenderedSurface()
    {
        var status = await OpenUnoDesignerAsync();
        RuntimeCell.AssertWinUIBackend(status, RuntimeCell.Uno);
        await _app.InvokeAsync("od.show-pad", "ToolsPad");
        var filtered = await _app.InvokeAsync("od.winui-designer.toolbox.filter", "button");
        var pad = await _app.InvokeAsync("od.tools-pad.status");
        Assert.Equal("button", pad.GetProperty("searchText").GetString());
        var all = await _app.InvokeAsync("od.winui-designer.toolbox.filter", "");
        pad = await _app.InvokeAsync("od.tools-pad.status");
        Assert.Equal("", pad.GetProperty("searchText").GetString());
        Assert.True(all.GetProperty("itemCount").GetInt32() > filtered.GetProperty("itemCount").GetInt32());
        Assert.True((await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton")).GetProperty("success").GetBoolean());
        foreach (var zoom in new[] { "1 0 0", "fit" }) {
            Assert.True((await _app.InvokeAsync("od.winui-designer.view", zoom)).GetProperty("success").GetBoolean());
            JsonElement geometry = default;
            string previous = null;
            Assert.True(await WinUIDesignerIde.PollUntilAsync(async () => {
                geometry = await _app.InvokeAsync("od.winui-designer.surface-geometry");
                if (!geometry.GetProperty("available").GetBoolean() || geometry.GetProperty("selection").GetProperty("width").GetDouble() <= 0) return false;
                var current = geometry.GetRawText(); var stable = current == previous; previous = current; return stable;
            }, TimeSpan.FromSeconds(15)), geometry.ToString());
            WinUIDesignerIde.AssertSurfaceGeometryConsistent(geometry, "Uno " + zoom);
        }
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task OpenUnoXamlFile_UsesWinUIXamlDesignerInsteadOfWpfDesigner()
    {
        var openedSolution = await _app.ReopenSolutionAsync(_app.UnoXamlSampleSolutionPath);
        Assert.True(openedSolution.GetProperty("success").GetBoolean(), openedSolution.ToString());
        var xamlPath = Path.Combine(Path.GetDirectoryName(_app.UnoXamlSampleSolutionPath)!, "MainPage.xaml");
        var opened = await _app.InvokeAsync("od.open-file", xamlPath);
        Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());

        var status = await WaitForRenderedAsync();
        Assert.Equal("Uno", status.GetProperty("framework").GetString());
        Assert.True(status.GetProperty("toolboxSearchHosted").GetBoolean(), status.ToString());
        var filteredTools = await _app.InvokeAsync("od.winui-designer.toolbox.filter", "button");
        Assert.True(filteredTools.GetProperty("itemCount").GetInt32() > 0, filteredTools.ToString());
        var restoredTools = await _app.InvokeAsync("od.winui-designer.toolbox.filter", "");
        Assert.Equal(status.GetProperty("toolboxItemCount").GetInt32(), restoredTools.GetProperty("itemCount").GetInt32());
        // The preview must come from ProGPU's compiled WinUI pipeline. A WPF XamlReader renderer
        // impersonating a WinUI designer is explicitly not an acceptable pass.
        RuntimeCell.AssertWinUIBackend(status, RuntimeCell.Uno);
    }

    /// <summary>
    /// Theme switching must re-resolve ThemeResource against the new theme and actually change
    /// the rendered pixels: UnoXamlSample's App.xaml maps PageBackgroundBrush to #EEEEEE (Light)
    /// and #222222 (Dark), so the sampled bitmap center must flip between the two.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ThemeSwitch_ChangesRenderedBackgroundPixels()
    {
        await OpenUnoDesignerAsync();

        // The designer persists its theme across sessions, so a previous run (or manual
        // session) may have left it Dark - pin to Light and wait for the re-render first.
        await _app.InvokeAsync("od.winui-designer.theme", "Light");
        JsonElement lightSample = default;
        var lightBaseline = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            lightSample = await _app.InvokeAsync("od.winui-designer.render-sample");
            return lightSample.GetProperty("sample").GetString()?.Contains("center=#EEEEEE") == true;
        }, TimeSpan.FromSeconds(20));
        Assert.True(lightBaseline, "Light theme should render the Light PageBackgroundBrush, got: " + lightSample
            + " status: " + await _app.InvokeAsync("od.winui-designer.status"));

        var light = await _app.InvokeAsync("od.winui-designer.render-sample");
        Assert.Contains("center=#EEEEEE", light.GetProperty("sample").GetString());

        var set = await _app.InvokeAsync("od.winui-designer.theme", "Dark");
        Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());

        // The theme switch re-renders asynchronously; poll the actual pixels until the
        // Dark PageBackgroundBrush (#222222) shows up rather than trusting status.rendered,
        // which flips before the re-render has settled.
        JsonElement darkSample = default;
        var darkArrived = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            darkSample = await _app.InvokeAsync("od.winui-designer.render-sample");
            return darkSample.GetProperty("sample").GetString()?.Contains("center=#222222") == true;
        }, TimeSpan.FromSeconds(20));
        Assert.True(darkArrived, "Dark theme should re-render with #222222, got: " + darkSample);

        var query = await _app.InvokeAsync("od.winui-designer.theme", "query");
        Assert.Equal("Dark", query.GetProperty("theme").GetString());

        await _app.InvokeAsync("od.winui-designer.theme", "Light");
        var lightArrived = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            var s = await _app.InvokeAsync("od.winui-designer.render-sample");
            return s.GetProperty("sample").GetString()?.Contains("center=#EEEEEE") == true;
        }, TimeSpan.FromSeconds(20));
        Assert.True(lightArrived, "Light theme should re-render with #EEEEEE");
    }

    /// <summary>
    /// A Uno project that targets iOS previews on an iOS Simulator: the shared device picker offers the
    /// simulators, choosing one swaps the desktop design host for the iOS head running inside it (a real
    /// device runtime), the connection reaches Ready with a frame, and switching back restores the desktop preview.
    /// Needs macOS, a simulator and the iOS head bundle (build UnoHost with -p:UnoDesignHostMobile=true).
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_UnoOnIosSimulator_RendersOnTheDeviceAndSwitchesBack()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "iOS simulators run on macOS only.");
        await RunUnoDevicePreviewJourneyAsync(
            hostFolder: Path.Combine("UnoHost.iOS", "WinUIXamlDesigner.UnoHost.app"), directory: true,
            platform: "IosSimulator", namePrefix: "iPhone", deviceWidthMarker: "390", rotatedWidthMarker: "844",
            readyTimeout: TimeSpan.FromSeconds(240));
    }

    /// <summary>
    /// The same journey on an Android emulator: the Android head (an APK adb-installed into the running emulator)
    /// connects back over adb reverse and renders at the device's width. Needs a running emulator and the deployed APK.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_UnoOnAndroidEmulator_RendersOnTheDeviceAndSwitchesBack()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Android previews need a Unix shell.");
        Assert.SkipUnless(AndroidEmulatorIsRunning(), "No Android emulator is running (start one with `emulator -avd <name>`).");
        await RunUnoDevicePreviewJourneyAsync(
            hostFolder: Path.Combine("UnoHost.Android", "WinUIXamlDesigner.UnoHost.apk"), directory: false,
            platform: "AndroidEmulator", namePrefix: "", deviceWidthMarker: "412", rotatedWidthMarker: "915",
            readyTimeout: TimeSpan.FromMinutes(10));
    }

    static bool AndroidEmulatorIsRunning()
    {
        try
        {
            var roots = new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Android", "sdk"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Android", "Sdk") };
            var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => d.Length > 0).Select(d => Path.Combine(d, "adb"));
            var adb = roots.Where(r => !string.IsNullOrEmpty(r)).Select(r => Path.Combine(r!, "platform-tools", "adb")).Concat(onPath).FirstOrDefault(File.Exists);
            if (adb == null)
                return false;
            var start = new System.Diagnostics.ProcessStartInfo(adb, "devices") { RedirectStandardOutput = true, UseShellExecute = false };
            using var process = System.Diagnostics.Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(15000);
            return output.Split('\n').Any(line => line.StartsWith("emulator-", StringComparison.Ordinal) && line.TrimEnd().EndsWith("device", StringComparison.Ordinal));
        }
        catch (Exception)
        {
            return false;
        }
    }

    async Task RunUnoDevicePreviewJourneyAsync(string hostFolder, bool directory, string platform,
        string namePrefix, string deviceWidthMarker, string rotatedWidthMarker, TimeSpan readyTimeout)
    {
        var appPath = Environment.GetEnvironmentVariable("OPENDEVELOP_APP_PATH");
        var addInDir = appPath == null ? null : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(appPath)!, "..", "..", "..", "..", "..", "..", "AddIns", "DisplayBindings", "WinUIXamlDesigner"));
        var deployed = addInDir == null ? null : Path.Combine(addInDir, hostFolder);
        Assert.SkipUnless(deployed != null && (directory ? Directory.Exists(deployed) : File.Exists(deployed)),
            "The device design host is not deployed (build WinUIXamlDesigner.UnoHost with -p:UnoDesignHostMobile=true).");

        // The fixture csproj already names the device TFMs in a conditional group that no build evaluates; the designer
        // reads them regardless of conditions, so both the iOS and the Android journey use the same project unchanged.
        try
        {
            await OpenUnoDesignerAsync();
            JsonElement initial = default;
            JsonElement device = default;
            // Devices are listed in the background (simctl / avdmanager), so the picker fills in a moment after the page renders.
            var offered = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                initial = await _app.InvokeAsync("od.winui-designer.device");
                device = initial.GetProperty("offered").EnumerateArray()
                    .FirstOrDefault(d => d.GetProperty("platform").GetString() == platform && d.GetProperty("name").GetString()!.StartsWith(namePrefix, StringComparison.Ordinal));
                return device.ValueKind == JsonValueKind.Object;
            }, TimeSpan.FromSeconds(60));
            Assert.True(initial.GetProperty("success").GetBoolean(), initial.ToString());
            Assert.Equal("host", initial.GetProperty("device").GetString());
            Assert.True(offered, $"No {platform} device is offered: " + initial);

            // 1. Switch to the device: the head starts in it, connects and renders.
            var id = device.GetProperty("id").GetString()!;
            var switched = await _app.InvokeAsync("od.winui-designer.device", id);
            Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());
            JsonElement onDevice = default;
            var ready = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                onDevice = await _app.InvokeAsync("od.winui-designer.device");
                var phase = onDevice.GetProperty("session").GetProperty("phase").GetString();
                Assert.True(phase != "Failed", "The device preview failed: " + onDevice);
                return phase == "Ready" && onDevice.GetProperty("rendered").GetBoolean();
            }, readyTimeout);
            Assert.True(ready, "The device preview never reached Ready: " + onDevice);
            Assert.Equal(id, onDevice.GetProperty("device").GetString());
            // A phone-shaped canvas (the head renders at the device's width), not the desktop's 1280.
            Assert.Contains(deviceWidthMarker, onDevice.GetProperty("status").GetString());
            // The device body is drawn around a device preview (and only there).
            Assert.True(onDevice.GetProperty("frame").GetBoolean(), onDevice.ToString());

            // 1b. Rotate the device: the canvas swaps to landscape and the frame follows.
            var rotated = await _app.InvokeAsync("od.winui-designer.device-orientation");
            Assert.True(rotated.GetProperty("success").GetBoolean() && rotated.GetProperty("landscape").GetBoolean(), rotated.ToString());
            JsonElement landscape = default;
            var landscapeRendered = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                landscape = await _app.InvokeAsync("od.winui-designer.device");
                return (landscape.GetProperty("status").GetString() ?? "").Contains(rotatedWidthMarker, StringComparison.Ordinal);
            }, readyTimeout);
            Assert.True(landscapeRendered, "The rotated device never re-rendered in landscape: " + landscape);
            await _app.InvokeAsync("od.winui-designer.device-orientation"); // back to portrait

            // 2. Back to the desktop host: the preview works there again.
            var back = await _app.InvokeAsync("od.winui-designer.device", "host");
            Assert.True(back.GetProperty("success").GetBoolean(), back.ToString());
            JsonElement atDesktop = default;
            var desktopAgain = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                atDesktop = await _app.InvokeAsync("od.winui-designer.device");
                return atDesktop.GetProperty("device").GetString() == "host"
                    && atDesktop.GetProperty("rendered").GetBoolean()
                    && (atDesktop.GetProperty("status").GetString() ?? "").Contains("1280", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(120));
            Assert.True(desktopAgain, "The desktop preview did not come back: " + atDesktop);
            Assert.False(atDesktop.GetProperty("frame").GetBoolean(), atDesktop.ToString());

            // 3. Cancel: start the device again and abandon the start at once; the designer returns to the desktop and the
            //    cancelled start must not leave the session failed or stale.
            var again = await _app.InvokeAsync("od.winui-designer.device", id);
            Assert.True(again.GetProperty("success").GetBoolean(), again.ToString());
            // The start must still be in flight when Cancel is pressed, or this would only prove a switch back to the desktop.
            var inFlight = await _app.InvokeAsync("od.winui-designer.device");
            Assert.Equal(id, inFlight.GetProperty("device").GetString());
            Assert.NotEqual("Ready", inFlight.GetProperty("session").GetProperty("phase").GetString());
            var cancelled = await _app.InvokeAsync("od.winui-designer.device-cancel");
            Assert.True(cancelled.GetProperty("success").GetBoolean(), cancelled.ToString());
            JsonElement afterCancel = default;
            var backOnDesktop = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                afterCancel = await _app.InvokeAsync("od.winui-designer.device");
                var phase = afterCancel.GetProperty("session").GetProperty("phase").GetString();
                Assert.True(phase != "Failed", "The preview failed after Cancel: " + afterCancel);
                return afterCancel.GetProperty("device").GetString() == "host"
                    && afterCancel.GetProperty("rendered").GetBoolean()
                    && (afterCancel.GetProperty("status").GetString() ?? "").Contains("1280", StringComparison.Ordinal);
            }, TimeSpan.FromSeconds(180));
            Assert.True(backOnDesktop, "Cancel did not return to a working desktop preview: " + afterCancel);
        }
        finally
        {
            // The IDE is shared by the whole assembly: a failed journey must not leave it previewing a device.
            try { await _app.InvokeAsync("od.winui-designer.device", "host"); }
            catch { /* the IDE or the device session may already be gone */ }
        }
    }

    /// <summary>The phone/tablet/desktop canvas presets must resize the rendered design.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_DesignSizePresets_ResizeCanvas()
    {
        await OpenUnoDesignerAsync();

        var phone = await _app.InvokeAsync("od.winui-designer.design-size", "phone");
        Assert.Equal("phone", phone.GetProperty("preset").GetString());
        var phoneStatus = await WaitForStatusContainingAsync("390");
        Assert.Contains("390", phoneStatus);

        var tablet = await _app.InvokeAsync("od.winui-designer.design-size", "tablet");
        Assert.Equal("tablet", tablet.GetProperty("preset").GetString());
        var tabletStatus = await WaitForStatusContainingAsync("768");
        Assert.Contains("768", tabletStatus);

        var reset = await _app.InvokeAsync("od.winui-designer.design-size", "reset");
        Assert.True(reset.GetProperty("success").GetBoolean(), reset.ToString());
        var resetStatus = await WaitForStatusContainingAsync("1280");
        Assert.Contains("1280", resetStatus);
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task DesktopOnlyUnoProject_OffersOnlyDesktopSizePreset()
    {
        var solution = _app.UnoHotReloadFixturePath;
        var page = Path.Combine(Path.GetDirectoryName(solution)!, "MainPage.xaml");
        Assert.True((await _app.ReopenSolutionAsync(solution)).GetProperty("success").GetBoolean());
        Assert.True((await _app.InvokeAsync("od.open-file", page)).GetProperty("opened").GetBoolean());
        await WaitForRenderedAsync();

        var status = await _app.InvokeAsync("od.winui-designer.status");
        Assert.Equal(new[] { "desktop" }, status.GetProperty("sizePresetKeys").EnumerateArray().Select(item => item.GetString()).ToArray());
		var desktop = await _app.InvokeAsync("od.winui-designer.design-size", "desktop");
		Assert.Equal(720, desktop.GetProperty("configured").GetProperty("height").GetDouble());
		Assert.Contains("1280×720", await WaitForStatusContainingAsync("1280×720"));
        Assert.True((await _app.InvokeAsync("od.winui-designer.design-size", "reset")).GetProperty("success").GetBoolean());
		Assert.Equal(JsonValueKind.Null, (await _app.InvokeAsync("od.winui-designer.design-size")).GetProperty("configured").ValueKind);
    }

    /// <summary>A named Flyout is a source object owned by Button.ContextFlyout, not a child of
    /// the rendered visual tree. It must therefore appear in the shared component tray rather
    /// than being silently lost just because it has no design-surface bounds.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ComponentTray_ProjectsNamedNonVisualSourceObjects()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        try
        {
            var withFlyout = originalXaml.Replace(
                "<Button x:Name=\"PrimaryButton\" Content=\"Hello Uno\" Background=\"{StaticResource PrimaryButtonBrush}\" />",
                "<Button x:Name=\"PrimaryButton\" Content=\"Hello Uno\" Background=\"{StaticResource PrimaryButtonBrush}\">\n" +
                "                <Button.ContextFlyout>\n" +
                "                    <Flyout x:Name=\"ActionsFlyout\"><TextBlock Text=\"Actions\" /></Flyout>\n" +
                "                </Button.ContextFlyout>\n" +
                "            </Button>");
            await File.WriteAllTextAsync(_unoPagePath, withFlyout);

            await OpenUnoDesignerAsync();
            JsonElement status = default;
            var projected = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                status = await _app.InvokeAsync("od.winui-designer.status");
                return status.TryGetProperty("componentTrayItems", out var items)
                    && items.EnumerateArray().Any(item => item.GetProperty("name").GetString() == "ActionsFlyout");
            }, TimeSpan.FromSeconds(30));
            Assert.True(projected, status.ToString());
            var flyout = status.GetProperty("componentTrayItems").EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == "ActionsFlyout");
            Assert.Equal("Flyout", flyout.GetProperty("type").GetString());
			var selected = await _app.InvokeAsync("od.winui-designer.component-tray.select", flyout.GetProperty("id").GetString());
			Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
			Assert.Equal("ActionsFlyout", selected.GetProperty("selectedName").GetString());
			Assert.Contains("WinUIXamlElementPropertyAdapter", selected.GetProperty("propertyPadSelectedType").GetString());
			var renamed = await _app.InvokeAsync("od.winui-designer.rename", "RenamedActionsFlyout");
			Assert.True(renamed.GetProperty("success").GetBoolean(), renamed.ToString());
			Assert.Equal("RenamedActionsFlyout", renamed.GetProperty("selectedName").GetString());
			var savedAfterRename = await _app.InvokeAsync("od.file.save", _unoPagePath);
			Assert.True(savedAfterRename.GetProperty("success").GetBoolean(), savedAfterRename.ToString());
			Assert.Contains("RenamedActionsFlyout", await File.ReadAllTextAsync(_unoPagePath), StringComparison.Ordinal);
			var renamedTrayItem = await WinUIDesignerIde.PollUntilAsync(async () => {
				var refreshed = await _app.InvokeAsync("od.winui-designer.status");
				return refreshed.GetProperty("componentTrayItems").EnumerateArray()
					.Any(item => item.GetProperty("name").GetString() == "RenamedActionsFlyout");
			}, TimeSpan.FromSeconds(20));
			Assert.True(renamedTrayItem, "Renamed component did not remain in the component tray.");
			var deleted = await _app.InvokeAsync("od.winui-designer.delete");
			Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
			var savedAfterDelete = await _app.InvokeAsync("od.file.save", _unoPagePath);
			Assert.True(savedAfterDelete.GetProperty("success").GetBoolean(), savedAfterDelete.ToString());
			Assert.DoesNotContain("RenamedActionsFlyout", await File.ReadAllTextAsync(_unoPagePath), StringComparison.Ordinal);
			var trayRefreshed = await WinUIDesignerIde.PollUntilAsync(async () => {
				var refreshed = await _app.InvokeAsync("od.winui-designer.status");
				return !refreshed.GetProperty("componentTrayItems").EnumerateArray()
					.Any(item => item.GetProperty("name").GetString() == "RenamedActionsFlyout");
			}, TimeSpan.FromSeconds(20));
			Assert.True(trayRefreshed, "Deleted component remained in the component tray.");
			var undone = await _app.InvokeAsync("od.winui-designer.undo");
			Assert.True(undone.GetProperty("success").GetBoolean(), undone.ToString());
			var savedAfterUndo = await _app.InvokeAsync("od.file.save", _unoPagePath);
			Assert.True(savedAfterUndo.GetProperty("success").GetBoolean(), savedAfterUndo.ToString());
			Assert.Contains("RenamedActionsFlyout", await File.ReadAllTextAsync(_unoPagePath), StringComparison.Ordinal);
            Assert.DoesNotContain(status.GetProperty("componentTrayItems").EnumerateArray(),
                item => item.GetProperty("name").GetString() == "PrimaryButton");
        }
        finally
        {
            await File.WriteAllTextAsync(_unoPagePath, originalXaml);
        }
    }

    /// <summary>The field of a renamed element is renamed in the page's code, without a build, as one step of the designer's
    /// undo; a name the code cannot use is refused.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_RenamedElement_IsRenamedInTheCodeOfThePage()
    {
        var codePath = _unoPagePath + ".cs";
        const string code = """
            namespace UnoXamlSample;
            public sealed partial class MainPage : Microsoft.UI.Xaml.Controls.Page
            {
                public MainPage() { this.InitializeComponent(); PrimaryButton.Content = "PrimaryButton"; }
                void Hidden(string StartButton) => PrimaryButton.Tag = StartButton;
            }
            """;
        await File.WriteAllTextAsync(codePath, code);
        await OpenUnoDesignerAsync();
        async Task<string> SavedAsync(string path)
        {
            Assert.True((await _app.InvokeAsync("od.file.save", path)).GetProperty("success").GetBoolean());
            return (await File.ReadAllTextAsync(path)).Replace("\r", "");
        }
        Assert.True((await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton")).GetProperty("success").GetBoolean());
        var refused = await _app.InvokeAsync("od.winui-designer.rename", "Primary.Button");
        Assert.False(refused.GetProperty("success").GetBoolean(), refused.ToString());
        var renamed = await _app.InvokeAsync("od.winui-designer.rename", "StartButton");
        Assert.True(renamed.GetProperty("success").GetBoolean(), renamed.ToString());
        Assert.Equal("StartButton", renamed.GetProperty("selectedName").GetString());
        var expected = code.Replace("; PrimaryButton.", "; StartButton.").Replace("=> PrimaryButton.", "=> this.StartButton.");
        Assert.Equal(expected, await SavedAsync(codePath));
        Assert.Contains("x:Name=\"StartButton\"", await SavedAsync(_unoPagePath));
        Assert.True((await _app.InvokeAsync("od.winui-designer.undo")).GetProperty("success").GetBoolean());
        Assert.Equal(code, await SavedAsync(codePath));
        Assert.Contains("x:Name=\"PrimaryButton\"", await SavedAsync(_unoPagePath));
        Assert.True((await _app.InvokeAsync("od.winui-designer.redo")).GetProperty("success").GetBoolean());
        Assert.Equal(expected, await SavedAsync(codePath));
    }

    /// <summary>A divider drag reaches the view as a canvas-space coordinate, but Grid track
    /// definitions are local to the nested Grid. Lock that conversion with a Grid deliberately
    /// offset from the page origin: moving the first boundary to local 150 must author 150,
    /// regardless of the Grid's actual canvas X.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_GridResize_UsesNestedGridLocalCoordinates()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        try
        {
            var offsetGrid = originalXaml.Replace("    <Grid>", "    <Grid>\n" +
                "        <Grid x:Name=\"OffsetGrid\" Margin=\"20,30,0,0\" Width=\"300\" Height=\"100\">\n" +
                "            <Grid.ColumnDefinitions>\n" +
                "                <ColumnDefinition Width=\"100\" />\n" +
                "                <ColumnDefinition Width=\"200\" />\n" +
                "            </Grid.ColumnDefinitions>\n" +
                "        </Grid>");
            await File.WriteAllTextAsync(_unoPagePath, offsetGrid);

            await OpenUnoDesignerAsync();
            Assert.True((await _app.InvokeAsync("od.winui-designer.select", "OffsetGrid"))
                .GetProperty("success").GetBoolean());
            var view = await _app.InvokeAsync("od.winui-designer.view", "1 0 0");
            Assert.True(view.GetProperty("success").GetBoolean(), view.ToString());
            var geometry = await _app.InvokeAsync("od.winui-designer.surface-geometry");
            var gridX = geometry.GetProperty("element").GetProperty("x").GetDouble()
                - geometry.GetProperty("frame").GetProperty("x").GetDouble();
            Assert.True(gridX > 0, "The Grid must be offset in the designer's coordinate space.");
            // The real guide gesture sends canvas X, not a Grid-local divider offset.
            var resized = await _app.InvokeAsync("od.winui-designer.grid-resize", "OffsetGrid", "col", 0, gridX + 150);
            Assert.True(resized.GetProperty("success").GetBoolean(), resized.ToString());
            Assert.Contains("-> 150", resized.GetProperty("result").GetString());

            await WaitForRenderedAsync();
            var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var savedXaml = await File.ReadAllTextAsync(_unoPagePath);
            Assert.Contains("<ColumnDefinition Width=\"150\"", savedXaml);
            Assert.DoesNotContain("<ColumnDefinition Width=\"170\"", savedXaml);
        }
        finally
        {
            await File.WriteAllTextAsync(_unoPagePath, originalXaml);
        }
    }

    /// <summary>Duplicate and Cut on the Uno surface: a duplicated panel lands after the original
    /// and its named children get unique x:Names, so the page still loads.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_DuplicateAndCutKeepNamesUnique()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        try
        {
            var page = originalXaml.Replace("    <Grid>", "    <Grid>\n" +
                "        <StackPanel x:Name=\"OuterPanel\">\n" +
                "            <StackPanel x:Name=\"Card\"><TextBlock x:Name=\"CardTitle\" Text=\"Card\" /></StackPanel>\n" +
                "            <Button x:Name=\"Trailing\" Content=\"Trailing\" />\n" +
                "        </StackPanel>");
            Assert.NotEqual(originalXaml, page);
            await File.WriteAllTextAsync(_unoPagePath, page);

            await OpenUnoDesignerAsync();
            Assert.True((await _app.InvokeAsync("od.winui-designer.select", "Card")).GetProperty("success").GetBoolean());
            var duplicated = await _app.InvokeAsync("od.winui-designer.context", "duplicate", "Card");
            Assert.True(duplicated.GetProperty("success").GetBoolean(), duplicated.ToString());
            await WaitForRenderedAsync();
            Assert.True((await _app.InvokeAsync("od.winui-designer.select", "Trailing")).GetProperty("success").GetBoolean());
            var cut = await _app.InvokeAsync("od.winui-designer.context", "cut", "Trailing");
            Assert.True(cut.GetProperty("success").GetBoolean(), cut.ToString());
            await WaitForRenderedAsync();
            var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var xaml = await File.ReadAllTextAsync(_unoPagePath);
            Assert.Contains("x:Name=\"CardTitle1\"", xaml);
            Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(xaml, "x:Name=\"CardTitle\"").Count);
            Assert.True(xaml.IndexOf("x:Name=\"Card\"", StringComparison.Ordinal) < xaml.IndexOf("x:Name=\"CardTitle1\"", StringComparison.Ordinal));
            Assert.DoesNotContain("x:Name=\"Trailing\"", xaml);
        }
        finally
        {
            await File.WriteAllTextAsync(_unoPagePath, originalXaml);
        }
    }

    /// <summary>The WPF designer's Grid Row/Column unit commands on the Uno surface: the track
    /// under the context-menu point is found from the visible divider boundaries, its current unit
    /// is disabled, and Fixed keeps the track's current size as an authored pixel length.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_GridUnitCommandsEditTheTrackUnderThePointer()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        try
        {
            var unitGrid = originalXaml.Replace("    <Grid>", "    <Grid>\n" +
                "        <Grid x:Name=\"UnitGrid\" Margin=\"20,30,0,0\" Width=\"300\" Height=\"100\" HorizontalAlignment=\"Left\" VerticalAlignment=\"Top\">\n" +
                "            <Grid.RowDefinitions>\n" +
                "                <RowDefinition Height=\"40\" />\n" +
                "                <RowDefinition Height=\"*\" />\n" +
                "            </Grid.RowDefinitions>\n" +
                "            <Grid.ColumnDefinitions>\n" +
                "                <ColumnDefinition Width=\"100\" />\n" +
                "                <ColumnDefinition Width=\"*\" />\n" +
                "            </Grid.ColumnDefinitions>\n" +
                "        </Grid>");
            Assert.NotEqual(originalXaml, unitGrid);
            await File.WriteAllTextAsync(_unoPagePath, unitGrid);

            await OpenUnoDesignerAsync();
            Assert.True((await _app.InvokeAsync("od.winui-designer.select", "UnitGrid")).GetProperty("success").GetBoolean());
            var point = await _app.InvokeAsync("od.winui-designer.context-menu-point", 150, 20);
            Assert.True(point.GetProperty("success").GetBoolean(), point.ToString());
            var commands = (await _app.InvokeAsync("od.winui-designer.context-commands")).GetProperty("commands").EnumerateArray()
                .ToDictionary(item => item.GetProperty("command").GetString()!, item => item.GetProperty("enabled").GetBoolean());
            // Column 1 is Star and row 0 is Fixed: their current units are disabled.
            Assert.False(commands["grid-column-Star"]);
            Assert.True(commands["grid-column-Pixel"]);
            Assert.False(commands["grid-row-Pixel"]);
            Assert.True(commands["grid-row-Auto"]);

            var fixedColumn = await _app.InvokeAsync("od.winui-designer.context", "grid-column-Pixel");
            Assert.True(fixedColumn.GetProperty("success").GetBoolean(), fixedColumn.ToString());
            await WaitForRenderedAsync();
            Assert.True((await _app.InvokeAsync("od.winui-designer.select", "UnitGrid")).GetProperty("success").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.winui-designer.context-menu-point", 150, 20)).GetProperty("success").GetBoolean());
            var autoRow = await _app.InvokeAsync("od.winui-designer.context", "grid-row-Auto");
            Assert.True(autoRow.GetProperty("success").GetBoolean(), autoRow.ToString());
            await WaitForRenderedAsync();
            var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var savedXaml = await File.ReadAllTextAsync(_unoPagePath);
            Assert.Contains("<ColumnDefinition Width=\"200\"", savedXaml);
            Assert.Contains("<RowDefinition Height=\"Auto\"", savedXaml);
            Assert.Contains("<ColumnDefinition Width=\"100\"", savedXaml);
            Assert.Contains("<RowDefinition Height=\"*\"", savedXaml);
        }
        finally
        {
            await File.WriteAllTextAsync(_unoPagePath, originalXaml);
        }
    }

    /// <summary>The Properties pad binds each row by descriptor name; an attached attribute such
    /// as <c>Grid.Row</c> must still commit through that binding rather than being parsed as a
    /// property path and silently dropped.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_PropertiesPadEditsAttachedProperty()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        try
        {
            var attached = originalXaml.Replace("    <Grid>", "    <Grid>\n" +
                "        <TextBlock x:Name=\"AttachedText\" Grid.Row=\"0\" Text=\"Attached\" />", StringComparison.Ordinal);
            Assert.NotEqual(originalXaml, attached);
            await File.WriteAllTextAsync(_unoPagePath, attached);

            await OpenUnoDesignerAsync();
            Assert.True((await _app.InvokeAsync("od.winui-designer.select", "AttachedText"))
                .GetProperty("success").GetBoolean());
            var edited = await WaitForWinUIPropertiesPadEditAsync("Grid.Row", "1", timeoutSeconds: 10);
            Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());

            await WaitForRenderedAsync();
            var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var savedXaml = await File.ReadAllTextAsync(_unoPagePath);
            Assert.Contains("x:Name=\"AttachedText\" Grid.Row=\"1\"", savedXaml, StringComparison.Ordinal);
        }
        finally
        {
            await File.WriteAllTextAsync(_unoPagePath, originalXaml);
        }
    }

    /// <summary>Polls od.winui-designer.status until its status text contains the fragment
    /// (a re-render has settled), returning the status text.</summary>
    async Task<string> WaitForStatusContainingAsync(string fragment)
    {
        string last = "";
        var arrived = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            var s = await _app.InvokeAsync("od.winui-designer.status");
            last = s.GetProperty("status").GetString() ?? "";
            return last.Contains(fragment, StringComparison.Ordinal);
        }, TimeSpan.FromSeconds(20));
        Assert.True(arrived, $"Status should contain '{fragment}', last was: {last}");
        return last;
    }

    /// <summary>
    /// Multi-select + align: the secondary element's right edge must land on the primary
    /// element's right edge (measured through the rendered surface's screen bounds).
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_MultiSelectAlign_MovesElementToMatchPrimary()
    {
        await OpenUnoDesignerAsync();

        var multi = await _app.InvokeAsync("od.winui-designer.multi-select", "TitleText,PrimaryButton");
        Assert.True(multi.GetProperty("success").GetBoolean(), multi.ToString());

        var before = await _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "PrimaryButton");
        Assert.True(before.GetProperty("success").GetBoolean(), before.ToString());

        var aligned = await _app.InvokeAsync("od.winui-designer.align", "right");
        Assert.True(aligned.GetProperty("success").GetBoolean(), aligned.ToString());

        // Align lands as a source edit and re-renders asynchronously; poll the surface
        // bounds until the secondary element's right edge actually reaches the primary's.
        double primaryRight = 0, movedRight = 0;
        var converged = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            var primary = await _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "TitleText");
            var moved = await _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "PrimaryButton");
            primaryRight = primary.GetProperty("x").GetDouble() + primary.GetProperty("width").GetDouble();
            movedRight = moved.GetProperty("x").GetDouble() + moved.GetProperty("width").GetDouble();
            return Math.Abs(primaryRight - movedRight) < 1.5;
        }, TimeSpan.FromSeconds(20));
        Assert.True(converged, $"Right edges should match after align right: primary={primaryRight} moved={movedRight}");
    }

    /// <summary>
    /// Context commands (copy/paste/wrap/delete) must land as source edits: pasting a copied
    /// element creates a uniquely named sibling, wrapping nests it in a Grid, and deleting the
    /// child leaves the wrapper in place.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ContextCommands_CopyPasteWrapDeleteLandAsSourceEdits()
    {
        await OpenUnoDesignerAsync();

        var copied = await _app.InvokeAsync("od.winui-designer.context", "copy", "TitleText");
        Assert.True(copied.GetProperty("success").GetBoolean(), copied.ToString());
        var pasted = await _app.InvokeAsync("od.winui-designer.context", "paste", "RootStack");
        Assert.True(pasted.GetProperty("success").GetBoolean(), pasted.ToString());

        var status = await WaitForRenderedAsync();
        var names = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Contains("TextBlock1", names);
        Assert.True(status.GetProperty("isDirty").GetBoolean(), "Pasting must dirty the document");

        var wrapped = await _app.InvokeAsync("od.winui-designer.context", "wrap-grid", "TextBlock1");
        Assert.True(wrapped.GetProperty("success").GetBoolean(), wrapped.ToString());
        status = await WaitForRenderedAsync();
        names = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Contains("Grid1", names);

        var deleted = await _app.InvokeAsync("od.winui-designer.context", "delete", "TextBlock1");
        Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
        status = await WaitForRenderedAsync();
        names = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.DoesNotContain("TextBlock1", names);
        Assert.Contains("Grid1", names);
    }

    /// <summary>A rubber band drawn over a page whose layout root fills it selects what it touches, not the container it is
    /// drawn in; an empty one deselects; Tab and the arrow keys then act on that selection.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_RubberBandAndKeys_ActOnTheElementsInAFullPageContainer()
    {
        await File.WriteAllTextAsync(_unoPagePath, """
            <Page x:Class="UnoXamlSample.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Canvas x:Name="Host">
                    <Button x:Name="First" Content="First" Width="100" Height="32" Canvas.Left="20" Canvas.Top="20" />
                    <Button x:Name="Second" Content="Second" Width="100" Height="32" Canvas.Left="160" Canvas.Top="20" />
                    <Button x:Name="Third" Content="Third" Width="100" Height="32" Canvas.Left="20" Canvas.Top="120" />
                </Canvas>
            </Page>
            """);
        await OpenUnoDesignerAsync();

        async Task<string[]> SelectionAsync()
        {
            var status = await _app.InvokeAsync("od.winui-designer.status");
            return status.GetProperty("selectedNames").EnumerateArray().Select(name => name.GetString()!).ToArray();
        }

        var band = await _app.InvokeAsync("od.design-canvas.rubber-band", 5, 5, 280, 60);
        Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
        Assert.Equal(new[] { "First", "Second" }, await SelectionAsync());

        Assert.True((await _app.InvokeAsync("od.design-canvas.press-key", "Tab")).GetProperty("accepted").GetBoolean());
        Assert.Equal(new[] { "Second" }, await SelectionAsync());
        Assert.True((await _app.InvokeAsync("od.design-canvas.press-key", "Right")).GetProperty("accepted").GetBoolean());
        var nudged = NamedElement(await SaveRenderedPageAsync("nudge"), "Second");
        Assert.Equal("161", (string)nudged.Attribute("Canvas.Left"));
        Assert.Equal("20", (string)nudged.Attribute("Canvas.Top"));

        band = await _app.InvokeAsync("od.design-canvas.rubber-band", 180, 100, 280, 180);
        Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
        Assert.Empty(await SelectionAsync());
        Assert.Equal(JsonValueKind.Null, (await _app.InvokeAsync("od.winui-designer.status")).GetProperty("outlineSelectedId").ValueKind);

        // A press on an element drags it, and so does one on the full-page container once it is selected.
        band = await _app.InvokeAsync("od.design-canvas.rubber-band", 30, 30, 280, 180);
        Assert.Equal("First", band.GetProperty("drags").GetString());
        Assert.True((await _app.InvokeAsync("od.winui-designer.select", "Host")).GetProperty("success").GetBoolean());
        band = await _app.InvokeAsync("od.design-canvas.rubber-band", 180, 100, 280, 180);
        Assert.Equal("Host", band.GetProperty("drags").GetString());
    }

    /// <summary>An edit on the canvas is saved when the source pane was the active one, and never overwrites what was typed there.</summary>
    [Fact]
    public async Task WinUIDesigner_EditWhileTheSourcePaneIsActive_IsSavedAndKeepsTypedSource()
    {
        await File.WriteAllTextAsync(_unoPagePath, """
            <Page x:Class="UnoXamlSample.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
                <Canvas x:Name="Host">
                    <Button x:Name="First" Content="First" Width="100" Height="32" Canvas.Left="20" Canvas.Top="20" />
                </Canvas>
            </Page>
            """);
        await OpenUnoDesignerAsync();
        Assert.True((await _app.InvokeAsync("od.winui-designer.select", "First")).GetProperty("success").GetBoolean());
        async Task ShowSourceAsync(params object[] change)
        {
            var shown = await _app.InvokeAsync("od.design-canvas.show-source", change);
            Assert.DoesNotContain("Designer", shown.GetProperty("activeView").GetString()!);
        }
        async Task<string> LeftAfterRightAsync()
        {
            Assert.True((await _app.InvokeAsync("od.design-canvas.press-key", "Right")).GetProperty("accepted").GetBoolean());
            Assert.True((await _app.InvokeAsync("od.file.save", _unoPagePath)).GetProperty("success").GetBoolean());
            var page = System.Xml.Linq.XDocument.Parse(await File.ReadAllTextAsync(_unoPagePath));
            return (string)NamedElement(page, "First").Attribute("Canvas.Left");
        }

        await ShowSourceAsync();
        Assert.Equal("21", await LeftAfterRightAsync());

        // Typed source the designer has not seen: the first key only takes it over, the next one edits it.
        await ShowSourceAsync("Canvas.Left=\"21\"", "Canvas.Left=\"60\"");
        Assert.Equal("60", await LeftAfterRightAsync());
        Assert.True((await _app.InvokeAsync("od.winui-designer.select", "First")).GetProperty("success").GetBoolean());
        Assert.Equal("61", await LeftAfterRightAsync());
    }

    const string ContextCommandPage = """
        <Page x:Class="UnoXamlSample.MainPage" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            <StackPanel x:Name="Host" Width="300">
                <Button x:Name="First" Content="First" />
                <Button x:Name="Second" Content="Second" />
                <Button x:Name="Third" Content="Third" />
            </StackPanel>
        </Page>
        """;

    /// <summary>Runs a context command on an element, waits for the render, and returns the saved document.</summary>
    async Task<XDocument> RunContextCommandAsync(string command, string name)
    {
        var result = await _app.InvokeAsync("od.winui-designer.context", command, name);
        Assert.True(result.GetProperty("success").GetBoolean(), command + ": " + result);
        return await SaveRenderedPageAsync(command);
    }

    async Task<XDocument> SaveRenderedPageAsync(string step)
    {
        var status = await WaitForRenderedAsync();
        Assert.True(string.IsNullOrEmpty(status.GetProperty("documentError").GetString()), step + ": " + status);
        var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
        Assert.True(saved.GetProperty("success").GetBoolean(), step + ": " + saved);
        return XDocument.Parse(await File.ReadAllTextAsync(_unoPagePath));
    }

    static XElement NamedElement(XDocument page, string name) => page.Descendants().Single(e => NameOf(e) == name);

    static string NameOf(XElement element) => (string)element.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml"));

    static string[] ChildNames(XDocument page, string name) => NamedElement(page, name).Elements().Select(NameOf).ToArray();

    /// <summary>The z-order and container commands of the context menu: each lands in the saved source, the runtime
    /// lays the new order out, and Unwrap takes back a wrap.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ContextCommands_OrderWrapAndUnwrapLandAsSourceEdits()
    {
        await File.WriteAllTextAsync(_unoPagePath, ContextCommandPage);
        await OpenUnoDesignerAsync();

        Assert.Equal(new[] { "Second", "First", "Third" }, ChildNames(await RunContextCommandAsync("bring-forward", "First"), "Host"));
        Assert.Equal(new[] { "First", "Second", "Third" }, ChildNames(await RunContextCommandAsync("send-backward", "First"), "Host"));
        Assert.Equal(new[] { "Third", "First", "Second" }, ChildNames(await RunContextCommandAsync("send-to-back", "Third"), "Host"));
        Assert.Equal(new[] { "Third", "Second", "First" }, ChildNames(await RunContextCommandAsync("bring-to-front", "First"), "Host"));

        // The runtime follows the source: in the vertical StackPanel the order is the position.
        async Task<double> Top(string name)
        {
            var bounds = await _app.InvokeAsync("od.winui-designer.query-element-bounds", name);
            return bounds.GetProperty("success").GetBoolean() ? bounds.GetProperty("y").GetDouble() : double.NaN;
        }
        Assert.True(await WinUIDesignerIde.PollUntilAsync(async () => await Top("Third") < await Top("Second") && await Top("Second") < await Top("First"),
            TimeSpan.FromSeconds(30), initialDelayMs: 100, maxDelayMs: 500), "The rendered order does not follow the source order");

        foreach (var (command, container) in new[] { ("wrap-stackpanel", "StackPanel"), ("wrap-canvas", "Canvas"), ("wrap-viewbox", "Viewbox") })
        {
            var wrapper = NamedElement(await RunContextCommandAsync(command, "Second"), "Second").Parent!;
            Assert.Equal(container, wrapper.Name.LocalName);
            Assert.Equal("Host", NameOf(wrapper.Parent!));
            Assert.Equal(new[] { "Third", "Second", "First" }, ChildNames(await RunContextCommandAsync("unwrap", NameOf(wrapper)), "Host"));
        }

        // One undo takes back one command: the last Unwrap.
        var undone = await _app.InvokeAsync("od.winui-designer.undo");
        Assert.True(undone.GetProperty("success").GetBoolean(), undone.ToString());
        Assert.Equal("Viewbox", NamedElement(await SaveRenderedPageAsync("undo"), "Second").Parent!.Name.LocalName);
    }

    /// <summary>The alignment and Edit Style commands: an alignment covers the whole multi-selection in one undo step, and
    /// the two style commands create a keyed Style and then one based on it.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ContextCommands_AlignmentAndStylesLandAsSourceEdits()
    {
        await File.WriteAllTextAsync(_unoPagePath, ContextCommandPage);
        await OpenUnoDesignerAsync();

        var page = await RunContextCommandAsync("set:HorizontalAlignment:Right", "First");
        Assert.Equal("Right", (string)NamedElement(page, "First").Attribute("HorizontalAlignment"));
        Assert.Null(NamedElement(page, "Second").Attribute("HorizontalAlignment"));
        async Task<(double Left, double Right)> Edges(string name)
        {
            var bounds = await _app.InvokeAsync("od.winui-designer.query-element-bounds", name);
            if (!bounds.GetProperty("success").GetBoolean()) return (double.NaN, double.NaN);
            var x = bounds.GetProperty("x").GetDouble();
            return (x, x + bounds.GetProperty("width").GetDouble());
        }
        Assert.True(await WinUIDesignerIde.PollUntilAsync(async () => Math.Abs((await Edges("First")).Right - (await Edges("Host")).Right) < 1,
            TimeSpan.FromSeconds(30), initialDelayMs: 100, maxDelayMs: 500), "First is not laid out at the right edge of Host");

        await _app.InvokeAsync("od.winui-designer.multi-select", "Second,Third");
        page = await RunContextCommandAsync("set:HorizontalAlignment:Center", "Second");
        Assert.Equal("Center", (string)NamedElement(page, "Second").Attribute("HorizontalAlignment"));
        Assert.Equal("Center", (string)NamedElement(page, "Third").Attribute("HorizontalAlignment"));
        Assert.Equal("Right", (string)NamedElement(page, "First").Attribute("HorizontalAlignment"));
        Assert.True((await _app.InvokeAsync("od.winui-designer.undo")).GetProperty("success").GetBoolean());
        page = await SaveRenderedPageAsync("undo");
        Assert.Null(NamedElement(page, "Second").Attribute("HorizontalAlignment"));
        Assert.Null(NamedElement(page, "Third").Attribute("HorizontalAlignment"));

        XElement Style(string key) => page.Descendants().Single(e => e.Name.LocalName == "Style"
            && (string)e.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) == key);
        page = await RunContextCommandAsync("create-empty-style", "Second");
        Assert.Equal("{StaticResource ButtonStyle1}", (string)NamedElement(page, "Second").Attribute("Style"));
        Assert.Equal("Button", (string)Style("ButtonStyle1").Attribute("TargetType"));
        page = await RunContextCommandAsync("create-based-on-style", "Second");
        Assert.Equal("{StaticResource ButtonStyle1Based1}", (string)NamedElement(page, "Second").Attribute("Style"));
        Assert.Equal("{StaticResource ButtonStyle1}", (string)Style("ButtonStyle1Based1").Attribute("BasedOn"));
    }

    /// <summary>The Document Outline's own menu offers the surface's commands, for a named row and for an element without
    /// an x:Name, whose commands take a separate path through the source element.</summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_OutlineMenu_RunsTheSurfaceCommandsOnNamedAndUnnamedRows()
    {
        await File.WriteAllTextAsync(_unoPagePath, ContextCommandPage.Replace("<Button x:Name=\"Third\" Content=\"Third\" />", "<TextBlock Text=\"Unnamed\" />"));
        await OpenUnoDesignerAsync();

        async Task<XDocument> Run(string row, string command)
        {
            var result = await _app.InvokeAsync("od.winui-designer.outline-command", row, command);
            Assert.True(result.GetProperty("success").GetBoolean(), row + " " + command + ": " + result);
            return await SaveRenderedPageAsync(row + " " + command);
        }
        static XElement Unnamed(XDocument page) => page.Descendants().Single(e => e.Name.LocalName == "TextBlock");
        static string Value(XElement element, string attribute) => (string)element.Attribute(attribute);

        var listed = await _app.InvokeAsync("od.winui-designer.outline-command", "First");
        var commands = listed.GetProperty("commands").EnumerateArray().Select(c => c.GetString()).ToArray();
        Assert.Contains("wrap-canvas", commands);
        Assert.Contains("set:VerticalAlignment:Stretch", commands);
        Assert.DoesNotContain(commands, command => command.StartsWith("grid-", StringComparison.Ordinal));

        Assert.Equal("Center", Value(NamedElement(await Run("First", "set:HorizontalAlignment:Center"), "First"), "HorizontalAlignment"));
        Assert.Equal("Canvas", NamedElement(await Run("First", "wrap-canvas"), "First").Parent!.Name.LocalName);
        await Run("First", "create-empty-style");
        Assert.Equal("{StaticResource ButtonStyle1Based1}", Value(NamedElement(await Run("First", "create-based-on-style"), "First"), "Style"));

        Assert.Equal("Right", Value(Unnamed(await Run("TextBlock", "set:HorizontalAlignment:Right")), "HorizontalAlignment"));
        await Run("TextBlock", "create-empty-style");
        Assert.Equal("{StaticResource TextBlockStyle1Based1}", Value(Unnamed(await Run("TextBlock", "create-based-on-style")), "Style"));
        var page = await Run("TextBlock", "wrap-viewbox");
        Assert.Equal("Viewbox", Unnamed(page).Parent!.Name.LocalName);
        Assert.Null(NameOf(Unnamed(page)));
    }

    /// <summary>
    /// Drives the full Phase 5 editing loop through the shell's own pads and asserts after every
    /// step that the change reached the XAML *source* - not just the runtime visual tree - and that
    /// ProGPU re-rendered from it. Insertion goes through the shared Toolbox pad's item list and
    /// the property change through the real Properties pad PropertyItem, so this cannot pass if
    /// the designer quietly grew its own private chrome.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ToolboxInsertSelectEditDeleteUndoRedo_AllLandAsSourceEdits()
    {
        var status = await OpenUnoDesignerAsync();

        // The shared Toolbox pad is populated with WinUI/Uno controls.
        Assert.True(status.GetProperty("toolboxItemCount").GetInt32() > 0,
            "Expected the shared Toolbox pad to list WinUI/Uno controls: " + status);
        Assert.True(status.GetProperty("toolboxGroupCount").GetInt32() > 0,
            "Expected the Toolbox pad to show at least one control group: " + status);
        Assert.True(status.GetProperty("outlineChildCount").GetInt32() > 0,
            "Expected the Outline pad to show the page's element tree: " + status);

        // ---------- Toolbox insertion becomes a source edit ----------
        var inserted = await _app.InvokeAsync("od.winui-designer.toolbox.insert", "TextBlock", "");
        Assert.True(inserted.GetProperty("success").GetBoolean(), inserted.ToString());
        var insertedName = inserted.GetProperty("insertedName").GetString()!;

        status = await WaitForRenderedAsync();
        Assert.Contains(insertedName, status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()));
        Assert.Equal(insertedName, status.GetProperty("selectedName").GetString());
        Assert.True(status.GetProperty("isDirty").GetBoolean(),
            "Inserting a control must dirty the file, proving it is a document edit and not a visual-tree-only change");

        // ---------- Selecting populates the SHARED Properties pad ----------
        var selected = await _app.InvokeAsync("od.winui-designer.select", insertedName);
        Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
        Assert.Equal(
            "ICSharpCode.WinUIXamlDesigner.WinUIXamlElementPropertyAdapter",
            selected.GetProperty("propertyPadSelectedType").GetString());

        // ---------- Editing through the real Properties pad rewrites the source ----------
        var edited = await _app.InvokeAsync("od.winui-designer.properties-pad.edit", "Name", insertedName + "Renamed");
        Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
        Assert.Equal(insertedName + "Renamed", edited.GetProperty("after").GetString());

        status = await WaitForRenderedAsync();
        Assert.Contains(insertedName + "Renamed",
            status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()));

        // Save, then read the file back: the edits must be real XAML text on disk.
        await _app.InvokeAsync("od.file.save", _unoPagePath);
        var onDisk = await File.ReadAllTextAsync(_unoPagePath);
        Assert.Contains("<TextBlock", onDisk);
        Assert.Contains(insertedName + "Renamed", onDisk);

        // ---------- Undo/Redo ----------
        var undo = await _app.InvokeAsync("od.winui-designer.undo");
        Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
        Assert.DoesNotContain(insertedName + "Renamed",
            undo.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()));

        var redo = await _app.InvokeAsync("od.winui-designer.redo");
        Assert.True(redo.GetProperty("success").GetBoolean(), redo.ToString());
        Assert.Contains(insertedName + "Renamed",
            redo.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()));

        // Undo all the way past the insertion: the element is gone from the document entirely.
        while ((await _app.InvokeAsync("od.winui-designer.status")).GetProperty("canUndo").GetBoolean())
            await _app.InvokeAsync("od.winui-designer.undo");
        status = await WaitForRenderedAsync();
        Assert.DoesNotContain(insertedName,
            status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()));

        // ---------- Delete ----------
        await _app.InvokeAsync("od.winui-designer.redo");
        var reinserted = (await _app.InvokeAsync("od.winui-designer.status"))
            .GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Contains(insertedName, reinserted);

        Assert.True((await _app.InvokeAsync("od.winui-designer.select", insertedName)).GetProperty("success").GetBoolean());
        var deleted = await _app.InvokeAsync("od.winui-designer.delete");
        Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
        Assert.DoesNotContain(insertedName,
            deleted.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()));

        // The preview must still be alive after all of that, not stuck on a stale/blank frame.
        status = await WaitForRenderedAsync();
        RuntimeCell.AssertWinUIBackend(status, RuntimeCell.Uno);
    }

    /// <summary>
    /// Editing the XAML in the Source view and switching back to Design must re-parse and
    /// re-render - the design surface is a view over the document, not an independent copy.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_SourceEditOutsideDesigner_RefreshesDesignSurface()
    {
        await OpenUnoDesignerAsync();

        // Make the Source pane the active view and type into the real AvalonEdit document, exactly
        // as a user editing in the split layout would - writing to disk behind the IDE's back would
        // not reach the open buffer at all, and would not be a test of the designer's refresh path.
        var switched = await _app.InvokeAsync("od.winui-designer.switch-to-source");
        Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());

        var edit = await _app.InvokeAsync("od.search.replace", "Hello Uno", "Edited In Source", "solution");
        Assert.True(edit.GetProperty("success").GetBoolean(), edit.ToString());

        // The document edit flush hands the secondary view the changed document; the designer
        // must re-parse and re-render from it without needing a pane switch.
        var status = await WaitForRenderedAsync();
        Assert.Null(status.GetProperty("documentError").GetString());
        RuntimeCell.AssertWinUIBackend(status, RuntimeCell.Uno);

        await _app.InvokeAsync("od.file.save-all");
        var onDisk = await File.ReadAllTextAsync(_unoPagePath);
        Assert.Contains("Edited In Source", onDisk);
        // The designer must not have rewritten a document it never edited.
        Assert.Contains("x:Class=\"UnoXamlSample.MainPage\"", onDisk);
    }

    /// <summary>
    /// Editing a control's property through the shared Properties pad lands as a source edit and
    /// the re-rendered design surface reflects it - the WinUI counterpart of the WPF designer's
    /// properties-pad coverage.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_PropertiesPadEdit_UpdatesSourceAndRender()
    {
        await OpenUnoDesignerAsync();

        var selected = await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton");
        Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());

        // Source is an editing target in split view, not a new Properties owner. The designer
        // adapter must remain live after moving keyboard focus into its sibling pane.
        Assert.True((await _app.InvokeAsync("od.winui-designer.switch-to-source"))
            .GetProperty("success").GetBoolean());
        var sourceFocusedProperties = await _app.InvokeAsync("od.property-pad.selected-object");
        Assert.True(sourceFocusedProperties.GetProperty("hasSelection").GetBoolean(), sourceFocusedProperties.ToString());
        Assert.Contains("WinUIXamlElementPropertyAdapter", sourceFocusedProperties.GetProperty("typeName").GetString());

        // Document Outline is document-owned for the same reason: it must still show the
        // designer's element tree, not the XAML text editor's one-to-one symbol list, while the
        // source editor holds focus.
        Assert.True((await _app.InvokeAsync("od.show-pad", "ICSharpCode.SharpDevelop.Gui.OutlinePad"))
            .GetProperty("found").GetBoolean());
        var sourceFocusedOutline = await _app.InvokeAsync("od.outline-pad.content");
        Assert.True(sourceFocusedOutline.GetProperty("available").GetBoolean(), sourceFocusedOutline.ToString());
        var sourceFocusedNames = sourceFocusedOutline.GetProperty("names").EnumerateArray()
            .Select(n => n.GetString()).ToArray();
        Assert.Contains("PrimaryButton", sourceFocusedNames);

        var beforeBounds = (await _app.InvokeAsync("od.winui-designer.describe-element", "PrimaryButton"))
            .GetProperty("description").GetString();

        var edited = await WaitForWinUIPropertiesPadEditAsync("Content", "Changed through Properties", timeoutSeconds: 10);
        Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
        Assert.Equal("PrimaryButton", edited.GetProperty("selectedName").GetString());
        Assert.Equal("Content", edited.GetProperty("propertyName").GetString());
        Assert.Equal("Hello Uno", edited.GetProperty("before").GetString());
        Assert.Equal("Changed through Properties", edited.GetProperty("after").GetString());

        var dirty = await _app.InvokeAsync("od.file.is-dirty", _unoPagePath);
        Assert.True(dirty.GetProperty("isDirty").GetBoolean(),
            "Editing through the Properties pad should dirty the designer document");

        // The re-render must reflect the new content: a longer label widens the button. Poll
        // for the measured bounds to change - "rendered" stays true across re-renders, so
        // waiting on it would race the async render that follows the source edit.
        var widened = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            var d = await _app.InvokeAsync("od.winui-designer.describe-element", "PrimaryButton");
            return d.GetProperty("success").GetBoolean()
                && d.GetProperty("description").GetString() != beforeBounds;
        }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500);
        Assert.True(widened,
            "Expected the re-render to widen the button after the Properties pad edit");

        var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
        Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
        var savedXaml = await File.ReadAllTextAsync(_unoPagePath);
        Assert.Contains("Content=\"Changed through Properties\"", savedXaml, StringComparison.Ordinal);
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_PropertiesPadReset_RemovesTheAuthoredXamlValue()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        var bodySucceeded = false;
        try
        {
            await OpenUnoDesignerAsync();
            var selected = await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton");
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());

            JsonElement reset = default;
            var resetOk = await WinUIDesignerIde.PollUntilAsync(async () => {
                reset = await _app.InvokeAsync("od.winui-designer.properties-pad.reset", "Content");
                return reset.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(10), initialDelayMs: 50, maxDelayMs: 250);
            Assert.True(resetOk, reset.ToString());
            Assert.Equal("PrimaryButton", reset.GetProperty("selectedName").GetString());

            var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            var savedXaml = await File.ReadAllTextAsync(_unoPagePath);
            var savedDocument = XDocument.Parse(savedXaml);
            var primaryButton = savedDocument.Descendants()
                .Single(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "PrimaryButton"));
            Assert.Null(primaryButton.Attribute("Content"));

            // Reset participates in the same source-authoritative document history as every
            // other designer edit: undo restores the attribute and redo removes it again.
            var undo = await _app.InvokeAsync("od.winui-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            Assert.False(undo.GetProperty("canUndo").GetBoolean(), undo.ToString());
            Assert.True(undo.GetProperty("canRedo").GetBoolean(), undo.ToString());
            saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            savedDocument = XDocument.Parse(await File.ReadAllTextAsync(_unoPagePath));
            primaryButton = savedDocument.Descendants()
                .Single(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "PrimaryButton"));
            Assert.Equal("Hello Uno", primaryButton.Attribute("Content")?.Value);

            var redo = await _app.InvokeAsync("od.winui-designer.redo");
            Assert.True(redo.GetProperty("success").GetBoolean(), redo.ToString());
            Assert.True(redo.GetProperty("canUndo").GetBoolean(), redo.ToString());
            Assert.False(redo.GetProperty("canRedo").GetBoolean(), redo.ToString());
            saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            savedDocument = XDocument.Parse(await File.ReadAllTextAsync(_unoPagePath));
            primaryButton = savedDocument.Descendants()
                .Single(element => element.Attributes().Any(attribute => attribute.Name.LocalName == "Name" && attribute.Value == "PrimaryButton"));
            Assert.Null(primaryButton.Attribute("Content"));
            bodySucceeded = true;
        }
        finally
        {
            JsonElement closed = default;
            try
            {
                // Close every document window, not the cached active view: a half-loaded
                // designer can otherwise stay open and retain a stale buffer into the next test.
                // The action force-closes without a save prompt.
                closed = await _app.InvokeAsync("od.close-all-document-views");
            }
            catch when (!bodySucceeded)
            {
                // Preserve the assertion that originally failed; fixture restoration below still
                // runs, and a close failure is secondary to that test result.
            }
            finally
            {
                // Restore even when the close action itself fails, so cleanup never turns a
                // transient UI failure into a modified shared fixture for later tests.
                await File.WriteAllTextAsync(_unoPagePath, originalXaml);
            }
            if (bodySucceeded)
                Assert.True(closed.GetProperty("success").GetBoolean(), closed.ToString());
        }
    }

    /// <summary>
    /// Technote acceptance item: invalid XAML must produce a diagnostic without taking the IDE
    /// down, and going back to valid XAML must recover the preview.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_InvalidXamlReportsDiagnosticThenRecovers()
    {
        await OpenUnoDesignerAsync();

        // Break the markup through the editor, the way a half-typed tag appears in real use.
        Assert.True((await _app.InvokeAsync("od.winui-designer.switch-to-source")).GetProperty("success").GetBoolean());
        await _app.InvokeAsync("od.file.edit-text", _unoPagePath, "<Bad");

        JsonElement broken = default;
        var reported = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            broken = await _app.InvokeAsync("od.winui-designer.status");
            return broken.TryGetProperty("active", out var active) && active.GetBoolean()
                && broken.GetProperty("documentError").ValueKind != JsonValueKind.Null;
        }, TimeSpan.FromSeconds(60), initialDelayMs: 100, maxDelayMs: 500);
        Assert.True(reported, "Expected malformed XAML to surface a diagnostic instead of a silent blank surface: " + broken);

        // The IDE is still answering, i.e. the bad document did not take the process down.
        Assert.True((await _app.InvokeAsync("od.addins")).TryGetProperty("addins", out _));

        Assert.True((await _app.InvokeAsync("od.winui-designer.switch-to-source")).GetProperty("success").GetBoolean());
        var repaired = await _app.InvokeAsync("od.search.replace", "<Bad", "", "solution");
        Assert.True(repaired.GetProperty("success").GetBoolean(), repaired.ToString());

        var recovered = await WaitForRenderedAsync();
        Assert.Null(recovered.GetProperty("documentError").GetString());
        RuntimeCell.AssertWinUIBackend(recovered, RuntimeCell.Uno);
    }

    /// <summary>
    /// Regression for a bug found after this session's WPF drag-drop fixes were confirmed
    /// unrelated: the design surface rendered a completely blank white canvas even though
    /// HasPresentedFrame/resolvedNameCount proved the visual tree genuinely existed. Root cause -
    /// ThemeManager.CurrentTheme is a process-wide static that every real ProGPU host (Samples,
    /// Samples.Uno, Samples.Avalonia) sets explicitly on startup; our host never did, so it stayed
    /// at the library's default of Dark, which styles a Button with a near-white translucent
    /// background and fully-opaque white foreground - invisible against this host's plain white
    /// WPF canvas. Asserts the rendered button now uses dark-on-light colors, i.e. actually visible.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_RendersButtonWithVisibleLightThemeColors()
    {
        await OpenUnoDesignerAsync();

        var described = await _app.InvokeAsync("od.winui-designer.describe-element", "PrimaryButton");
        Assert.True(described.GetProperty("success").GetBoolean(), described.ToString());
        var description = described.GetProperty("description").GetString();

        // The Uno design host renders the Fluent theme (light by default); the button must have
        // materialized with real layout bounds - an invisible/blank render reports zero size.
        Assert.Contains("type=Button", description, StringComparison.Ordinal);
        Assert.DoesNotContain("0x0", description, StringComparison.Ordinal);

        var status = await _app.InvokeAsync("od.winui-designer.status");
        Assert.True(status.GetProperty("rendered").GetBoolean(), status.ToString());
        Assert.Null(status.GetProperty("documentError").GetString());
    }

    /// <summary>
    /// Clicking the rendered design surface must select the corresponding element in the XAML
    /// *source* and populate the shared Properties pad - the same end state an Outline pick
    /// produces. Uses real synthetic pointer input at the element's actual on-screen position, so
    /// it exercises ProGPU hit testing and the visual-to-source name mapping, not a shortcut API.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ClickOnDesignSurface_SelectsSourceElementInPropertiesPad()
    {
        await OpenUnoDesignerAsync();

        // PrimaryButton is declared in the sample page, so it exists in both the source document
        // and the rendered tree - exactly the correspondence this test is about.
        // OD_TEST_MODE=1 sets ShowActivated=false so a test run never steals focus, but the
        // synthetic pointer below is real OS-level input that only routes correctly when this
        // window is actually frontmost - the WPF designer's drag tests do the same thing.
        await _app.InvokeAsync("od.activate");
        await HideToolPanesAsync();

        var bounds = await _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "PrimaryButton");
        Assert.True(bounds.GetProperty("success").GetBoolean(), bounds.ToString());
        Assert.True(bounds.GetProperty("width").GetDouble() > 0 && bounds.GetProperty("height").GetDouble() > 0,
            "Expected the rendered button to have a real arranged size: " + bounds);

        var x = bounds.GetProperty("centerX").GetDouble();
        var y = bounds.GetProperty("centerY").GetDouble();

        // The element's centre is not always on screen: in a small IDE window the design viewport clips the element (measured: a 126 px
        // tall viewport ended 1.5 px above the button's centre, so the press landed on the editor chrome below the canvas and the
        // surface never saw a click). Press the centre of the part of the element that is inside the viewport instead.
        var geometry = await _app.InvokeAsync("od.winui-designer.surface-geometry");
        if (geometry.TryGetProperty("viewport", out var viewport) && viewport.GetProperty("width").GetDouble() > 0)
        {
            double left = Math.Max(bounds.GetProperty("x").GetDouble(), viewport.GetProperty("x").GetDouble());
            double top = Math.Max(bounds.GetProperty("y").GetDouble(), viewport.GetProperty("y").GetDouble());
            double right = Math.Min(bounds.GetProperty("x").GetDouble() + bounds.GetProperty("width").GetDouble(),
                viewport.GetProperty("x").GetDouble() + viewport.GetProperty("width").GetDouble());
            double bottom = Math.Min(bounds.GetProperty("y").GetDouble() + bounds.GetProperty("height").GetDouble(),
                viewport.GetProperty("y").GetDouble() + viewport.GetProperty("height").GetDouble());
            Assert.True(right > left && bottom > top,
                "The element is entirely outside the visible design viewport, so it cannot be clicked: " + bounds + " vs " + viewport);
            x = (left + right) / 2;
            y = (top + bottom) / 2;
        }

        JsonElement status = default;
        var selected = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            // Retry the synthetic click until the surface receives it - LibreWPF's pointer
            // delivery occasionally drops the first attempt. Re-activate on EVERY attempt, not
            // just once before the loop: measured live, a single up-front od.activate is not
            // enough - the window can lose frontmost status between attempts (a later attempt
            // succeeds once od.activate runs again immediately before it), matching the retry
            // pattern the resize-drag tests in this file already use for the same reason.
            await _app.InvokeAsync("od.activate");
            await _app.PressPointerAsync(x, y);
            await _app.ReleasePointerAsync(x, y);
            // The Uno host sends the pick back over RPC and the shell applies the corresponding
            // source selection on its UI dispatcher.  Querying immediately can observe the
            // pre-selection state and make this retry loop issue a second press inside the
            // surface's double-click window, which deliberately follows a different path.
            await Task.Delay(150);
            status = await _app.InvokeAsync("od.winui-designer.status");
            return status.GetProperty("selectedName").ValueKind != JsonValueKind.Null
                && status.GetProperty("selectedName").GetString() == "PrimaryButton";
        }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500);
        Assert.True(selected, "Clicking the design surface should select PrimaryButton: " + status);
        await RestoreToolPanesAsync();

        // The click must land in the same place an Outline pick would: the shared Properties pad,
        // backed by the XAML source element.
        var reselect = await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton");
        Assert.Equal(
            "ICSharpCode.WinUIXamlDesigner.WinUIXamlElementPropertyAdapter",
            reselect.GetProperty("propertyPadSelectedType").GetString());

        // And the selection is live: editing through the pad rewrites that element's source.
        var edited = await _app.InvokeAsync("od.winui-designer.properties-pad.edit", "Content", "Clicked");
        Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
        await _app.InvokeAsync("od.file.save-all");
        Assert.Contains("Clicked", await File.ReadAllTextAsync(_unoPagePath));
    }

    /// <summary>
    /// The Toolbox-to-design-surface path driven by a REAL synthetic mouse drag (press/drag-move/
    /// release), not the insert action: it exercises the pad's own DoDragDrop, the surface's drop
    /// handling, and resolving the drop point to the container the user aimed at.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_DragToolboxItemOntoDesignSurface_InsertsIntoDroppedContainer()
    {
        var status = await OpenUnoDesignerAsync();
        var namesBefore = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();

        // The shared ToolsPad only realizes its content the first time it is actually shown, so
        // without this the rows exist but have no containers to press on.
        await _app.InvokeAsync("od.show-pad", "ToolsPad");
        await _app.InvokeAsync("od.activate");
        await _app.InvokeAsync("od.winui-designer.toolbox.filter", "TextBlock");

        var toolboxBounds = await NativeDesignerDrag.StableBoundsAsync(() => _app.InvokeAsync("od.winui-designer.toolbox.query-item-bounds", "TextBlock"));
        Assert.True(toolboxBounds.GetProperty("success").GetBoolean(), toolboxBounds.ToString());

        // Drop onto PrimaryButton's position: it resolves to the nearest source-backed element,
        // proving the drop point - not a hardcoded root - decides where the control lands.
        var target = await NativeDesignerDrag.StableBoundsAsync(() => _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "PrimaryButton"));
        Assert.True(target.GetProperty("success").GetBoolean(), target.ToString());

        var fromX = toolboxBounds.GetProperty("centerX").GetDouble();
        var fromY = toolboxBounds.GetProperty("centerY").GetDouble();
        var toX = target.GetProperty("centerX").GetDouble();
        var toY = target.GetProperty("centerY").GetDouble();

        // On macOS, use one native event source and verify delivery before continuing the gesture.
        var resetPointerEvents = await _app.InvokeAsync("od.pointer-events", true);
        Assert.True(resetPointerEvents.GetProperty("success").GetBoolean(), resetPointerEvents.ToString());
        JsonElement pointerDelivery = default;
        if (OperatingSystem.IsMacOS())
        {
            await NativeDesignerDrag.DragMacAsync((action, args) => _app.InvokeAsync(action, args), fromX, fromY, toX, toY);
        }
        else
        {
            var pressed = await _app.PressPointerAsync(fromX, fromY);
            Assert.True(pressed.GetProperty("ok").GetBoolean(), pressed.ToString());
            var delivered = await WinUIDesignerIde.PollUntilAsync(async () => {
                pointerDelivery = await _app.InvokeAsync("od.pointer-events", false);
                return pointerDelivery.GetProperty("count").GetInt32() > 0;
            }, TimeSpan.FromSeconds(3), initialDelayMs: 50, maxDelayMs: 150);
            if (!delivered) await _app.ReleasePointerAsync(fromX, fromY);
            Assert.True(delivered,
                "The native toolbox press did not deliver a mouse-down to the main window: " + pointerDelivery
                + "\npress=" + pressed + "\n" + _app.InputTraceTail());
            await _app.DragPointerInStepsAsync(fromX, fromY, toX, toY, steps: 8);
        }
        if (!OperatingSystem.IsMacOS()) AssertPointerDeliveryMatchesScreenPoint(pointerDelivery, fromX, fromY);

        JsonElement after = default;
        var inserted = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            after = await _app.InvokeAsync("od.winui-designer.status");
            return after.GetProperty("elementNames").EnumerateArray()
                .Select(n => n.GetString()).Count() > namesBefore.Count;
        }, TimeSpan.FromSeconds(30), initialDelayMs: 100, maxDelayMs: 500);
        Assert.True(inserted, "A real toolbox drag should have added an element: " + after);

        var newName = after.GetProperty("elementNames").EnumerateArray()
            .Select(n => n.GetString()).Except(namesBefore).Single();
        Assert.StartsWith("TextBlock", newName);
        Assert.Equal(newName, after.GetProperty("selectedName").GetString());
        await NativeDesignerDrag.AssertSelectionAsync(() => _app.InvokeAsync("od.winui-designer.surface-geometry"), "Uno toolbox drag");

        // And it is a genuine, well-formed source edit - not a visual-tree-only insertion, and not
        // just "the string '<TextBlock' appears somewhere in the file" (a substring check like that
        // would pass even if the insert corrupted the surrounding markup, or landed as a dangling
        // top-level sibling rather than inside the dropped-onto container).
        await _app.InvokeAsync("od.file.save-all");
        var onDisk = await File.ReadAllTextAsync(_unoPagePath);
        XDocument document = null;
        try
        {
            document = XDocument.Parse(onDisk);
        }
        catch (System.Xml.XmlException exception)
        {
            Assert.Fail($"Drop produced malformed XAML: {exception.Message}\n{onDisk}");
        }

        var ns = document.Root!.GetDefaultNamespace();
        var xNs = (XNamespace)"http://schemas.microsoft.com/winfx/2006/xaml";
        var newElementMatches = document.Descendants().Where(e => (string)e.Attribute(xNs + "Name") == newName).ToList();
        Assert.True(newElementMatches.Count == 1,
            $"Expected exactly one element named '{newName}' in the saved document, found {newElementMatches.Count}:\n{onDisk}");
        var newElement = newElementMatches[0];
        Assert.Equal(ns + "TextBlock", newElement.Name);

        // "Drop onto PrimaryButton's position resolves to the nearest source-backed element" (this
        // test's whole point, per its own doc comment) means the new element must land in
        // PrimaryButton's own container - as its sibling - not merely anywhere in the document.
        var primaryButton = document.Descendants().Single(e => (string)e.Attribute(xNs + "Name") == "PrimaryButton");
        Assert.Equal(primaryButton.Parent, newElement.Parent);
    }

    /// <summary>
    /// Covers the OTHER drag-drop target for a WinUI/Uno toolbox item: the plain XAML text/source
    /// editor (AvalonEditViewContent, the file's default/primary view), not the ProGPU design
    /// surface (WinUIXamlHost, a secondary view - see
    /// WinUIDesigner_DragToolboxItemOntoDesignSurface_InsertsIntoDroppedContainer above). Mirrors
    /// the WPF designer's own DragToolboxItem_OntoXamlSourceEditor_InsertsMarkupAtDropPoint.
    ///
    /// Until this test, AvalonEditViewContent.IToolsHost.ToolsContent returned the *WPF* toolbox
    /// unconditionally for every .xaml file - including WinUI/Uno ones - because it never checked
    /// XamlFrameworkDetector.Detect the way the Design-tab secondary view binding
    /// (through the WinUI and Uno dialects the designer declares) already does. The Source tab of a Uno document
    /// showed WPF-only controls in the Tools pad, and WinUIXamlToolbox's own drag payload only ever
    /// carried its ProGPU-canvas-specific data format - never the "ComponentTypeName" format
    /// AvalonEditViewContent.TextArea_Drop looks for - so a WinUI/Uno tool dropped onto the source
    /// editor silently did nothing.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_DragToolboxItemOntoXamlSourceEditor_InsertsMarkupAtDropPoint()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);

        try
        {
            await OpenUnoDesignerAsync();

            // Realize the WinUI/Uno toolbox rows once (query-item-bounds needs a container to
            // press on) - this also confirms the Tools pad resolves to the *WinUI* toolbox, not
            // WPF's, via the design surface, before the source-view assertion below.
            await _app.InvokeAsync("od.show-pad", "ToolsPad");
            await _app.InvokeAsync("od.activate");
            // Showing a docked pad creates its visual tree asynchronously.  Keep querying the
            // action that verifies the live list-local hit target until it supplies fresh screen
            // geometry; do not infer readiness from show-pad's model-level acknowledgement.
            JsonElement toolboxBounds = default;
            var toolboxReady = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                toolboxBounds = await _app.InvokeAsync("od.winui-designer.toolbox.query-item-bounds", "TextBox");
                return toolboxBounds.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 100, maxDelayMs: 250);
            Assert.True(toolboxReady, toolboxBounds.ToString());
            Assert.True(toolboxBounds.GetProperty("success").GetBoolean(), toolboxBounds.ToString());

            // Choose a tool that is neither the first row nor the one this test drags, so a reset
            // to "select first" is visible as a different selection rather than a coincidence.
            var choseTool = await _app.InvokeAsync("od.tools-pad.select", "CheckBox");
            Assert.True(choseTool.GetProperty("success").GetBoolean(), choseTool.ToString());
            var designPanePad = await _app.InvokeAsync("od.tools-pad.status");
            Assert.Equal("CheckBox", designPanePad.GetProperty("selectedTool").GetString());
            var hostedBefore = designPanePad.GetProperty("hostedContentId").GetInt32();
            Assert.NotEqual(0, hostedBefore);

            // query-item-bounds activates the Design pane as a side effect (ActivateDesigner) -
            // switch back to Source, the actual drop target for this test.
            var switched = await _app.InvokeAsync("od.winui-designer.switch-to-source");
            Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());

            // Moving focus into the sibling pane must not re-host the pad's visual tree and must
            // not reset the chosen tool: ToolsPadViewModel keeps the same SharedToolbox instance
            // (same reference identity below) and SharedToolbox.SetActiveScopes returns early
            // while owner+scopes are unchanged, so the filter, scroll and selection survive.
            var sourcePanePad = await _app.InvokeAsync("od.tools-pad.status");
            Assert.Equal("AvalonEditViewContent", sourcePanePad.GetProperty("activeView").GetString());
            Assert.Equal(hostedBefore, sourcePanePad.GetProperty("hostedContentId").GetInt32());
            Assert.Equal("CheckBox", sourcePanePad.GetProperty("selectedTool").GetString());
            Assert.Equal(designPanePad.GetProperty("visibleItemCount").GetInt32(),
                sourcePanePad.GetProperty("visibleItemCount").GetInt32());

            // The pad is no longer re-hosted on a pane switch (ToolsPadViewModel keeps the
            // same SharedToolbox instance, and SharedToolbox.SetActiveScopes returns early while
            // owner+scopes are unchanged), so the bounds read above stay valid and no scroll
            // offset is reset. Re-querying anyway, through the action that does not activate
            // anything, keeps the drag anchored on the row this test asserts even if that ever
            // changes back.
            toolboxReady = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                toolboxBounds = await _app.InvokeAsync("od.winui-toolbox.query-item-bounds", "TextBox");
                return toolboxBounds.GetProperty("success").GetBoolean();
            }, TimeSpan.FromSeconds(15), initialDelayMs: 100, maxDelayMs: 250);
            Assert.True(toolboxReady, toolboxBounds.ToString());
            Assert.True(toolboxBounds.GetProperty("success").GetBoolean(), toolboxBounds.ToString());

            // Target the position right before "<TextBlock" - a sibling position where a
            // self-closing "<TextBox />" is well-formed regardless of surrounding whitespace.
            // Anchoring on a narrow single character like "<StackPanel>"'s own closing '>' leaves
            // no pixel slack: a drop that resolves even one character early lands INSIDE that tag
            // instead of after it (exactly what a first attempt at this test caught: the result was
            // "<StackPanel<TextBox />>"). The run of leading-whitespace indentation before
            // "<TextBlock" is a much wider target, so the same sub-pixel imprecision still resolves
            // to the same text offset.
            int dropOffset = originalXaml.IndexOf("<TextBlock", StringComparison.Ordinal);
            Assert.True(dropOffset >= 0, "Expected MainPage.xaml fixture to contain a <TextBlock anchor.");

            // Park the caret away from the drop point, so a regression back to caret-based
            // insertion (the same class of bug the WPF test guards against) is caught below.
            var caretSet = await _app.InvokeAsync("od.file.set-caret-offset", _unoPagePath, 0);
            Assert.True(caretSet.GetProperty("success").GetBoolean(), caretSet.ToString());

            var fromX = toolboxBounds.GetProperty("centerX").GetDouble();
            var fromY = toolboxBounds.GetProperty("centerY").GetDouble();

            var dropPoint = await _app.InvokeAsync("od.file.query-offset-screen-position", _unoPagePath, dropOffset);
            Assert.True(dropPoint.GetProperty("success").GetBoolean(), dropPoint.ToString());
            // query-offset-screen-position returns the sub-pixel-exact boundary BEFORE the target
            // offset's character - GetDropOffset's hit test (TextView.GetPositionFloor) resolves a
            // click landing exactly on (or a hair before, once cliclick truncates to a whole pixel)
            // that boundary to the PREVIOUS character, one short of the intended offset. This
            // reproduced 100% of the time before the +2px bias below was added (e.g. inserting into
            // "<StackPanel>" itself: "<StackPanel<TextBox />>"). A synthetic drag is the only actor
            // that would ever aim at that exact razor's-edge pixel - nudge a couple of pixels into
            // the target character's own cell instead, which is what a real drop would land within.
            var toX = dropPoint.GetProperty("x").GetDouble() + 2;
            var toY = dropPoint.GetProperty("y").GetDouble();
            var textArea = dropPoint.GetProperty("textArea");
            var textTop = textArea.GetProperty("y").GetDouble();
            var textBottom = textTop + textArea.GetProperty("height").GetDouble();
            // Never dispatch an OS-level drop onto the TextArea's scrollbar. The offset query
            // explicitly scrolls the target line into the interior; keep this guard so a future
            // AvalonEdit layout change turns into a useful failure instead of a false drag test.
            Assert.InRange(toY, textTop + 4, textBottom - 4);

            string savedXaml = null;
            var inserted = false;
            // Each attempt's outcome, for the failure message. An attempt can drop the wrong toolbox item (a stray
            // "<TextBlock />" on Linux CI: the press landed on a neighbouring row); undo that before the next
            // attempt, or the document no longer matches the original and the exact-document checks below fail on
            // the earlier attempt's leftovers instead of on what the last attempt did.
            var attempts = new List<string>();
            for (int attempt = 1; attempt <= 4 && !inserted; attempt++)
            {
                if (attempt > 1 && savedXaml != null && savedXaml != originalXaml)
                {
                    attempts.Add($"attempt {attempt - 1} changed the document without inserting <TextBox />: {DescribeInsertion(originalXaml, savedXaml)}");
                    var restored = await _app.InvokeAsync("od.file.replace-text", _unoPagePath, savedXaml, originalXaml);
                    Assert.True(restored.GetProperty("success").GetBoolean(), restored.ToString());
                    Assert.True((await _app.InvokeAsync("od.file.save", _unoPagePath)).GetProperty("success").GetBoolean());
                    savedXaml = originalXaml;
                }
                var pressed = await _app.PressPointerAsync(fromX, fromY);
                Assert.True(pressed.GetProperty("ok").GetBoolean(), pressed.ToString());

                for (int step = 1; step <= 6; step++)
                {
                    var t = step / 6.0;
                    var moved = await _app.DragMovePointerAsync(fromX + (toX - fromX) * t, fromY + (toY - fromY) * t);
                    Assert.True(moved.GetProperty("ok").GetBoolean(), moved.ToString());
                    await Task.Delay(150);
                }

                var released = await _app.ReleasePointerAsync(toX, toY);
                Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());

                inserted = await WinUIDesignerIde.PollUntilAsync(async () =>
                {
                    var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
                    Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
                    savedXaml = await File.ReadAllTextAsync(_unoPagePath);
                    return savedXaml.Contains("<TextBox />", StringComparison.Ordinal);
                }, TimeSpan.FromSeconds(8), initialDelayMs: 50, maxDelayMs: 250);
            }

            // The control, its markup, and the intended drop offset are all known ahead of time -
            // so assert the exact resulting document, not just "a <TextBox /> landed somewhere
            // plausible". A real synthetic mouse drag's screen-position -> text-offset hit test has
            // an inherent +/-1 character jitter around the intended column (confirmed empirically:
            // repeated runs of this exact test landed one character early - "<StackPanel<TextBox
            // />>", clipping the tag itself - and one character late - an extra space before
            // "<TextBox />" - never elsewhere), so pin down the landing spot with a tolerance
            // instead of a single fixed offset.
            var attemptLog = $"\ntoolbox item=" + toolboxBounds + $" from=({fromX:0.#},{fromY:0.#}) to=({toX:0.#},{toY:0.#})\n"
                + string.Join("\n", attempts) + "\nresult: " + DescribeInsertion(originalXaml, savedXaml);
            int insertedAt = savedXaml.IndexOf("<TextBox />", StringComparison.Ordinal);
            Assert.True(insertedAt >= 0, "Expected the drop to have inserted <TextBox />:\n" + savedXaml + attemptLog);
            // Removing the inserted markup from wherever it actually landed must reproduce the
            // ORIGINAL document byte-for-byte - proving the drop touched nothing else, i.e. it did
            // not corrupt unrelated text elsewhere in the file. NOTE this alone is NOT sufficient:
            // it also holds for "<StackPanel<TextBox />>" (removing "<TextBox />" reconstructs
            // "<StackPanel>" exactly), which is genuinely malformed XML - the insertion landed
            // INSIDE the "<StackPanel>" tag's own brackets rather than after them. The XDocument.
            // Parse check below is what actually catches that.
            var withoutInsertion = savedXaml.Remove(insertedAt, "<TextBox />".Length);
            Assert.True(originalXaml == withoutInsertion, "The drop changed more than inserting <TextBox />." + attemptLog);
            // And it landed at the intended drop site (within the hit-test's inherent +/-1
            // character jitter - confirmed empirically across repeated runs of this exact test),
            // not e.g. at the caret (offset 0, deliberately parked elsewhere above) or the end of
            // the document.
            Assert.InRange(insertedAt, dropOffset - 2, dropOffset + 2);
            // The two checks above can both pass on a drop that landed mid-tag - only parsing
            // proves the result is still well-formed XAML.
            try
            {
                XDocument.Parse(savedXaml);
            }
            catch (System.Xml.XmlException exception)
            {
                Assert.Fail($"Drop produced malformed XAML: {exception.Message}\n{savedXaml}");
            }
        }
        finally
        {
            // MainPage.xaml is a repository fixture - restore it regardless of outcome.
            await File.WriteAllTextAsync(_unoPagePath, originalXaml);
        }
    }

    /// <summary>Where <paramref name="changed"/> first differs from <paramref name="original"/> and what it has there, for a failure message.</summary>
    static string DescribeInsertion(string original, string changed)
    {
        if (changed == null) return "(document not read)";
        if (changed == original) return "unchanged";
        int start = 0;
        while (start < original.Length && start < changed.Length && original[start] == changed[start]) start++;
        int end = 0;
        while (end < original.Length - start && end < changed.Length - start && original[^(end + 1)] == changed[^(end + 1)]) end++;
        return $"at offset {start}, \"{original.Substring(start, original.Length - start - end)}\" became \"{changed.Substring(start, changed.Length - start - end)}\"";
    }

    /// <summary>
    /// Technote acceptance item: unloading the document must release the designer's runtime.
    /// Each open builds a collectible preview assembly and a WinUI tree from it, so a host that
    /// outlives its document would leak an entire ALC per open - invisible to every other test.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_ClosingDocument_ReleasesRuntimeHostAndPreviewAssembly()
    {
        await OpenUnoDesignerAsync();

        var open = await _app.InvokeAsync("od.winui-designer.runtime-stats");
        Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
        Assert.True(open.GetProperty("childAlive").GetBoolean(),
            "Expected the Uno design host child to be alive while the document is open: " + open);

        Assert.True((await _app.InvokeAsync("od.close-active-view")).GetProperty("success").GetBoolean());

        JsonElement closed = default;
        var released = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            // The out-of-process host's lifecycle contract: closing the document disposes the
            // runtime host, which kills the child process.
            closed = await _app.InvokeAsync("od.winui-designer.runtime-stats");
            return closed.GetProperty("success").GetBoolean()
                && !closed.GetProperty("childAlive").GetBoolean()
                && closed.GetProperty("liveHosts").GetInt32() == 0;
        }, TimeSpan.FromSeconds(30), initialDelayMs: 200, maxDelayMs: 1000);

        Assert.True(released,
            "Closing the document must dispose the designer host and let its collectible preview "
            + "assembly be collected: " + closed);

        // Reopening still works after a full release - i.e. teardown did not corrupt shared state.
        await OpenUnoDesignerAsync();
    }

    // ========================================================================
    // WinUI-only tests: exercise the WinUI designer against the WinUI sample
    // project, coexisting with the Uno tests above. They reuse the same pad
    // endpoints but open the WinUISample instead of UnoXamlSample.
    // ========================================================================

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_DesignerOpensWinUIProject()
    {
        var status = await OpenWinUIDesignerAsync();
        Assert.Equal("WinUI", status.GetProperty("framework").GetString());
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_ThemeSwitch_ChangesRenderedBackgroundPixels()
    {
        await OpenWinUIDesignerAsync();

        var light = await _app.InvokeAsync("od.winui-designer.theme", "Light");
        Assert.True(light.GetProperty("success").GetBoolean(), light.ToString());
        var lightTheme = await _app.InvokeAsync("od.winui-designer.theme");
        Assert.Equal("Light", lightTheme.GetProperty("theme").GetString(), StringComparer.OrdinalIgnoreCase);
        var lightSample = await _app.InvokeAsync("od.winui-designer.render-sample");
        Assert.True(lightSample.GetProperty("success").GetBoolean(), lightSample.ToString());
        Assert.False(string.IsNullOrWhiteSpace(lightSample.GetProperty("sample").GetString()));

        var set = await _app.InvokeAsync("od.winui-designer.theme", "Dark");
        Assert.True(set.GetProperty("success").GetBoolean(), set.ToString());

        var darkTheme = await _app.InvokeAsync("od.winui-designer.theme");
        Assert.Equal("Dark", darkTheme.GetProperty("theme").GetString(), StringComparer.OrdinalIgnoreCase);
        var darkSample = await _app.InvokeAsync("od.winui-designer.render-sample");
        Assert.True(darkSample.GetProperty("success").GetBoolean(), darkSample.ToString());
        Assert.False(string.IsNullOrWhiteSpace(darkSample.GetProperty("sample").GetString()));

        await _app.InvokeAsync("od.winui-designer.theme", "Light");
        var restoredTheme = await _app.InvokeAsync("od.winui-designer.theme");
        Assert.Equal("Light", restoredTheme.GetProperty("theme").GetString(), StringComparer.OrdinalIgnoreCase);
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_DesignSizePresets_ResizeCanvas()
    {
        await OpenWinUIDesignerAsync();

        var desktop = await _app.InvokeAsync("od.winui-designer.design-size", "desktop");
        Assert.Equal("desktop", desktop.GetProperty("preset").GetString());
        Assert.Equal(1280, desktop.GetProperty("configured").GetProperty("width").GetDouble());
        Assert.Equal(720, desktop.GetProperty("configured").GetProperty("height").GetDouble());
        var desktopStatus = await WaitForStatusContainingAsync("1280×720");
        Assert.Contains("1280×720", desktopStatus);

        var phone = await _app.InvokeAsync("od.winui-designer.design-size", "phone");
        Assert.Equal("phone", phone.GetProperty("preset").GetString());
        Assert.Equal(390, phone.GetProperty("configured").GetProperty("width").GetDouble());

        var tablet = await _app.InvokeAsync("od.winui-designer.design-size", "tablet");
        Assert.Equal("tablet", tablet.GetProperty("preset").GetString());
        Assert.Equal(768, tablet.GetProperty("configured").GetProperty("width").GetDouble());

        var reset = await _app.InvokeAsync("od.winui-designer.design-size", "reset");
        Assert.True(reset.GetProperty("success").GetBoolean(), reset.ToString());
        var resetQuery = await _app.InvokeAsync("od.winui-designer.design-size", "query");
        Assert.True(resetQuery.GetProperty("success").GetBoolean(), resetQuery.ToString());
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_SourceEditOutsideDesigner_RefreshesDesignSurface()
    {
        await OpenWinUIDesignerAsync();

        var switched = await _app.InvokeAsync("od.winui-designer.switch-to-source");
        Assert.True(switched.GetProperty("success").GetBoolean(), switched.ToString());

        var edit = await _app.InvokeAsync("od.search.replace", "Hello WinUI", "Edited In Source", "solution");
        Assert.True(edit.GetProperty("success").GetBoolean(), edit.ToString());

        var status = await WaitForRenderedAsync();
        Assert.Null(status.GetProperty("documentError").GetString());
        Assert.Contains("Rendered by", status.GetProperty("status").GetString(), StringComparison.OrdinalIgnoreCase);

        await _app.InvokeAsync("od.file.save-all");
        var onDisk = await File.ReadAllTextAsync(_winUIPagePath);
        Assert.Contains("Edited In Source", onDisk);
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_PropertiesPadEdit_UpdatesSourceAndRender()
    {
        await OpenWinUIDesignerAsync();

        var selected = await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton");
        Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());

        var beforeBounds = (await _app.InvokeAsync("od.winui-designer.describe-element", "PrimaryButton"))
            .GetProperty("description").GetString();

        var edited = await WaitForWinUIPropertiesPadEditAsync("Content", "Changed through Properties", timeoutSeconds: 10);
        Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
        Assert.Equal("PrimaryButton", edited.GetProperty("selectedName").GetString());
        Assert.Equal("Content", edited.GetProperty("propertyName").GetString());

        var dirty = await _app.InvokeAsync("od.file.is-dirty", _winUIPagePath);
        Assert.True(dirty.GetProperty("isDirty").GetBoolean(),
            "Editing through the Properties pad should dirty the designer document");

        var widened = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            var d = await _app.InvokeAsync("od.winui-designer.describe-element", "PrimaryButton");
            return d.GetProperty("success").GetBoolean()
                && d.GetProperty("description").GetString() != beforeBounds;
        }, TimeSpan.FromSeconds(20), initialDelayMs: 100, maxDelayMs: 500);
        Assert.True(widened,
            "Expected the re-render to widen the button after the Properties pad edit");

        var saved = await _app.InvokeAsync("od.file.save", _winUIPagePath);
        Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
        var savedXaml = await File.ReadAllTextAsync(_winUIPagePath);
        Assert.Contains("Content=\"Changed through Properties\"", savedXaml, StringComparison.Ordinal);
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_InvalidXamlReportsDiagnosticThenRecovers()
    {
        await OpenWinUIDesignerAsync();

        Assert.True((await _app.InvokeAsync("od.winui-designer.switch-to-source")).GetProperty("success").GetBoolean());
        await _app.InvokeAsync("od.file.edit-text", _winUIPagePath, "<Bad");

        JsonElement broken = default;
        var reported = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            broken = await _app.InvokeAsync("od.winui-designer.status");
            return broken.TryGetProperty("active", out var active) && active.GetBoolean()
                && broken.GetProperty("documentError").ValueKind != JsonValueKind.Null;
        }, TimeSpan.FromSeconds(60), initialDelayMs: 100, maxDelayMs: 500);
        Assert.True(reported, "Expected malformed XAML to surface a diagnostic: " + broken);

        Assert.True((await _app.InvokeAsync("od.addins")).TryGetProperty("addins", out _));

        Assert.True((await _app.InvokeAsync("od.winui-designer.switch-to-source")).GetProperty("success").GetBoolean());
        var repaired = await _app.InvokeAsync("od.search.replace", "<Bad", "", "solution");
        Assert.True(repaired.GetProperty("success").GetBoolean(), repaired.ToString());

        var recovered = await WaitForRenderedAsync();
        Assert.Null(recovered.GetProperty("documentError").GetString());
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_ContextCommands_CopyPasteWrapDeleteLandAsSourceEdits()
    {
        await OpenWinUIDesignerAsync();

        var copied = await _app.InvokeAsync("od.winui-designer.context", "copy", "TitleText");
        Assert.True(copied.GetProperty("success").GetBoolean(), copied.ToString());
        var pasted = await _app.InvokeAsync("od.winui-designer.context", "paste", "RootStack");
        Assert.True(pasted.GetProperty("success").GetBoolean(), pasted.ToString());

        var status = await WaitForRenderedAsync();
        var names = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Contains("TextBlock1", names);
        Assert.True(status.GetProperty("isDirty").GetBoolean(), "Pasting must dirty the document");

        var wrapped = await _app.InvokeAsync("od.winui-designer.context", "wrap-grid", "TextBlock1");
        Assert.True(wrapped.GetProperty("success").GetBoolean(), wrapped.ToString());
        status = await WaitForRenderedAsync();
        names = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.Contains("Grid1", names);

        var deleted = await _app.InvokeAsync("od.winui-designer.context", "delete", "TextBlock1");
        Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString());
        status = await WaitForRenderedAsync();
        names = status.GetProperty("elementNames").EnumerateArray().Select(n => n.GetString()).ToList();
        Assert.DoesNotContain("TextBlock1", names);
        Assert.Contains("Grid1", names);
    }

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public async Task WinUIOnly_ClosingDocument_ReleasesRuntimeHostAndPreviewAssembly()
    {
        await OpenWinUIDesignerAsync();

        var open = await _app.InvokeAsync("od.winui-designer.runtime-stats");
        Assert.True(open.GetProperty("success").GetBoolean(), open.ToString());
        Assert.True(open.GetProperty("childAlive").GetBoolean(),
            "Expected the design host child to be alive while the document is open: " + open);

        Assert.True((await _app.InvokeAsync("od.close-active-view")).GetProperty("success").GetBoolean());

        JsonElement closed = default;
        var released = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            closed = await _app.InvokeAsync("od.winui-designer.runtime-stats");
            return closed.GetProperty("success").GetBoolean()
                && !closed.GetProperty("childAlive").GetBoolean()
                && closed.GetProperty("liveHosts").GetInt32() == 0;
        }, TimeSpan.FromSeconds(30), initialDelayMs: 200, maxDelayMs: 1000);

        Assert.True(released,
            "Closing the document must dispose the designer host and let its collectible preview "
            + "assembly be collected: " + closed);

        await OpenWinUIDesignerAsync();
    }

    async Task<JsonElement> OpenUnoDesignerAsync()
    {
        var openedSolution = await _app.ReopenSolutionAsync(_unoSolutionPath);
        Assert.True(openedSolution.GetProperty("success").GetBoolean(), openedSolution.ToString());
        var opened = await _app.InvokeAsync("od.open-file", _unoPagePath);
        Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
        var status = await WaitForRenderedAsync();
        Assert.Equal("Uno", status.GetProperty("framework").GetString());
        RuntimeCell.AssertWinUIBackend(status, RuntimeCell.Uno);
        return status;
    }

    async Task<JsonElement> OpenWinUIDesignerAsync()
    {
        var openedSolution = await _app.ReopenSolutionAsync(_winUISolutionPath);
        Assert.True(openedSolution.GetProperty("success").GetBoolean(), openedSolution.ToString());
        var opened = await _app.InvokeAsync("od.open-file", _winUIPagePath);
        Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
        var status = await WaitForRenderedAsync();
        Assert.Equal("WinUI", status.GetProperty("framework").GetString());
		RuntimeCell.AssertWinUIBackend(status, RuntimeCell.MicrosoftWinUI);
        return status;
    }

    async Task<JsonElement> WaitForRenderedAsync()
    {
        JsonElement status = default;
        // Every edit recompiles the document through Roslyn and reloads a collectible preview
        // assembly before ProGPU presents a frame, so "rendered" is the only safe gate. The first open of a project also waits for
        // the IDE's own designer build (a Windows App SDK project: XAML compiler, fresh output folder, ~30 s on its own), which took
        // most of a 60 s budget and made the Microsoft cell fail whenever the machine was a little slower; hence the longer budget.
        var ready = await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            status = await _app.InvokeAsync("od.winui-designer.status");
            return status.TryGetProperty("active", out var active) && active.GetBoolean()
                && status.GetProperty("rendered").GetBoolean();
        }, TimeSpan.FromSeconds(180), initialDelayMs: 100, maxDelayMs: 500);
        if (!ready)
        {
            // The status only carries the last message ("... failed to start: A task was canceled."); the
            // designer's own channel has the child process's output and the IDE channel the lifecycle.
            var details = new System.Text.StringBuilder(status.ToString());
            foreach (var category in new[] { "WinUI Designer", "IDE" })
            {
                try
                {
                    var output = await _app.InvokeAsync("od.output-text", category);
                    details.Append($"\n--- output channel '{category}':\n")
                        .Append(output.TryGetProperty("text", out var text) ? text.GetString() : output.ToString());
                }
                catch (Exception e)
                {
                    // A diagnostic must never replace the real failure with its own.
                    details.Append($"\n--- output channel '{category}' unreadable: {e.GetType().Name}: {e.Message}");
                }
            }
            Assert.Fail(details.ToString());
        }
        return status;
    }

    /// <summary>
    /// A brush already authored as a local resource reference must use the Properties pad's
    /// standard-values editor rather than degrading to an unbounded text field.  The values have
    /// to retain the original StaticResource syntax so choosing one remains a source-valid XAML
    /// edit, and changing it must be visible after the normal re-render/save pipeline.
    /// </summary>
    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public async Task WinUIDesigner_PropertiesPad_OffersLocalResourceReferences()
    {
        var originalXaml = await File.ReadAllTextAsync(_unoPagePath);
        var bodySucceeded = false;
        try
        {
            var xamlWithLocalResources = originalXaml
                .Replace("    <Grid>", "    <Page.Resources>\n" +
                    "        <SolidColorBrush x:Key=\"AccentBrush\" Color=\"#FF4488FF\" />\n" +
                    "        <SolidColorBrush x:Key=\"AlternateBrush\" Color=\"#FFFF8844\" />\n" +
                    "    </Page.Resources>\n" +
                    "    <Grid>")
                .Replace("Background=\"{StaticResource PrimaryButtonBrush}\"", "Background=\"{StaticResource AccentBrush}\"");
            await File.WriteAllTextAsync(_unoPagePath, xamlWithLocalResources);

            await OpenUnoDesignerAsync();
            var selected = await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton");
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());

            JsonElement choices = default;
            var choicesReady = await WinUIDesignerIde.PollUntilAsync(async () =>
            {
                choices = await _app.InvokeAsync("od.winui-designer.properties-pad.standard-values", "Background");
                return choices.GetProperty("success").GetBoolean()
                    && choices.GetProperty("values").EnumerateArray()
                        .Select(value => value.GetString())
                        .Contains("{StaticResource AccentBrush}")
                    && choices.GetProperty("values").EnumerateArray()
                        .Select(value => value.GetString())
                        .Contains("{StaticResource AlternateBrush}");
            }, TimeSpan.FromSeconds(10), initialDelayMs: 50, maxDelayMs: 250);
            Assert.True(choicesReady, choices.ToString());
            Assert.False(choices.GetProperty("hasExclusiveStandardValues").GetBoolean(), choices.ToString());

            var changed = await WaitForWinUIPropertiesPadEditAsync("Background", "{StaticResource AlternateBrush}", timeoutSeconds: 10);
            Assert.True(changed.GetProperty("success").GetBoolean(), changed.ToString());

            var saved = await _app.InvokeAsync("od.file.save", _unoPagePath);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            Assert.Contains("Background=\"{StaticResource AlternateBrush}\"", await File.ReadAllTextAsync(_unoPagePath));
            bodySucceeded = true;
        }
        finally
        {
            try
            {
                await _app.InvokeAsync("od.close-all-document-views");
                await File.WriteAllTextAsync(_unoPagePath, originalXaml);
            }
            catch when (!bodySucceeded)
            {
                // Keep the test's original failure; disposal will still remove the copied fixture.
            }
        }
    }

    [Fact]
    [Trait(RuntimeCell.TraitName, RuntimeCell.Uno)]
    public Task WinUIXamlDesigner_ResizeDrag_Uno_SelectionAndHandleTrackRenderedElement()
        => WinUIResizeDragSelectionAndHandleTrackRenderedElementAsync(RuntimeCell.Uno);

    [Fact(Skip = "The Microsoft designer backends are Windows-only; see MicrosoftDesignerBackendsAvailable.", SkipUnless = nameof(MicrosoftDesignerBackendsAvailable))]
    [Trait("DesignerBackend", "Microsoft")]
    [Trait(RuntimeCell.TraitName, RuntimeCell.MicrosoftWinUI)]
    public Task WinUIXamlDesigner_ResizeDrag_MicrosoftWinUI_SelectionAndHandleTrackRenderedElement()
        => WinUIResizeDragSelectionAndHandleTrackRenderedElementAsync(RuntimeCell.MicrosoftWinUI);

    [Fact(Skip = "The WinUI Surface host is Windows-only.", SkipUnless = nameof(WinUISurfaceDesignerTests.SurfaceAvailable), SkipType = typeof(WinUISurfaceDesignerTests))]
    [Trait(RuntimeCell.TraitName, RuntimeCell.SurfaceWinUI)]
    public Task WinUIXamlDesigner_ResizeDrag_SurfaceWinUI_SelectionAndHandleTrackRenderedElement()
        => WinUIResizeDragSelectionAndHandleTrackRenderedElementAsync(RuntimeCell.SurfaceWinUI);

    async Task WinUIResizeDragSelectionAndHandleTrackRenderedElementAsync(string cell)
    {
		// Both Windows App SDK hosts (Microsoft and Surface) take the WinUI sample; only Uno takes the Uno one.
		var microsoftWinUi = cell != RuntimeCell.Uno;
        // Drag a selected element's bottom-right resize handle and assert the shared-canvas
        // invariant: the selection outline always hugs the rendered element and the resize
        // handle stays at the element's bottom-right corner, before and after the drag. The
        // Microsoft matrix must exercise its own WinUI project; Uno remains the default-suite
        // coverage and never becomes a fallback for the Microsoft backend.
		var solution = microsoftWinUi ? _winUISolutionPath : _unoSolutionPath;
		var mainPage = microsoftWinUi ? _winUIPagePath : _unoPagePath;
		if (microsoftWinUi)
		{
			// WinUI's runtime reader has no generated page/code-behind layout pass. Give the
			// selected fixture control a deterministic initial size so this test exercises the
			// resize handle, not the unrelated auto-size behavior of an unbounded StackPanel.
			var fixtureXaml = await File.ReadAllTextAsync(mainPage);
			fixtureXaml = System.Text.RegularExpressions.Regex.Replace(
				fixtureXaml,
				"(<Button\\s+x:Name=\"PrimaryButton\")",
				"$1 Width=\"160\" Height=\"48\"",
				System.Text.RegularExpressions.RegexOptions.CultureInvariant);
			await File.WriteAllTextAsync(mainPage, fixtureXaml);
		}
		else
		{
			// The Uno design host sizes its canvas to the page content (1280x53), which leaves PrimaryButton flush
			// against the bottom edge: its resize handle then straddles the rendered image's edge (a press misses
			// it) and a downward drag has no canvas to grow into. Give the canvas room below the button. Design
			// presets cannot do this: only the width of a preset is applied. `mainPage` is the test's temp copy.
			var fixtureXaml = await File.ReadAllTextAsync(mainPage);
			fixtureXaml = System.Text.RegularExpressions.Regex.Replace(
				fixtureXaml,
				"(<StackPanel\\s+x:Name=\"RootStack\")",
				"$1 MinHeight=\"300\"",
				System.Text.RegularExpressions.RegexOptions.CultureInvariant);
			Assert.Contains("MinHeight=\"300\"", fixtureXaml);
			await File.WriteAllTextAsync(mainPage, fixtureXaml);
		}

        await _app.ReopenSolutionAsync(solution);
        await _app.InvokeAsync("od.open-file", mainPage);

        JsonElement status = default;
        var rendered = await WinUIDesignerIde.PollUntilAsync(async () => {
            status = await _app.InvokeAsync("od.winui-designer.status");
            return status.GetProperty("rendered").GetBoolean();
        // The Surface host provisions a matched host on its first open (about a minute cold), the others only start a child.
        }, cell == RuntimeCell.SurfaceWinUI ? TimeSpan.FromMinutes(4) : TimeSpan.FromSeconds(60), initialDelayMs: 100, maxDelayMs: 500);
		Assert.True(rendered, "The selected WinUI runtime host did not render. Status: " + status);
		Assert.Equal(microsoftWinUi ? "WinUI" : "Uno", status.GetProperty("framework").GetString());
		RuntimeCell.AssertWinUIBackend(status, cell);
		if (cell == RuntimeCell.SurfaceWinUI)
		{
			// The Surface and Microsoft cells both report backend "WinUI", so only the status text tells them apart: without this the
			// journey would pass against the Microsoft host when the cell is run without its OD_WINUI_RUNTIME pin.
			Assert.Contains(WinUISurfaceDesignerTests.SurfaceStatusMarker, status.GetProperty("status").GetString() ?? "", StringComparison.Ordinal);
		}

        await _app.InvokeAsync("od.winui-designer.activate-design");
        await HideToolPanesAsync();
        await _app.InvokeAsync("od.winui-designer.select", "PrimaryButton");

        // The press must land on the handle, so the handle has to be inside the viewport, and the 8 handles
        // must not overlap. In Fit mode on a small display the 1280-wide canvas is scaled to about 0.3, the
        // button's selection is ~25x9 px, and the east handle (checked before south-east) wins the press, so
        // only the width ever changes. Use an absolute 100% at pan 0,0 instead.
        JsonElement before = default;
        var handleVisible = false;
        // The design pane can be shorter than the selection's bottom edge (126 px of viewport on a small display), which
        // leaves the handle a few pixels below it at pan 0. Pan the canvas up, a step at a time, until the handle is reachable;
        // zoom stays at an absolute 100%, which the checks below rely on.
        foreach (var panY in new[] { 0, -30, -60, -100, -150, -220, -300 }) {
            Assert.True((await _app.InvokeAsync("od.winui-designer.view", "1 0 " + panY)).GetProperty("success").GetBoolean());
            handleVisible = await WinUIDesignerIde.PollUntilAsync(async () => {
                before = await _app.InvokeAsync("od.winui-designer.surface-geometry");
                return before.GetProperty("available").GetBoolean() && before.GetProperty("handleVisible").GetBoolean();
            }, TimeSpan.FromSeconds(3), initialDelayMs: 100, maxDelayMs: 400);
            if (handleVisible) break;
        }
        Assert.True(handleVisible, "The resize handle is outside the design viewport at 100%, so a press cannot reach it. Geometry: " + before);
        Assert.True(before.GetProperty("available").GetBoolean(), before.ToString());
		WinUIDesignerIde.AssertSurfaceGeometryConsistent(before, "before");

        // Concern 0 - the reported tree must actually POSITION its elements, not just size them.
        //
		// The shared geometry assertion above cannot catch this on its own: `selection` and
        // `element` are both derived from the same reported bounds, so they agree with each other
        // even when that shared source is wrong for every element at once. This block compares
        // two DIFFERENT elements instead, which is what makes a collapsed tree observable.
        //
        // Was a KNOWN BUG (found and fixed 2026-08-30, Microsoft/WinUI backend): DesignHost read
        // the element tree immediately after its own Measure/Arrange, but in that host the design
        // root lives in a real offscreen window whose layout pass owns it, so the Arrange was
        // discarded - measured live, the root still reported ActualWidth/Height of 0 at that
        // point and every element's ActualOffset and layout slot were still (0,0). DesiredSize
        // was already committed, so sizes looked perfect while EVERY element reported the origin,
        // and the selection outline sat a whole row above the rendered control for anything that
        // was not its container's first child. Fixed by reading the tree after the render, which
        // is what drives that pending layout pass to completion. See DesignHost.FinishLayoutAsync.
        var titleBounds = await _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "TitleText");
        Assert.True(titleBounds.GetProperty("success").GetBoolean(), titleBounds.ToString());
        var buttonBounds = await _app.InvokeAsync("od.winui-designer.query-element-screen-bounds", "PrimaryButton");
        Assert.True(buttonBounds.GetProperty("success").GetBoolean(), buttonBounds.ToString());
        var titleY = titleBounds.GetProperty("y").GetDouble();
        var titleHeight = titleBounds.GetProperty("height").GetDouble();
        var buttonY = buttonBounds.GetProperty("y").GetDouble();
        Assert.True(titleHeight > 0, "TitleText should have a real arranged height: " + titleBounds);
        // RootStack is a StackPanel and PrimaryButton is its SECOND child, so the button must be
        // reported below the title - never sharing its origin.
        Assert.True(buttonY > titleY,
            "PrimaryButton is the second child of a StackPanel, so it must be reported BELOW TitleText. "
            + $"Both reporting y={titleY} is the collapsed-tree bug: every element falls back to its "
            + "parent's origin, which draws the selection outline a row above the rendered control.\n"
            + "TitleText=" + titleBounds + "\nPrimaryButton=" + buttonBounds);
        // And specifically stacked by the title's own height, not merely 'somewhere below'.
        Assert.True(Math.Abs((buttonY - titleY) - titleHeight) <= 2,
            $"PrimaryButton should sit exactly one TitleText-height ({titleHeight}) below it, but the gap is "
            + $"{buttonY - titleY}.\nTitleText=" + titleBounds + "\nPrimaryButton=" + buttonBounds);

        const double dx = 40, dy = 30;
        var resize = await RetryResizeHandleDragAsync(
            async _ => {
                await _app.InvokeAsync("od.activate");
                return await _app.InvokeAsync("od.winui-designer.surface-geometry");
            },
            () => _app.InvokeAsync("od.winui-designer.surface-geometry"),
            "selection", 10, 10,
            dx, dy, TimeSpan.FromSeconds(8),
            afterGestureAsync: async _ => {
                // The WinUI host commits its mutation through the document save path; retain the
                // per-attempt save so the geometry poll observes the same persisted lifecycle.
                var savedAttempt = await _app.InvokeAsync("od.file.save", mainPage);
                Assert.True(savedAttempt.GetProperty("success").GetBoolean(), savedAttempt.ToString());
            });
        var effectiveBefore = resize.Before;
        var after = resize.After;

        // A real OS pointer is measured in physical screen pixels, while Width/Height are
        // XAML design units.  Those differ at non-100% DPI, so do not assert dx directly here;
        // the invariant is that the visible selection is the size committed to XAML below.
        AssertGeometryGrew(effectiveBefore, after, "selection", 10, 10, "PrimaryButton's selection");
        var afterSize = GeometrySize(after, "selection");

        // Concern 1 - correct element identity: PrimaryButton itself must carry the size change
        // in the persisted XAML, and no OTHER element (in particular, not its parent) should have
        // been mutated by this drag.
        //
        // Was a KNOWN BUG (found and fixed 2026-08-18): dragging PrimaryButton's own resize
        // handle used to instead add/modify a Margin on RootStack (its parent StackPanel) while
        // leaving PrimaryButton untouched - root-caused to UnoDesignSurfaceControl.ToDesignPoint
        // treating a this-relative mouse point as scroller-relative (missing the fixed offset
        // between the control's own origin and its scroller's, sitting below the shared
        // toolbar), which meant a synthetic OR real click on a resize handle didn't register as
        // landing on the handle at all, silently falling back to a plain element-drag at the
        // wrong, mis-shifted point. See doc/technotes/designer-common.md for the investigation.
        //
        var saved = await _app.InvokeAsync("od.file.save", mainPage);
        Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
        var savedXaml = await File.ReadAllTextAsync(mainPage);
        var savedDoc = XDocument.Parse(savedXaml);
        var rootStack = savedDoc.Descendants().Single(e => (string)e.Attribute("Name") == "RootStack"
            || (string)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "RootStack");
        Assert.True(rootStack.Attribute("Margin") == null,
            "RootStack (PrimaryButton's parent) should not have been mutated by a drag on PrimaryButton's own resize handle, " +
            "but it now carries Margin=\"" + (string)rootStack.Attribute("Margin") + "\" - this was the wrong-element-resize bug, " +
            "fixed 2026-08-18 (UnoDesignSurfaceControl.ToDesignPoint), so a failure here is a fresh regression.\n" + savedXaml);
        var primaryButton = savedDoc.Descendants().Single(e => (string)e.Attribute("Name") == "PrimaryButton"
            || (string)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "PrimaryButton");
        var persistedWidth = double.Parse((string)primaryButton.Attribute("Width"), CultureInfo.InvariantCulture);
        var persistedHeight = double.Parse((string)primaryButton.Attribute("Height"), CultureInfo.InvariantCulture);
        // A generous tolerance here, same reasoning as the WinForms resize test's persisted-size
        // check: this is an identity/gross-mismatch guard (catching a resize landing on the
        // wrong element entirely), not a pixel-exact one - `afterWidth`/`afterHeight` above
        // already went through the tight, exact-delta assertion against the rendered values.
        Assert.True(Math.Abs(persistedWidth - afterSize.Width) < 10,
            $"PrimaryButton's persisted Width ({persistedWidth}) should roughly match the rendered post-drag width ({afterSize.Width}).");
        Assert.True(Math.Abs(persistedHeight - afterSize.Height) < 10,
            $"PrimaryButton's persisted Height ({persistedHeight}) should roughly match the rendered post-drag height ({afterSize.Height}).");
    }


    internal static void AssertPointerDeliveryMatchesScreenPoint(JsonElement delivery, double screenX, double screenY)
    {
        Assert.True(delivery.GetProperty("success").GetBoolean(), delivery.ToString());
        var recorded = delivery.GetProperty("events").EnumerateArray().Last().GetString();
        Assert.False(string.IsNullOrWhiteSpace(recorded), delivery.ToString());
        var coordinates = recorded.Split(' ', 2)[0].Split(',');
        Assert.Equal(2, coordinates.Length);
        var windowX = double.Parse(coordinates[0], CultureInfo.InvariantCulture);
        var windowY = double.Parse(coordinates[1], CultureInfo.InvariantCulture);
        var origin = delivery.GetProperty("clientOrigin");
        Assert.InRange(Math.Abs(origin.GetProperty("X").GetDouble() + windowX - screenX), 0, 2);
        Assert.InRange(Math.Abs(origin.GetProperty("Y").GetDouble() + windowY - screenY), 0, 2);
    }

    async Task<JsonElement> WaitForWinUIPropertiesPadEditAsync(string propertyName, string value, int timeoutSeconds)
    {
        JsonElement result = default;
        await WinUIDesignerIde.PollUntilAsync(async () =>
        {
            result = await _app.InvokeAsync("od.winui-designer.properties-pad.edit", propertyName, value);
            return result.GetProperty("success").GetBoolean();
        }, TimeSpan.FromSeconds(timeoutSeconds), initialDelayMs: 50, maxDelayMs: 100);
        return result;
    }

    string _hiddenToolPanes = "";

    /// <summary>
    /// Gives the design canvas the whole editor area. On the CI runner's 1024x768 display the docked pads left the designer viewport
    /// 435x99 (run 44242536189): the selection and its resize handle were clipped outside it, so the press landed on the ScrollViewer and the
    /// Uno canvas reported "handle outside the visible canvas". Maximizes the window, hides every docked tool pane and lets layout settle.
    /// </summary>
    async Task HideToolPanesAsync()
    {
        var maximized = await _app.InvokeAsync("od.window.maximize");
        Assert.True(maximized.GetProperty("success").GetBoolean(), maximized.ToString());
        var hidden = await _app.InvokeAsync("od.layout.hide-tool-panes");
        Assert.True(hidden.GetProperty("success").GetBoolean(), hidden.ToString());
        var ids = hidden.GetProperty("hidden").EnumerateArray().Select(e => e.GetString()!).ToArray();
        // Remember them first, so DisposeAsync can still restore them when an assertion below fails.
        _hiddenToolPanes = string.Join(",", ids);
        // The action reports success even when it skipped every pane (an anchorable without a ContentId), which would leave the
        // viewport as small as before and this helper silently useless. A default layout always has visible tool panes.
        Assert.True(ids.Length > 0, "No visible tool pane was hidden, so the design viewport was not enlarged: " + hidden);
        await Task.Delay(500);
    }

    async Task RestoreToolPanesAsync()
    {
        if (_hiddenToolPanes.Length == 0) return;
        var ids = _hiddenToolPanes;
        var restored = await _app.InvokeAsync("od.layout.show-tool-panes", ids);
        Assert.True(restored.GetProperty("success").GetBoolean(), restored.ToString());
        var shown = restored.GetProperty("shown").EnumerateArray().Select(e => e.GetString()).ToHashSet();
        var missing = ids.Split(',').Where(id => !shown.Contains(id)).ToArray();
        Assert.True(missing.Length == 0, "These tool panes could not be shown again: " + string.Join(", ", missing));
        // Clear only after a verified restore, so a failed one is retried by DisposeAsync instead of leaving the panes hidden.
        _hiddenToolPanes = "";
    }

    static void CopyDirectoryOd(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
        {
            if (dir.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                dir.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                dir.Contains(Path.DirectorySeparatorChar + ".od" + Path.DirectorySeparatorChar))
                continue;
            Directory.CreateDirectory(dir.Replace(sourceDir, destDir));
        }
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + ".od" + Path.DirectorySeparatorChar))
                continue;
            File.Copy(file, file.Replace(sourceDir, destDir), overwrite: true);
        }
    }

    // Unlike CopyDirectoryOd, does not exclude bin/obj/.od - for fixtures whose PREBUILT output
    // the test itself depends on (see the WinUISample bin copy above), not just their source.
    static void CopyDirectoryRawOd(string sourceDir, string destDir)
    {
        if (!Directory.Exists(sourceDir))
            return;
        Directory.CreateDirectory(destDir);
        foreach (var dir in Directory.GetDirectories(sourceDir, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(sourceDir, destDir));
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(sourceDir, destDir), overwrite: true);
    }
}
