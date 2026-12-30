using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer.Surface;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Workbench;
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
	/// extension cleanly removes .ui highlighting too. Completion comes from the extension's own in-process language service
	/// (<see cref="GtkUiLanguageService"/>, GIR-driven: there is no dedicated GtkBuilder language server; generic XML servers
	/// only know the RELAX NG grammar). It is asked through the editor's language server client, and these triggers are XML's:
	/// '&lt;' starts an element name, '=' and quotes an attribute value, and a space inside a tag the next attribute. The service
	/// returns nothing where they mean something else, so a space in a label does not open a window.
	/// </summary>
	[Contribution]
	public static FileType GtkUi { get; } = new("ICSharpCode.GtkDesigner.GtkUi", "GtkBuilder UI", ".ui") {
		UsesLanguageServer = true,
		UsesLanguageServerOutline = false,
		CompletionTriggerCharacters = "<\"'= :.-0123456789",
	};

	/// <summary>The id of <see cref="Gtk4"/>, which is also its display binding's id.</summary>
	public const string DesignerId = "ICSharpCode.GtkDesigner.Gtk4";

	/// <summary>
	/// The Design tab of a GTK 4 .ui file: the generic design view over the GTK design host (Host/GtkDesigner.Host.dll),
	/// for documents <see cref="GtkUiClaim"/> takes; those that use libadwaita are <see cref="Adwaita"/>'s. GTK 3 .ui files and other XML with a .ui name are not claimed.
	/// The code behind (X.cs and the generated X.ui.cs, or a composite template's class) is the IDE-side provider's.
	/// </summary>
	[Contribution]
	public static Designer Gtk4 { get; } = new(DesignerId, "Design", ".ui") {
		ClaimTest = typeof(GtkUiClaim),
		// All GTK documents share one host process: GTK's main loop is process-wide.
		Host = DesignerHost.Bundled("Host/GtkDesigner.Host.dll").WithPoolKey("gtk4"),
		CodeBehind = typeof(GtkCodeBehindProvider),
		HostLauncher = typeof(GtkHostLauncher),
	};

	/// <summary>The id of <see cref="Adwaita"/>, which is also its display binding's id.</summary>
	public const string AdwaitaDesignerId = "ICSharpCode.GtkDesigner.Adwaita";

	/// <summary>
	/// The same designer for the documents that use libadwaita, in a second host process: libadwaita gives the whole
	/// process its style, so a plain GTK document in the same process would be drawn in the Adwaita look too.
	/// </summary>
	[Contribution]
	public static Designer Adwaita { get; } = new(AdwaitaDesignerId, "Design", ".ui") {
		ClaimTest = typeof(GtkAdwaitaClaim),
		Host = DesignerHost.Bundled("Host/GtkDesigner.Host.dll").WithPoolKey("gtk4-adwaita"),
		CodeBehind = typeof(GtkCodeBehindProvider),
		HostLauncher = typeof(GtkHostLauncher),
	};

	/// <summary>Whether a view is the design tab of one of the two designers.</summary>
	public static bool IsDesignView(IViewContent? view)
		=> view is ContributedDesignerViewContent { Descriptor.Id: DesignerId or AdwaitaDesignerId };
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

/// <summary>Takes the GTK 4 .ui files (<see cref="GtkUiVersion"/>) for <see cref="GtkDesignerExtension.Gtk4"/>.</summary>
public sealed class GtkUiClaim : DesignerClaimTest
{
	public override bool Matches(FileName fileName, string text)
		=> GtkUiVersion.IsGtk4(text) && !GtkUiVersion.UsesLibadwaita(text) && !HasDesignTab(fileName);

	/// <summary>The workbench asks again when a solution is opened. A file that began or ceased to use libadwaita since it
	/// was opened keeps the design tab it has, and gets no second one from the other designer.</summary>
	internal static bool HasDesignTab(FileName fileName)
		=> SD.Workbench?.ViewContentCollection.Any(view => GtkDesignerExtension.IsDesignView(view) && fileName.Equals(view.PrimaryFileName)) == true;
}

/// <summary>Takes the GTK 4 .ui files that use libadwaita for <see cref="GtkDesignerExtension.Adwaita"/>.</summary>
public sealed class GtkAdwaitaClaim : DesignerClaimTest
{
	public override bool Matches(FileName fileName, string text)
		=> GtkUiVersion.IsGtk4(text) && GtkUiVersion.UsesLibadwaita(text) && !GtkUiClaim.HasDesignTab(fileName);
}
