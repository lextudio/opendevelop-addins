using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Designers;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// The source-backed GtkBuilder designer for GTK 4, as an in-process OpenDevelop.Extensibility extension: its design view
/// is the generic contributed design view (the ICSharpCode.DesignerCanvas extension) over the out-of-process GTK design
/// host, declared as a <see cref="Designer"/>; the completion binding is a host contribution.
/// </summary>
[Contribution]
public sealed class GtkDesignerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.GtkDesigner", new System.Version(1, 0), "LeXtudio", "GTK 4 Designer",
			"Source-backed GtkBuilder designer for GTK 4."),
		RequiresInProcessHosting = true,
	};

	/// <summary>
	/// GtkBuilder .ui files are plain XML; this reuses the standard XML grammar under a dedicated name so uninstalling the
	/// extension cleanly removes .ui highlighting too.
	/// </summary>
	[Contribution]
	public static FileType GtkUi { get; } = new("ICSharpCode.GtkDesigner.GtkUi", "GtkBuilder UI", ".ui") {
	};

	/// <summary>The id of <see cref="Gtk4"/>, which is also its display binding's id.</summary>
	public const string DesignerId = "ICSharpCode.GtkDesigner.Gtk4";

	/// <summary>
	/// The Design tab of a GTK 4 .ui file: the generic design view over the GTK design host (Host/GtkDesigner.Host.dll),
	/// for documents whose &lt;interface&gt; requires gtk 4. GTK 3 .ui files and other XML with a .ui name are not claimed.
	/// The code behind (X.cs and the generated X.ui.cs, or a composite template's class) is the IDE-side provider's.
	/// </summary>
	[Contribution]
	public static Designer Gtk4 { get; } = new(DesignerId, "Design", ".ui") {
		Claim = DesignerClaim.XmlRoot("interface").WithChild("requires", ("lib", "gtk"), ("version", "4*")),
		// All GTK documents share one host process: GTK's main loop is process-wide.
		Host = DesignerHost.Bundled("Host/GtkDesigner.Host.dll").WithPoolKey("gtk4"),
		CodeBehind = typeof(GtkCodeBehindProvider),
		HostLauncher = typeof(GtkHostLauncher),
	};

	/// <summary>
	/// GtkBuilder completion comes from the extension's own in-process language service (GIR-driven: there is no dedicated
	/// GtkBuilder language server; generic XML servers only know the RELAX NG grammar).
	/// </summary>
	[Contribution]
	public static HostContribution Completion { get; } = HostContribution.CodeCompletionBinding(typeof(GtkUiCodeCompletionBinding), ".ui");
}

/// <summary>
/// Nests .ui files under their code, registers .ui files with the translation workflow and registers the GtkBuilder
/// language service. Loading the assembly also lets DevFlow find the <c>od.gtk-designer.*</c> actions.
/// </summary>
[Contribution]
public sealed class GtkDesignerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the GTK 4 Designer") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => {
			new RegisterGtkProjectFileNestingCommand().Run();
			new RegisterGtkTranslationSourceCommand().Run();
			new RegisterGtkBuilderLanguageServiceCommand().Run();
		});
}
