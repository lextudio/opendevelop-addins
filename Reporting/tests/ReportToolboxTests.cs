using System.ComponentModel.Design;
using System.Windows.Forms;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Services;
using ICSharpCode.Reporting.Addin.Toolbox;
using Xunit;
using static ICSharpCode.Reporting.Addin.Tests.ReportDesignerUndoTests;

namespace ICSharpCode.Reporting.Addin.Tests;

/// <summary>The report items of the Toolbox pad.</summary>
public sealed class ReportToolboxTests
{
    [Fact]
    public void EveryItem_IsRecognizedInADrag_AndCreatesItsReportItem() => OnSurface((surface, undo) =>
    {
        var host = (IDesignerHost)surface.GetService(typeof(IDesignerHost));
        var service = new ToolboxService();
        Assert.Equal(8, ToolboxProvider.Items.Count);
        foreach (var (item, _) in ToolboxProvider.Items)
        {
            var data = new DataObject();
            Assert.False(service.IsToolboxItem(data, host));
            data.SetData(ToolboxProvider.DragFormat, ToolboxProvider.StartDrag(item));
            Assert.True(service.IsToolboxItem(data, host));
            Assert.Same(item, service.DeserializeToolboxItem(data, host));
            var created = Assert.IsAssignableFrom<AbstractItem>(Assert.Single(item.CreateComponents(host)!));
            Assert.Equal(item.TypeName, created.GetType().FullName);
            Assert.NotNull(created.Site);
        }
    });
}
