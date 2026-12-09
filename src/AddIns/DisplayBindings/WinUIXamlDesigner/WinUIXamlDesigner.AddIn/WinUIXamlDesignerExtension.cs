using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.WinUIXamlDesigner.HotReload;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Designers;
using XamlDialectKeys = ICSharpCode.SharpDevelop.LanguageServices.Xaml.XamlDialectKeys;

namespace ICSharpCode.WinUIXamlDesigner;

/// <summary>
/// The visual designer for WinUI 3 and Uno Platform XAML, as an in-process OpenDevelop.Extensibility extension: its design
/// view is drawn on the shared design canvas (the ICSharpCode.DesignerCanvas extension's assembly), so the view, its
/// options page and its Hot Reload adapter are host contributions.
/// </summary>
[Contribution]
public sealed class WinUIXamlDesignerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.WinUIXamlDesigner", new System.Version(1, 0), "LeXtudio", "WinUI and Uno XAML Designer",
			"Visual designer for WinUI 3 and Uno Platform XAML."),
		RequiresInProcessHosting = true,
	};

	/// <summary>The id of <see cref="WinUIXaml"/>, which is also its display binding's id.</summary>
	public const string DesignerId = "ICSharpCode.WinUIXamlDesigner.WinUIXaml";

	/// <summary>
	/// The Design tab of a WinUI or Uno .xaml file. WinUI, Uno and WPF markup share one default namespace, so there is no
	/// claim: the IDE's own project-based dialect detection decides, and the tab follows once a project evaluated after the
	/// file opened says WinUI or Uno. The hosts are declared per dialect: an Uno project's document runs on the Uno host
	/// with the project's runtime graph, a Microsoft WinUI project's on the Surface host. The view
	/// (<see cref="WinUIXamlDesignerViewContent"/>) is still this extension's: it chooses among those and the Microsoft
	/// WinUI host (by the Experimental Features option, the project's runtime and the Windows App SDK version), and draws
	/// visual states, themes and app resources the generic design view does not have.
	/// </summary>
	[Contribution]
	public static Designer WinUIXaml { get; } = new(DesignerId, "Design", ".xaml") {
		XamlDialects = new[] { XamlDialectKeys.WinUI, XamlDialectKeys.Uno },
		Host = DesignerHost.Bundled("SurfaceHost/WinUIXamlDesigner.SurfaceHost.Child.dll").WithPoolKey("winui-surface"),
		DialectHosts = new Dictionary<string, DesignerHost> {
			[XamlDialectKeys.Uno] = DesignerHost.ProjectRuntime("UnoHost/WinUIXamlDesigner.UnoHost.dll").WithPoolKey("winui-uno"),
		},
		View = typeof(WinUIXamlDesignerViewContent),
	};

	/// <summary>The designer's runtime choice (Experimental Features).</summary>
	[Contribution]
	public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(WinUIXamlDesignerOptions),
		"${res:Dialog.Options.IDEOptions.ExperimentalFeatures.PanelName}", OptionsCategory.General);

	/// <summary>
	/// Runtime Hot Reload for Windows App SDK (WinUI 3) applications. The agent and its native TAPs are deployed beside the
	/// extension under HotReload/winui/.
	/// </summary>
	[Contribution]
	public static HostContribution HotReload { get; } = HostContribution.HotReloadAdapter(typeof(WinUIApplicationHotReloadAdapter));
}

/// <summary>
/// Registers the WinUI design hosts and DevFlow actions, and the XAML language servers. Running at startup also loads the
/// assembly, so DevFlow finds the <c>od.winui-designer.*</c> actions.
/// </summary>
[Contribution]
public sealed class WinUIXamlDesignerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the WinUI and Uno XAML Designer") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => {
			new RegisterDevFlowActionsCommand().Run();
			new RegisterXamlLanguageServersCommand().Run();
		});
}
