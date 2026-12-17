using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.FiletypeRegisterer
{
	/// <summary>
	/// The file type registerer, written against OpenDevelop.Extensibility: an options page that associates the IDE's
	/// file types (<see cref="FiletypeAssociations"/>) with it in the Windows Explorer.
	/// </summary>
	[Contribution]
	public sealed class FiletypeRegistererExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.FiletypeRegisterer", new Version(1, 0), "Georg Brandl", "Filetype Registerer",
				"Registers files in the Windows Explorer for #Develop") {
				// It writes Windows Explorer associations to the registry, so it is refused elsewhere (as CppBinding is);
				// on macOS its options page only failed with a null reference.
				InstallationTargetOperatingSystems = OperatingSystems.Windows,
			},
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>Tools &gt; Options &gt; General &gt; Register File Types.</summary>
	[Contribution]
	public sealed class RegisterFiletypesOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("${res:ICSharpCode.SharpDevelop.Gui.Dialogs.OptionPanels.RegisterFiletypesPanel.PanelName}") {
			ParentCategory = KnownSettingCategories.General,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => new RegisterFiletypesPanel(), panel => panel.SaveOptions(), cancellationToken);
	}
}
