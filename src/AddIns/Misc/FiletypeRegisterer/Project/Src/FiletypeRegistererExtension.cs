using System;
using OpenDevelop.Extensibility;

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
				"Registers files in the Windows Explorer for #Develop"),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(RegisterFiletypesPanel),
			"${res:ICSharpCode.SharpDevelop.Gui.Dialogs.OptionPanels.RegisterFiletypesPanel.PanelName}", OptionsCategory.General);
	}
}
