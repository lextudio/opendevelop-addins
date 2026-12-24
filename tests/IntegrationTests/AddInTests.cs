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

    /// <summary>Tools &gt; Options &gt; Tools &gt; Hex Editor is an OptionsPage over the add-in's own control: what the dialog's OK
    /// stores, the next page shows.</summary>
    [Fact]
    public async Task OptionsPage_StoresWhatItShows()
    {
        async Task<string> PageAsync(string value)
        {
            var page = await Ide.InvokeAsync("od.options.extension-options-page", "HexEditor.HexEditorOptionsPage", "sizeToFitBox", value);
            Assert.True(page.GetProperty("success").GetBoolean(), page.ToString());
            return page.GetProperty("value").GetString()!;
        }
        string original = await PageAsync(""), other = original == "True" ? "False" : "True";
        await PageAsync(other);
        Assert.Equal(other, await PageAsync(""));
        await PageAsync(original);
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
            // The IDE's view around an extension's document editor; a text editor would be another type.
            Assert.EndsWith(".ExtensionEditorView", view.GetProperty("typeName").GetString());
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

            // The add-in lists itself, and its details replace those of the add-in selected at first.
            var self = await Ide.InvokeAsync("od.addin-scout.select-add-in", "AddInScout");
            Assert.True(self.GetProperty("success").GetBoolean(), self.ToString());
            Assert.Equal("AddInScout", self.GetProperty("addIn").GetString());
            Assert.Contains("Satguru P Srivastava", await Ide.GetUITreeTextAsync());

            // The merged tree reaches a path several add-ins add to, and its codons are drawn as rows.
            const string ToolsMenu = "/SharpDevelop/Workbench/MainMenu/Tools";
            var tools = await Ide.InvokeAsync("od.addin-scout.select-path", ToolsMenu);
            Assert.True(tools.GetProperty("success").GetBoolean(), tools.ToString());
            Assert.Equal(ToolsMenu, tools.GetProperty("path").GetString());
            var codons = tools.GetProperty("codons").EnumerateArray().ToArray();
            Assert.Contains(codons, c => c.GetProperty("addIn").GetString() == "AddInScout");
            Assert.True(codons.Select(c => c.GetProperty("addIn").GetString()).Distinct().Count() > 1, tools.ToString());

            // Below an add-in the same path lists only what that add-in adds.
            var own = await Ide.InvokeAsync("od.addin-scout.select-add-in", "AddInScout", ToolsMenu);
            Assert.Equal(ToolsMenu, own.GetProperty("path").GetString());
            Assert.Equal(["AddInScout"], own.GetProperty("codons").EnumerateArray().Select(c => c.GetProperty("addIn").GetString()));
            await Ide.InvokeAsync("od.addin-scout.select-path", ToolsMenu);
            Assert.True(tools.GetProperty("realizedRows").GetInt32() > 0, tools.ToString());

            var search = await Ide.InvokeAsync("od.addin-scout.search", "addinscout");
            Assert.Equal(["AddInScout"], search.GetProperty("visibleAddIns").EnumerateArray().Select(a => a.GetString()));

            // Clearing the search brings everything back and leaves the selected path selected.
            var cleared = await Ide.InvokeAsync("od.addin-scout.search", "");
            Assert.True(cleared.GetProperty("visibleAddIns").GetArrayLength() > 1, cleared.ToString());
            Assert.Equal(ToolsMenu, cleared.GetProperty("path").GetString());

            // The same for a path selected while searching: its folders were expanded only by the search.
            await Ide.InvokeAsync("od.addin-scout.search", "OptionsDialog");
            const string Options = "/SharpDevelop/Dialogs/OptionsDialog";
            var found = await Ide.InvokeAsync("od.addin-scout.select-path", Options);
            Assert.True(found.GetProperty("success").GetBoolean(), found.ToString());
            Assert.Equal(Options, (await Ide.InvokeAsync("od.addin-scout.search", "")).GetProperty("path").GetString());
        } finally {
            await Ide.InvokeAsync("od.close-active-view");
        }
    }
}
/// <summary>An add-in that declares Windows as its only operating system: loaded there, and elsewhere listed with a load
/// error but not loaded.</summary>
public abstract class WindowsAddInTestBase(string package, string manifest) : AddInTestBase(package, manifest)
{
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
/// <summary>Its .vcxproj projects need Visual Studio's C++ build tools.</summary>
public sealed class CppBindingTests() : WindowsAddInTestBase("CppBinding", "CppBinding.addin");
public sealed class FiletypeRegistererTests() : WindowsAddInTestBase("FiletypeRegisterer", "ICSharpCode.FiletypeRegisterer.addin");
public sealed class ReportingTests() : AddInTestBase("ICSharpCode.Reporting.Addin", "ICSharpCode.Reporting.Addin.addin")
{
    /// <summary>A report opens in the designer and its tab closes again without an error, also a second time.</summary>
    [Fact]
    public async Task Report_OpensAndCloses()
    {
        string file = await WriteReportAsync();
        string text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        try
        {
            for (int i = 0; i < 2; i++)
            {
                var view = await OpenAsync(file);
                Assert.Equal(file, view.GetProperty("fileName").GetString());
                Assert.EndsWith(".ExtensionEditorView", view.GetProperty("typeName").GetString());
                // InvokeAsync throws when closing the view does.
                var closed = await Ide.InvokeAsync("od.close-active-view");
                Assert.True(closed.GetProperty("success").GetBoolean(), closed.ToString());
            }
            // Opening and closing a report does not change it.
            Assert.Equal(text, await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        }
        finally { File.Delete(file); }
    }

    /// <summary>Edit &gt; Select All, Copy, Paste and Undo of the IDE reach the report's items, through the system's clipboard.</summary>
    [Fact]
    public async Task Report_CopiesAndPastesItems()
    {
        string file = await WriteReportAsync();
        try
        {
            await OpenAsync(file);
            // The Edit menu's commands go to the element with the keyboard focus, which only the window in front has. The user has not
            // clicked into the report yet.
            await Ide.InvokeAsync("od.activate");
            JsonElement windows = default;
            string? focus = null;
            for (int i = 0; i < 50 && focus != "SDWindowsFormsHost"; i++)
            {
                await Task.Delay(100, TestContext.Current.CancellationToken);
                windows = await Ide.InvokeAsync("od.windows");
                focus = windows.GetProperty("windows").EnumerateArray().Select(w => w.GetProperty("focus").GetString()).FirstOrDefault(f => f != null);
            }
            Assert.True(focus == "SDWindowsFormsHost", windows.ToString());
            foreach (string command in new[] { "SelectAll", "Copy", "Paste" })
                await EditAsync(command);
            string saved = await SaveAsync();
            Assert.Contains("<Name>Title1</Name>", saved);
            Assert.Contains("<Name>Title1_1</Name>", saved);
            await EditAsync("Undo");
            Assert.DoesNotContain("<Name>Title1_1</Name>", await SaveAsync());
            await Ide.InvokeAsync("od.close-active-view");
        }
        finally { File.Delete(file); }

        async Task EditAsync(string command)
        {
            var ran = await Ide.InvokeAsync("od.menu.invoke-path", "/SharpDevelop/Workbench/MainMenu/Edit", command);
            Assert.True(ran.GetProperty("success").GetBoolean() && ran.GetProperty("ran").GetBoolean(), ran.ToString());
        }

        async Task<string> SaveAsync()
        {
            var saved = await Ide.InvokeAsync("od.file.save", file);
            Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
            return await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        }
    }

    static async Task<string> WriteReportAsync()
    {
        static string Section(string name, int top, string items) => $"<BaseSection><Location>50, {top}</Location><Size>727, 100</Size>"
            + $"<SectionOffset>0</SectionOffset><Name>{name}</Name><Items>{items}</Items></BaseSection>";
        string file = Path.Combine(Path.GetTempPath(), "od-it-" + Guid.NewGuid().ToString("N") + ".srd");
        string text = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<ReportModel><ReportSettings><ReportSettings><ReportName>Report1</ReportName>"
            + "<FileName>r.srd</FileName></ReportSettings></ReportSettings><SectionCollection>"
            + Section("ReportHeader", 60, "<BaseTextItem><Location>40, 20</Location><Size>200, 20</Size><Text>Hello</Text><Name>Title1</Name></BaseTextItem>")
            + Section("ReportPageHeader", 170, "") + Section("ReportDetail", 280, "") + Section("ReportPageFooter", 390, "")
            + Section("ReportFooter", 500, "") + "</SectionCollection></ReportModel>";
        await File.WriteAllTextAsync(file, text, TestContext.Current.CancellationToken);
        return file;
    }
}
public sealed class WorkflowDesignerTests() : AddInTestBase("WorkflowDesigner", "ICSharpCode.WorkflowDesigner.addin")
{
    /// <summary>A workflow opens in the designer, validates, runs, stops at a breakpoint and steps, and takes toolbox
    /// inserts, undo/redo and moves between containers.</summary>
    [Fact]
    public async Task WorkflowXaml_OpensRunsDebugsAndEdits()
    {
        var workflow = Path.Combine(Path.GetTempPath(), "od-it-workflow-" + Guid.NewGuid().ToString("N") + ".xaml");
        await File.WriteAllTextAsync(workflow, """
            <Activity xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
                      xmlns:s="clr-namespace:System.Activities.Statements;assembly=System.Activities">
              <s:Sequence DisplayName="Integration sequence">
                <s:Delay Duration="00:00:00.2" />
                <s:Delay Duration="00:00:00.2" />
                <s:WriteLine Text="OpenDevelop CoreWF integration" />
              </s:Sequence>
            </Activity>
            """, TestContext.Current.CancellationToken);
        try
        {
            // What the Output pad shows before the designer writes its log.
            var output = await Ide.InvokeAsync("od.output-append", "Reading", "text the user reads");
            Assert.Equal("Reading", output.GetProperty("selectedCategory").GetString());
            var opened = await Ide.InvokeAsync("od.open-file", workflow);
            Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
            var designer = await Ide.InvokeAsync("od.activate-secondary-view", workflow,
                "ICSharpCode.WorkflowDesigner.WorkflowDesignerViewContent");
            Assert.True(designer.GetProperty("success").GetBoolean(), designer.ToString());
            Assert.Equal("ICSharpCode.WorkflowDesigner.WorkflowDesignerViewContent", designer.GetProperty("typeName").GetString());
            Assert.Contains("Host started", (await Ide.InvokeAsync("od.output-text", "Workflow Designer")).GetProperty("text").GetString());
            output = await Ide.InvokeAsync("od.output-append", "Workflow Designer", "one more line");
            Assert.Equal("Reading", output.GetProperty("selectedCategory").GetString());
            var status = await Ide.InvokeAsync("od.workflow-designer.status");
            Assert.True(status.GetProperty("active").GetBoolean(), status.ToString());
            Assert.True(status.GetProperty("hostProcessId").GetInt32() > 0, status.ToString());
            Assert.True(status.GetProperty("elementCount").GetInt32() >= 2, status.ToString());

            var validation = await Ide.InvokeAsync("od.workflow-designer.validate");
            Assert.True(validation.GetProperty("success").GetBoolean(), validation.ToString());
            Assert.True(validation.GetProperty("isValid").GetBoolean(), validation.ToString());
            var run = await Ide.InvokeAsync("od.workflow-designer.run");
            Assert.True(run.GetProperty("success").GetBoolean(), run.ToString());
            Assert.True(run.GetProperty("trace").GetArrayLength() > 0, run.ToString());

            var leaf = await Ide.InvokeAsync("od.workflow-designer.select", "0");
            Assert.True(leaf.GetProperty("success").GetBoolean(), leaf.ToString());
            var breakpoint = await Ide.InvokeAsync("od.workflow-designer.breakpoint.toggle");
            Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());
            Assert.Contains("0", breakpoint.GetProperty("breakpointElementIds").EnumerateArray().Select(id => id.GetString()));
            var started = await Ide.InvokeAsync("od.workflow-designer.debug.start");
            Assert.True(started.GetProperty("success").GetBoolean(), started.ToString());
            System.Text.Json.JsonElement debug = default;
            for (var attempt = 0; attempt < 30; attempt++) {
                debug = await Ide.InvokeAsync("od.workflow-designer.debug.state");
                Assert.True(debug.TryGetProperty("isPaused", out var paused), debug.ToString());
                if (paused.GetBoolean()) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(debug.GetProperty("isPaused").GetBoolean(), debug.ToString());
            Assert.Equal("0", debug.GetProperty("currentElementId").GetString());
            var callStack = debug.GetProperty("callStack").EnumerateArray().ToArray();
            Assert.Equal(2, callStack.Length);
            Assert.Equal("", callStack[0].GetProperty("elementId").GetString());
            Assert.Equal("0", callStack[1].GetProperty("elementId").GetString());
            Assert.Equal("Delay", callStack[1].GetProperty("typeName").GetString());
            Assert.Contains(debug.GetProperty("liveTrace").EnumerateArray().Select(entry => entry.GetString()), entry => entry?.Contains("Executing", StringComparison.Ordinal) == true);
            var stepped = await Ide.InvokeAsync("od.workflow-designer.debug.step");
            Assert.True(stepped.GetProperty("success").GetBoolean(), stepped.ToString());
            for (var attempt = 0; attempt < 30; attempt++) {
                debug = await Ide.InvokeAsync("od.workflow-designer.debug.state");
                if (debug.GetProperty("isPaused").GetBoolean() && debug.GetProperty("currentElementId").GetString() == "1") break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(debug.GetProperty("isPaused").GetBoolean(), debug.ToString());
            Assert.Equal("1", debug.GetProperty("currentElementId").GetString());
            var continued = await Ide.InvokeAsync("od.workflow-designer.debug.continue");
            Assert.True(continued.GetProperty("success").GetBoolean(), continued.ToString());
            for (var attempt = 0; attempt < 30; attempt++) {
                debug = await Ide.InvokeAsync("od.workflow-designer.debug.state");
                if (debug.GetProperty("runCompleted").GetBoolean()) break;
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }
            Assert.True(debug.GetProperty("runCompleted").GetBoolean(), debug.ToString());
            Assert.True(debug.GetProperty("succeeded").GetBoolean(), debug.ToString());
            var active = await Ide.InvokeAsync("od.active-view");
            Assert.Equal(workflow, active.GetProperty("fileName").GetString());
            Assert.Equal("ICSharpCode.WorkflowDesigner.WorkflowDesignerViewContent", active.GetProperty("typeName").GetString());

            // Exercise toolbox + history after the execution test has consumed the original
            // workflow. These calls remain against the same external addin child instance.
            var selected = await Ide.InvokeAsync("od.workflow-designer.select", "");
            Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
            var inserted = await Ide.InvokeAsync("od.workflow-designer.toolbox.insert", "WriteLine");
            Assert.True(inserted.GetProperty("success").GetBoolean(), inserted.ToString());
            var undo = await Ide.InvokeAsync("od.workflow-designer.undo");
            Assert.True(undo.GetProperty("success").GetBoolean(), undo.ToString());
            var redo = await Ide.InvokeAsync("od.workflow-designer.redo");
            Assert.True(redo.GetProperty("success").GetBoolean(), redo.ToString());

            // A generic activity carries its type argument in the toolbox item's type name, the
            // same form the type-argument prompt produces when one is dropped.
            var rootSelected = await Ide.InvokeAsync("od.workflow-designer.select", "");
            Assert.True(rootSelected.GetProperty("success").GetBoolean(), rootSelected.ToString());
            var beforeGeneric = (await Ide.InvokeAsync("od.workflow-designer.status")).GetProperty("elementCount").GetInt32();
            var genericInsert = await Ide.InvokeAsync("od.workflow-designer.toolbox.insert",
                "System.Activities.Statements.ForEach`1, System.Activities|System.String");
            Assert.True(genericInsert.GetProperty("success").GetBoolean(), genericInsert.ToString());
            Assert.True(genericInsert.GetProperty("elementCount").GetInt32() > beforeGeneric, genericInsert.ToString());
            var genericId = genericInsert.GetProperty("selectedElementId").GetString();
            Assert.False(string.IsNullOrEmpty(genericId), genericInsert.ToString());
            var genericStatus = await Ide.InvokeAsync("od.workflow-designer.status");
            Assert.Equal("ForEach`1", genericStatus.GetProperty("selectedElementType").GetString());

            // The workflow must still validate: a dropped generic loop is seeded with an empty
            // sequence of its own element type rather than a null required argument.
            var genericValidation = await Ide.InvokeAsync("od.workflow-designer.validate");
            Assert.True(genericValidation.GetProperty("isValid").GetBoolean(), genericValidation.ToString());

            // Moving an activity into another container keeps the subtree, so the element count
            // does not change.
            var movedInto = await Ide.InvokeAsync("od.workflow-designer.move-into", "0", genericId + ".$foreach-body");
            Assert.True(movedInto.GetProperty("success").GetBoolean(), movedInto.ToString());
            var refusedMove = await Ide.InvokeAsync("od.workflow-designer.move-into", genericId!, genericId!);
            Assert.False(refusedMove.GetProperty("success").GetBoolean(), refusedMove.ToString());

            var imports = await Ide.InvokeAsync("od.workflow-designer.imports");
            Assert.Contains("System", imports.GetProperty("imports").EnumerateArray().Select(entry => entry.GetString()));
        }
        finally
        {
            File.Delete(workflow);
        }
    }
}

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

    /// <summary>The shared od.designer.* actions, which work on any designer an extension declares, edit, save and
    /// recover this one.</summary>
    [Fact]
    public async Task SharedDesignerActions_EditSaveAndRecoverTheDocument()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host renders on macOS and Windows only.");
        string dir = Path.Combine(Path.GetTempPath(), "od-it-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "MainWindow.mxaml");
        await File.WriteAllTextAsync(file, """
            <?xml version="1.0" encoding="utf-8"?>
            <Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="Sample.MainWindow" Name="MainWindow" Title="Sample">
              <StackPanel Name="rootPanel" Spacing="8">
                <Label Name="heading" Text="Hello"/>
              </StackPanel>
            </Window>
            """, TestContext.Current.CancellationToken);
        try
        {
            await OpenAsync(file);
            var status = await WaitForStatusAsync(s => s.GetProperty("elementCount").GetInt32() == 3 && s.GetProperty("hasFrame").GetBoolean());
            Assert.Equal("ICSharpCode.MewUIDesigner.MewUI", status.GetProperty("designer").GetString());
            // The IDE draws the window around the client area the host rendered.
            Assert.Equal("Sample", status.GetProperty("windowFrame").GetProperty("title").GetString());
            Assert.Equal(file, status.GetProperty("file").GetString());
            Assert.Contains("Button", status.GetProperty("toolbox").EnumerateArray().Select(t => t.GetString()));
            int hostProcess = status.GetProperty("hostProcessId").GetInt32();
            Assert.True(hostProcess > 0, status.ToString());

            string heading = FindId(await Ide.InvokeAsync("od.designer.tree"), "heading");
            Accepted(await Ide.InvokeAsync("od.designer.select", heading));
            Accepted(await Ide.InvokeAsync("od.designer.set-property", heading, "Text", "Changed"));

            Accepted(await Ide.InvokeAsync("od.designer.select", FindId(await Ide.InvokeAsync("od.designer.tree"), "rootPanel")));
            Accepted(await Ide.InvokeAsync("od.designer.add", "Button"));
            await WaitForStatusAsync(s => s.GetProperty("elementCount").GetInt32() == 4);
            string saved = await SaveAsync(file);
            Assert.True(saved.Contains("Text=\"Changed\""), saved);
            Assert.Contains("<Button", saved);

            // The new control stays selected, so deleting the selection takes it out again.
            Accepted(await Ide.InvokeAsync("od.designer.delete-selected"));
            await WaitForStatusAsync(s => s.GetProperty("elementCount").GetInt32() == 3);

            Accepted(await Ide.InvokeAsync("od.designer.restart-host"));
            status = await WaitForStatusAsync(s => s.GetProperty("elementCount").GetInt32() == 3 && s.GetProperty("hasFrame").GetBoolean());
            Assert.NotEqual(hostProcess, status.GetProperty("hostProcessId").GetInt32());
            heading = FindId(await Ide.InvokeAsync("od.designer.tree"), "heading");
            Accepted(await Ide.InvokeAsync("od.designer.set-property", heading, "Text", "After recovery"));
            saved = await SaveAsync(file);
            Assert.True(saved.Contains("Text=\"After recovery\""), saved);
            Assert.DoesNotContain("<Button", saved);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }

        void Accepted(JsonElement result)
            => Assert.True(result.TryGetProperty("accepted", out var accepted) && accepted.GetBoolean(), result + "\n" + Ide.Output);
    }

    async Task<JsonElement> WaitForStatusAsync(Func<JsonElement, bool> ready)
    {
        JsonElement status = default;
        for (var deadline = DateTime.UtcNow.AddSeconds(60); DateTime.UtcNow < deadline; await Task.Delay(300, TestContext.Current.CancellationToken))
        {
            status = await Ide.InvokeAsync("od.designer.status");
            if (status.TryGetProperty("found", out var found) && found.GetBoolean() && ready(status)) return status;
        }
        Assert.Fail("The designer never reached the expected state: " + status + "\n" + Ide.Output);
        return status;
    }

    async Task<string> SaveAsync(string file)
    {
        var saved = await Ide.InvokeAsync("od.file.save", file);
        Assert.True(saved.TryGetProperty("success", out var ok) && ok.GetBoolean(), saved.ToString());
        return await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
    }

    static string FindId(JsonElement tree, string name)
    {
        return Find(tree.GetProperty("root")) ?? throw new Xunit.Sdk.XunitException(name + " is not in the tree: " + tree);

        string? Find(JsonElement node) => node.GetProperty("Name").GetString() == name
            ? node.GetProperty("Id").GetString()
            : node.GetProperty("children").EnumerateArray().Select(Find).FirstOrDefault(id => id != null);
    }
}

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
