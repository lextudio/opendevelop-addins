using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

public sealed class HexEditorTests() : AddInTestBase("HexEditor", "HexEditor.addin")
{
    /// <summary>The editor's context menu, from the generated manifest, builds with every command resolved.</summary>
    [Fact]
    public async Task EditorContextMenu_Builds()
    {
        var menu = await Ide.InvokeAsync("od.menu.describe-path", "/OpenDevelop/Extensibility/ContextMenus/HexEditor.Editor");
        Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
        // Cut, Copy (Copy as Binary, Copy as Hex String), Paste, Delete, -, Select All, -, Save, Save As, -, Close.
        Assert.Equal(11, menu.GetProperty("items").GetArrayLength());
        Assert.Contains("hex", menu.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Could not find command", Ide.Output);
        Assert.DoesNotContain("Cannot find class", Ide.Output);
    }

    /// <summary>Copy &gt; Copy as Hex String is a VS-shaped Command: its codon runs it in process, and with no hex
    /// view active it does nothing instead of failing.</summary>
    [Fact]
    public async Task CopyAsHexString_RunsAsAnExtensionCommand()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/OpenDevelop/Extensibility/ContextMenus/HexEditor.Editor/Copy",
            "HexEditor.Commands.CopyAsHexString");
        Assert.True(ran.GetProperty("ran").GetBoolean(), ran.ToString());
        Assert.Equal("extension", ran.GetProperty("kind").GetString());
        await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("at HexEditor.", Ide.Output);
    }
}
public sealed class ResourceEditorTests() : AddInTestBase("ResourceEditor", "ResourceEditor.addin")
{
    static async Task<string> WriteResxAsync()
    {
        string file = Path.Combine(Path.GetTempPath(), "od-it-" + Guid.NewGuid().ToString("N") + ".resx");
        await File.WriteAllTextAsync(file, """
            <?xml version="1.0" encoding="utf-8"?>
            <root>
              <resheader name="resmimetype"><value>text/microsoft-resx</value></resheader>
              <resheader name="version"><value>2.0</value></resheader>
              <resheader name="reader"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
              <resheader name="writer"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>
              <data name="Greeting" xml:space="preserve"><value>Hello</value></data>
            </root>
            """);
        return file;
    }

    [Fact]
    public async Task ResxFile_OpensInTheResourceEditor()
    {
        string file = await WriteResxAsync();
        try
        {
            var view = await OpenAsync(file);
            Assert.Equal(file, view.GetProperty("fileName").GetString());
            Assert.Contains("Resource", view.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(file); }
    }

    /// <summary>The resource list's context menu, from the generated manifest, builds with every command resolved.</summary>
    [Fact]
    public async Task ResourceListContextMenu_Builds()
    {
        // Without a resource editor active its commands are disabled, not failing.
        JsonElement idle = default;
        for (int i = 0; i < 100; i++) {
            idle = await Ide.InvokeAsync("od.menu.describe-path", "/OpenDevelop/Extensibility/ContextMenus/ResourceEditor.ResourceList");
            if (idle.GetProperty("success").GetBoolean() && !idle.GetProperty("items")[0].GetProperty("enabled").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(idle.GetProperty("success").GetBoolean(), idle.ToString());
        Assert.False(idle.GetProperty("items")[0].GetProperty("enabled").GetBoolean(), idle.ToString());

        string file = await WriteResxAsync();
        try
        {
            await OpenAsync(file);
            // The commands follow the active editor: Add String Entry, allowed with no selection, turns enabled.
            JsonElement menu = default;
            for (int i = 0; i < 100; i++) {
                menu = await Ide.InvokeAsync("od.menu.describe-path", "/OpenDevelop/Extensibility/ContextMenus/ResourceEditor.ResourceList");
                if (menu.GetProperty("success").GetBoolean() && menu.GetProperty("items")[0].GetProperty("enabled").GetBoolean())
                    break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(menu.GetProperty("success").GetBoolean(), menu.ToString());
            Assert.True(menu.GetProperty("items")[0].GetProperty("enabled").GetBoolean(), menu.ToString());
            // Add String, Add Boolean, Add Files, -, Save As, Rename, Copy Name, Edit Comment, Delete, -, Cut, Copy, Paste, -, Select All.
            Assert.Equal(15, menu.GetProperty("items").GetArrayLength());
            Assert.DoesNotContain("Could not find command", Ide.Output);
            Assert.DoesNotContain("Cannot find class", Ide.Output);
        }
        finally { File.Delete(file); }
    }
}
public sealed class SourceAnalysisTests() : AddInTestBase("SourceAnalysis", "SourceAnalysis.addin");
public sealed class AddinScoutTests() : AddInTestBase("AddinScout", "AddinScout.addin")
{
    const string ViewType = "AddInScout.AddInScoutViewContent";

    /// <summary>Tools > AddIn Scout, a VS-shaped Command, opens the add-in tree view.</summary>
    [Fact]
    public async Task AddInScout_OpensFromTheToolsMenu()
    {
        var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Tools", "AddInScout.AddInScoutCommand");
        Assert.True(ran.GetProperty("ran").GetBoolean(), "The AddIn Scout command did not run: " + ran);
        try {
            string typeName = "";
            for (int i = 0; i < 100 && typeName != ViewType; i++) {
                var view = await Ide.InvokeAsync("od.active-view");
                typeName = view.TryGetProperty("typeName", out var name) ? name.GetString() ?? "" : "";
                if (typeName != ViewType)
                    await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.Equal(ViewType, typeName);
        } finally {
            await Ide.InvokeAsync("od.close-active-view");
        }
    }
}
public sealed class CppBindingTests() : AddInTestBase("CppBinding", "CppBinding.addin")
{
    /// <summary>The binding declares InstallationTargetOperatingSystems = Windows (its .vcxproj projects need Visual
    /// Studio's C++ build tools): loaded there, and elsewhere listed with a load error but not loaded.</summary>
    [Fact]
    public override async Task AddIn_IsLoaded()
    {
        if (OperatingSystem.IsWindows())
        {
            await base.AddIn_IsLoaded();
            return;
        }
        var entry = await Ide.FindAddInAsync(Manifest);
        Assert.True(entry is not null, $"{Manifest} is not listed:\n{await Ide.InvokeAsync("od.addins")}\n{Ide.Output}");
        Assert.False(entry.Value.GetProperty("enabled").GetBoolean(), entry.Value.ToString());
        Assert.Equal("CustomError", entry.Value.GetProperty("action").GetString());
        Assert.DoesNotContain("Cannot find class", Ide.Output);
    }
}
public sealed class FiletypeRegistererTests() : AddInTestBase("FiletypeRegisterer", "ICSharpCode.FiletypeRegisterer.addin");
public sealed class ReportingTests() : AddInTestBase("ICSharpCode.Reporting.Addin", "ICSharpCode.Reporting.addin");
public sealed class WorkflowDesignerTests() : AddInTestBase("WorkflowDesigner", "ICSharpCode.WorkflowDesigner.addin");

public sealed class MewUIDesignerTests() : AddInTestBase("MewUIDesigner", "ICSharpCode.MewUIDesigner.addin")
{
    [Fact]
    public async Task MxamlFile_OpensInTheMewUIDesigner()
    {
        string dir = Path.Combine(Path.GetTempPath(), "od-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "MainWindow.mxaml");
        await File.WriteAllTextAsync(file, """
            <?xml version="1.0" encoding="utf-8"?>
            <Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="Sample.MainWindow" Name="MainWindow" Title="Sample">
              <StackPanel Name="rootPanel" Spacing="8">
                <Label Name="heading" Text="Hello"/>
                <Button Name="okButton" Content="OK"/>
              </StackPanel>
            </Window>
            """);
        try
        {
            var view = await OpenAsync(file);
            Assert.Equal(file, view.GetProperty("fileName").GetString());
            JsonElement status = default;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                status = await Ide.InvokeAsync("od.mewui-designer.status");
                if (status.TryGetProperty("active", out var active) && active.GetBoolean()) break;
                await Task.Delay(500, TestContext.Current.CancellationToken);
            }
            Assert.True(status.TryGetProperty("active", out var ok) && ok.GetBoolean(), "the designer did not become active: " + status + "\n" + Ide.Output);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}

public sealed class MauiDesignerTests() : AddInTestBase("ICSharpCode.MauiDesigner.AddIn", "ICSharpCode.MauiDesigner.addin");

public sealed class StrideGameStudioTests() : AddInTestBase("ICSharpCode.StrideGameStudio", "ICSharpCode.StrideGameStudio.addin")
{
    // The add-in's startup command registers its project tree contributor, which turns a Stride game's .sdpkg into an Assets
    // subtree in the Projects pad. Uses the FirstPersonShooter template of the stride submodule.
    [Fact]
    public async Task StartupCommand_ShowsAStrideGamesAssetsInTheProjectsPad()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "addins.txt")))
            root = root.Parent;
        Assert.NotNull(root);
        string gameDir = Path.Combine(root.FullName, "externals", "stride", "samples", "Templates", "FirstPersonShooter", "FirstPersonShooter",
            "FirstPersonShooter.Game");
        string game = Path.Combine(gameDir, "FirstPersonShooter.Game.csproj");
        Assert.SkipUnless(File.Exists(game), "The stride submodule is not checked out: " + game);

        // Opening the game generates a solution beside it and a "<Game>.Desktop" launcher project; leave the checkout as it was.
        string generatedSolution = Path.Combine(gameDir, "FirstPersonShooter.Game.sln");
        string generatedLauncher = Path.Combine(Path.GetDirectoryName(gameDir)!, "FirstPersonShooter.Desktop");
        bool hadSolution = File.Exists(generatedSolution), hadLauncher = Directory.Exists(generatedLauncher);
        try
        {
            var opened = await Ide.InvokeAsync("od.open-solution", game);
            Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
            string last = "";
            for (var deadline = DateTime.UtcNow.AddSeconds(90); DateTime.UtcNow < deadline; await Task.Delay(500, TestContext.Current.CancellationToken))
            {
                var browser = await Ide.InvokeAsync("od.project-browser-state", "FirstPersonShooter.Game");
                last = browser.ToString();
                if (browser.GetProperty("success").GetBoolean()
                    && Flatten(browser.GetProperty("project")).Where(n => n.GetProperty("name").GetString() == "Assets")
                        .SelectMany(Flatten).Any(n => n.GetProperty("name").GetString()!.EndsWith(".sdscene", StringComparison.OrdinalIgnoreCase)))
                    return;
            }
            Assert.Fail("The game's .sdscene did not show under Assets: " + last + "\n" + Ide.Output);
        }
        finally
        {
            try
            {
                if (!hadSolution && File.Exists(generatedSolution))
                    File.Delete(generatedSolution);
                if (!hadLauncher && Directory.Exists(generatedLauncher))
                    Directory.Delete(generatedLauncher, true);
            }
            catch (IOException) { }
        }
    }

    static IEnumerable<JsonElement> Flatten(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray())
                foreach (var descendant in Flatten(child))
                    yield return descendant;
    }
}
