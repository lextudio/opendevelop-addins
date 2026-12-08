using System;
using System.Windows.Input;
using HexEditor.Commands;
using HexEditor.View;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace HexEditor
{
	/// <summary>
	/// The hex editor, written against OpenDevelop.Extensibility: a display binding that opens any file, its options page,
	/// and the right-click menu of its editor control.
	/// </summary>
	[Contribution]
	public sealed class HexEditorExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("SiegfriedPammer.HexEditor", new Version(1, 0), "Siegfried Pammer", "HexEditor",
				"Hexadecimal Editor DisplayBinding"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The editor control's context menu, which <see cref="HexEditContainer"/> shows.</summary>
		internal static CommandPlacement EditorContextMenu { get; } = CommandPlacement.ContextMenu("HexEditor.Editor");
		static CommandPlacement CopyMenu { get; } = CommandPlacement.Submenu(EditorContextMenu, "Copy", "${res:HexEditor.Copy}", order: 20);

		// Not inserted before the text editor: HexEditDisplayBinding accepts every file but never prefers one, so the IDE
		// asks it after the bindings declared before it.
		[Contribution]
		public static HostContribution DisplayBinding { get; } = HostContribution.DisplayBinding(typeof(HexEditDisplayBinding), ".", secondary: false,
			title: "Hex editor", id: "HexEditor");

		[Contribution]
		public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(HexEditOptionsPanel), "Hex Editor", OptionsCategory.Tools);

		[Contribution]
		public static HostContribution Cut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, EditorContextMenu, order: 10);
		[Contribution]
		public static HostContribution CopyAsBinary { get; } = HostContribution.MenuCommand(typeof(CopyAsBinary), "${res:HexEditor.CopyAsBinary}", CopyMenu, order: 10);
		[Contribution]
		public static HostContribution CopyAsHexString { get; } = HostContribution.MenuCommand(typeof(CopyAsHexString), "${res:HexEditor.CopyAsHexString}", CopyMenu, order: 20);
		[Contribution]
		public static HostContribution Paste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, EditorContextMenu, order: 30);
		[Contribution]
		public static HostContribution Delete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, EditorContextMenu, order: 40);
		[Contribution]
		public static HostContribution SelectAll { get; } = HostContribution.RoutedCommandItem(typeof(HexEditorCommands), nameof(HexEditorCommands.SelectAll),
			"${res:XML.MainMenu.EditMenu.SelectAll}", EditorContextMenu, separatorBefore: true, order: 50);
		[Contribution]
		public static HostContribution Save { get; } = HostContribution.MenuCommand(typeof(SaveFileCommand), "${res:XML.MainMenu.FileMenu.Save}", EditorContextMenu,
			icon: "Icons.16x16.SaveIcon", separatorBefore: true, order: 60, shortcut: new CommandShortcut(ModifierKey.Control, "S"));
		[Contribution]
		public static HostContribution SaveAs { get; } = HostContribution.MenuCommand(typeof(SaveFileAsCommand), "${res:XML.MainMenu.FileMenu.SaveAs}", EditorContextMenu, order: 70);
		[Contribution]
		public static HostContribution Close { get; } = HostContribution.MenuCommand(typeof(CloseFileCommand), "${res:XML.MainMenu.FileMenu.Close}", EditorContextMenu,
			separatorBefore: true, order: 80);
	}

	/// <summary>The routed commands the editor's context menu names, found in the add-in's own assembly.</summary>
	public static class HexEditorCommands
	{
		public static RoutedUICommand SelectAll => ApplicationCommands.SelectAll;
	}
}

namespace HexEditor.Commands
{
	// The IDE's file commands, in this assembly so the context menu can place them.
	public sealed class SaveFileCommand : ICSharpCode.SharpDevelop.Commands.SaveFile { }
	public sealed class SaveFileAsCommand : ICSharpCode.SharpDevelop.Commands.SaveFileAs { }
	public sealed class CloseFileCommand : ICSharpCode.SharpDevelop.Commands.CloseFile { }
}
