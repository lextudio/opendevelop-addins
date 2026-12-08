using System;
using System.Windows.Input;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using ResourceEditor.Commands;

namespace ResourceEditor
{
	/// <summary>
	/// The resource editor, written against OpenDevelop.Extensibility: a display binding for .resx and .resources files,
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

		[Contribution]
		public static HostContribution DisplayBinding { get; } = HostContribution.DisplayBinding(typeof(ResourceEditorDisplayBinding), @"\.res(x|ources)$",
			secondary: false, title: "${res:Gui.ProjectBrowser.OpenWith.Bindings.ResourceEditor}", insertBefore: "Text", id: "ResourceEditor");

		static HostContribution Item(Type command, string label, int order, bool separatorBefore = false, CommandShortcut shortcut = null)
			=> HostContribution.MenuCommand(command, label, ResourceListContextMenu, separatorBefore: separatorBefore, order: order, shortcut: shortcut);

		[Contribution]
		public static HostContribution AddStringEntry { get; } = Item(typeof(AddStringEntryCommand),
			"${res:ResourceEditor.ResourceEdit.ContextMenu.AddStringEntry}", 10, shortcut: new CommandShortcut(ModifierKey.None, "Insert"));
		[Contribution]
		public static HostContribution AddBooleanEntry { get; } = Item(typeof(AddBooleanEntryCommand),
			"${res:ResourceEditor.ResourceEdit.ContextMenu.AddBooleanEntry}", 20);
		[Contribution]
		public static HostContribution AddFile { get; } = Item(typeof(AddNewFileCommand), "${res:ResourceEditor.ResourceEdit.ContextMenu.AddFiles}", 30);
		[Contribution]
		public static HostContribution SaveAs { get; } = Item(typeof(SaveEntryAsCommand), "${res:XML.MainMenu.FileMenu.SaveAs}", 40, separatorBefore: true);
		[Contribution]
		public static HostContribution Rename { get; } = Item(typeof(RenameEntryCommand),
			"${res:ResourceEditor.ResourceEdit.ContextMenu.Rename}", 50, shortcut: new CommandShortcut(ModifierKey.None, "F2"));
		[Contribution]
		public static HostContribution CopyResourceName { get; } = Item(typeof(CopyResourceNameCommand),
			"${res:ResourceEditor.ResourceEdit.ContextMenu.CopyResourceName}", 60);
		[Contribution]
		public static HostContribution EditComment { get; } = Item(typeof(EditCommentCommand), "${res:ResourceEditor.ResourceEdit.ContextMenu.EditComment}", 70);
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

	/// <summary>The routed commands the resource list's context menu names, found in the add-in's own assembly.</summary>
	public static class ResourceEditorCommands
	{
		public static RoutedUICommand SelectAll => ApplicationCommands.SelectAll;
	}
}
