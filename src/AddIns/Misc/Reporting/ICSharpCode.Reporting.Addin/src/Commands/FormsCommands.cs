/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 21.05.2014
 * Time: 20:35
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Reporting.Addin.Views;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.Reporting.Addin.Commands
{
	/// <summary>Shows the source code behind the active report designer.</summary>
	[Contribution]
	public sealed class ViewCode : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:SharpDevelop.FormsDesigner.ContextMenus.ViewCodeCommand}") {
			Placements = [ReportingExtension.SelectionMenu],
			Icon = "Icons.16x16.FormsDesigner.ViewCode",
			Order = 10,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => (SD.Workbench?.ActiveViewContent as DesignerView)?.ShowSourceCode());
	}
}
