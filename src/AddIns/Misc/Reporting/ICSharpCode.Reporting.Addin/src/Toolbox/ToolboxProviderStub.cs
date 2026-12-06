// The report designer's toolbox was built on the legacy SideBar/SideTab widgets (SharpDevelopSideBar,
// SharpDevelopSideTabItem), which the host no longer provides. ToolboxProvider.cs and SideTabItemDesigner.cs are kept
// in this folder as the reference for a replacement but are not compiled; until a new toolbox exists the designer
// opens without one.
namespace ICSharpCode.Reporting.Addin.Toolbox
{
	static class ToolboxProvider
	{
		public static void AddViewContent(object viewContent)
		{
		}

		public static object ReportingSideBar => null;
	}
}
