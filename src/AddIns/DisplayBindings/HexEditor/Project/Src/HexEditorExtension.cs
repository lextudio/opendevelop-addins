using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using HexEditor.View;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace HexEditor
{
	/// <summary>
	/// The hex editor, written against OpenDevelop.Extensibility: a document editor that opens any file, its options page,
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
		internal static CommandPlacement CopyMenu { get; } = CommandPlacement.Submenu(EditorContextMenu, "Copy", "${res:HexEditor.Copy}", order: 20);

		[Contribution]
		public static HostContribution Cut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, EditorContextMenu, order: 10);
		[Contribution]
		public static HostContribution Paste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, EditorContextMenu, order: 30);
		[Contribution]
		public static HostContribution Delete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, EditorContextMenu, order: 40);
		[Contribution]
		public static HostContribution SelectAll { get; } = HostContribution.RoutedCommandItem(typeof(HexEditorCommands), nameof(HexEditorCommands.SelectAll),
			"${res:XML.MainMenu.EditMenu.SelectAll}", EditorContextMenu, separatorBefore: true, order: 50);
	}

	/// <summary>The hex editor: offered in Open With for every file, and the default for none.</summary>
	[Contribution]
	public sealed class HexDocumentEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Hex editor", DocumentEditorConfiguration.AnyFile) {
			IsDefault = false,
			UsesStreams = true,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => new HexEditContainer(), cancellationToken);
	}

	/// <summary>Tools &gt; Options &gt; Tools &gt; Hex Editor.</summary>
	[Contribution]
	public sealed class HexEditorOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new("Hex Editor") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => new HexEditOptionsPanel(), panel => panel.SaveOptions(), cancellationToken);
	}

	/// <summary>The routed commands the editor's context menu names, found in the add-in's own assembly.</summary>
	public static class HexEditorCommands
	{
		public static RoutedUICommand SelectAll => ApplicationCommands.SelectAll;
	}
}

namespace HexEditor.Commands
{
	// The IDE's file commands, which act on the active window, placed in the editor's context menu.

	[Contribution]
	public sealed class SaveFileCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Save}") {
			Placements = [HexEditorExtension.EditorContextMenu],
			Icon = "Icons.16x16.SaveIcon",
			SeparatorBefore = true,
			Order = 60,
			Shortcut = new CommandShortcut(ModifierKey.Control, "S"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new ICSharpCode.SharpDevelop.Commands.SaveFile().Run());
	}

	[Contribution]
	public sealed class SaveFileAsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.SaveAs}") {
			Placements = [HexEditorExtension.EditorContextMenu],
			Order = 70,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new ICSharpCode.SharpDevelop.Commands.SaveFileAs().Run());
	}

	[Contribution]
	public sealed class CloseFileCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("${res:XML.MainMenu.FileMenu.Close}") {
			Placements = [HexEditorExtension.EditorContextMenu],
			SeparatorBefore = true,
			Order = 80,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new ICSharpCode.SharpDevelop.Commands.CloseFile().Run());
	}
}
