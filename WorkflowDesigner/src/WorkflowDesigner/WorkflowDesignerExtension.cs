#nullable enable
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Designers;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.WorkflowDesigner;

/// <summary>
/// The CoreWF workflow designer, as an in-process OpenDevelop.Extensibility extension. The design tab is declared as a
/// <see cref="Designer"/>: the IDE decides from the declaration which .xaml files it opens (a root <c>Activity</c> in the
/// WF activities namespace) and routes the "Workflow" XAML dialect to it alone, so the WPF designer never claims an
/// activity file. The tab itself is this extension's own view (<see cref="WorkflowDesignerViewContent"/>): the activity
/// graph, flowchart connectors, breadcrumbs, run and debug are drawn and driven here, over the out-of-process
/// CoreWF design host, until the generic design view can draw them.
/// </summary>
[Contribution]
public sealed class WorkflowDesignerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.WorkflowDesigner", new System.Version(0, 1, 0), "LeXtudio", "Workflow Designer",
			"Visual designer for CoreWF workflows (.xaml activities)."),
		RequiresInProcessHosting = true,
	};

	/// <summary>The WF activities namespace an activity document's root is in.</summary>
	public const string ActivitiesNamespace = "http://schemas.microsoft.com/netfx/2009/xaml/activities";

	/// <summary>The XAML dialect of activity documents.</summary>
	public const string Dialect = "Workflow";

	/// <summary>The id of <see cref="Workflow"/>, which is also its display binding's id.</summary>
	public const string DesignerId = "ICSharpCode.WorkflowDesigner.Workflow";

	/// <summary>The Design tab of a CoreWF activity: .xaml documents whose root is an <c>Activity</c> in the activities
	/// namespace. The host is the CoreWF design host this extension ships (Host/WorkflowDesigner.Host.dll), shared by
	/// every open workflow.</summary>
	[Contribution]
	public static Designer Workflow { get; } = new(DesignerId, "Design", ".xaml") {
		Claim = DesignerClaim.XmlRoot("Activity").InNamespace(ActivitiesNamespace),
		XamlDialects = new[] { Dialect },
		Host = DesignerHost.Bundled("Host/WorkflowDesigner.Host.dll").WithPoolKey("workflow"),
		View = typeof(WorkflowDesignerViewContent),
	};

	/// <summary>The <c>dotnet new</c> templates: a console program that runs a workflow (C# and VB), and a workflow file.</summary>
	[Contribution]
	public static Templates WorkflowTemplates { get; } = new("ICSharpCode.WorkflowDesigner", "Templates");
}

/// <summary>Loads this extension's assembly at startup, so DevFlow's one-time action discovery finds its
/// <c>od.workflow-designer.*</c> actions before any workflow is opened.</summary>
[Contribution]
public sealed class WorkflowDesignerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the workflow designer") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken) => Task.CompletedTask;
}
