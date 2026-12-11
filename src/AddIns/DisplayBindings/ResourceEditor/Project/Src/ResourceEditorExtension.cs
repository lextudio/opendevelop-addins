using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;
using ResourceEditor.Commands;

namespace ResourceEditor
{
	/// <summary>
	/// The resource editor, written against OpenDevelop.Extensibility: a document editor for .resx and .resources files,
	/// their file type, and the right-click menu of the resource list.
	/// </summary>
	[Contribution]
	public sealed class ResourceEditorExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.ResourceEditor", new Version(1, 0), "Mike Krueger", "Resource Editor",
				"A display binding for *.resources and *.resx files."),
			RequiresInProcessHosting = true,
		};

		/// <summary>The resource list's context menu, which <see cref="Views.ResourceEditorView"/> shows.</summary>
		internal static CommandPlacement ResourceListContextMenu { get; } = CommandPlacement.ContextMenu("ResourceEditor.ResourceList");

		[Contribution]
		public static FileType Resources { get; } = new("ResourceEditor.Resources", "${res:SharpDevelop.FileFilter.ResourceFiles}", ".resx", ".resources");

		// The editor's own commands (Add String Entry ... Edit Comment, orders 10-70) are [Contribution] Commands in
		// Commands/; the IDE's clipboard and selection commands follow them.
		[Contribution]
		public static HostContribution Delete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, ResourceListContextMenu, order: 80);
		[Contribution]
		public static HostContribution Cut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, ResourceListContextMenu, separatorBefore: true, order: 90);
		[Contribution]
		public static HostContribution Copy { get; } = HostContribution.HostCommandItem(HostCommand.Copy, ResourceListContextMenu, order: 100);
		[Contribution]
		public static HostContribution Paste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, ResourceListContextMenu, order: 110);
		[Contribution]
		public static HostContribution SelectAll { get; } = HostContribution.RoutedCommandItem(typeof(ResourceEditorCommands), nameof(ResourceEditorCommands.SelectAll),
			"${res:XML.MainMenu.EditMenu.SelectAll}", ResourceListContextMenu, separatorBefore: true, order: 120);
	}

	/// <summary>The editor .resx and .resources files open in.</summary>
	[Contribution]
	public sealed class ResourceDocumentEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration
			=> new("${res:Gui.ProjectBrowser.OpenWith.Bindings.ResourceEditor}", ".resx", ".resources") { UsesStreams = true };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => new ResourceEditorControl(), cancellationToken);
	}

	/// <summary>The routed commands the resource list's context menu names, found in the add-in's own assembly.</summary>
	public static class ResourceEditorCommands
	{
		public static RoutedUICommand SelectAll => ApplicationCommands.SelectAll;
	}
}
