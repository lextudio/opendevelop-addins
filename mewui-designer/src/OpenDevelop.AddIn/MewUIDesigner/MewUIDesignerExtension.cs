#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.AddIn;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Designers;
using OpenDevelop.Extensibility.Documents;

namespace ICSharpCode.MewUIDesigner;

/// <summary>
/// The source-backed MXAML designer for Aprillz.MewUI applications, as an in-process OpenDevelop.Extensibility extension:
/// its design view is the generic contributed design view (the ICSharpCode.DesignerCanvas extension) over the
/// out-of-process MewUI design host, declared as a <see cref="Designer"/>.
/// </summary>
[Contribution]
public sealed class MewUIDesignerExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("ICSharpCode.MewUIDesigner", new System.Version(0, 1), "LeXtudio", "MewUI Designer",
			"Visual C# designer for Aprillz.MewUI applications."),
		RequiresInProcessHosting = true,
	};

	/// <summary>MXAML files, in the file dialogs; they are highlighted as XML (<see cref="MewUITextMateGrammars"/>).</summary>
	[Contribution]
	public static FileType Mxaml { get; } = new("ICSharpCode.MewUIDesigner.Mxaml", "MewUI XAML", ".mxaml");

	/// <summary>The id of <see cref="MewUI"/>, which is also its display binding's id.</summary>
	public const string DesignerId = "ICSharpCode.MewUIDesigner.MewUI";

	/// <summary>
	/// The Design tab of a MewUI window: the generic design view over the MewUI design host (Host/MewUIDesigner.Host.dll,
	/// or the build for this machine under Host/&lt;rid&gt;/), for .mxaml documents whose &lt;Window&gt; root names its
	/// class. The code behind (X.mxaml.cs) is the IDE-side provider's.
	/// </summary>
	[Contribution]
	public static Designer MewUI { get; } = new(DesignerId, "Design", ".mxaml") {
		Claim = DesignerClaim.XmlRoot("Window").WithAttribute("Class", "?*"),
		// All MewUI documents share one host process.
		Host = DesignerHost.Bundled("Host/MewUIDesigner.Host.dll").WithPoolKey("mewui"),
		CodeBehind = typeof(MewUICodeBehindProvider),
	};

	/// <summary>.mxaml highlighting, through the editor's TextMate grammars.</summary>
	[Contribution]
	public static HostContribution Grammars { get; } = HostContribution.ContractImplementation(typeof(ITextMateGrammarProvider), typeof(MewUITextMateGrammars));
}

/// <summary>MXAML is XML: it is highlighted with TextMate's XML grammar, registered by this extension so that removing it
/// removes .mxaml highlighting too.</summary>
public sealed class MewUITextMateGrammars : ITextMateGrammarProvider
{
	public IEnumerable<TextMateGrammarRegistration> Grammars { get; } = new[] {
		new TextMateGrammarRegistration("ICSharpCode.MewUIDesigner.Mxaml", null!, "xml", new[] { ".mxaml" }),
	};
}

/// <summary>
/// Nests X.mxaml.cs under X.mxaml in the project browser. Loading the assembly also lets DevFlow find the
/// <c>od.mewui-designer.*</c> actions.
/// </summary>
[Contribution]
public sealed class MewUIDesignerStartupCommand : Command
{
	public override CommandConfiguration CommandConfiguration => new("Load the MewUI Designer") {
		RunAtStartup = true,
	};

	public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		=> SD.MainThread.InvokeAsync(() => {
			new RegisterMewUIProjectFileNestingCommand().Run();
		});
}
