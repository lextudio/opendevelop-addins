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
}
public sealed class ResourceEditorTests() : AddInTestBase("ResourceEditor", "ResourceEditor.addin")
{
    [Fact]
    public async Task ResxFile_OpensInTheResourceEditor()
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
        try
        {
            var view = await OpenAsync(file);
            Assert.Equal(file, view.GetProperty("fileName").GetString());
            Assert.Contains("Resource", view.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        finally { File.Delete(file); }
    }
}
public sealed class SourceAnalysisTests() : AddInTestBase("SourceAnalysis", "SourceAnalysis.addin");
public sealed class AddinScoutTests() : AddInTestBase("AddinScout", "AddinScout.addin");
public sealed class CppBindingTests() : AddInTestBase("CppBinding", "CppBinding.addin");
public sealed class FiletypeRegistererTests() : AddInTestBase("FiletypeRegisterer", "ICSharpCode.FiletypeRegisterer.addin");
public sealed class ReportingTests() : AddInTestBase("ICSharpCode.Reporting.Addin", "ICSharpCode.Reporting.addin");
public sealed class WorkflowDesignerTests() : AddInTestBase("WorkflowDesigner", "WorkflowDesigner.addin");

public sealed class MewUIDesignerTests() : AddInTestBase("MewUIDesigner", "MewUIDesigner.addin")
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

public sealed class MauiDesignerTests() : AddInTestBase("ICSharpCode.MauiDesigner.AddIn", "MauiDesigner.addin");

public sealed class StrideGameStudioTests() : AddInTestBase("ICSharpCode.StrideGameStudio", "ICSharpCode.StrideGameStudio.addin");
