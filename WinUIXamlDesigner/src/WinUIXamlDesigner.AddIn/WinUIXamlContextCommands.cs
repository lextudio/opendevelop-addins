using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.SharpDevelop.Designer.Presentation;

namespace ICSharpCode.WinUIXamlDesigner;

/// <summary>The WinUI/Uno design surface's context menu and the pure parts of its command mapping, kept apart from the
/// view so a test can check that every menu entry is handled.</summary>
public static class WinUIXamlContextCommands
{
	/// <summary>Commands the view handles by name (everything else is a wrap, an alignment or a grid unit).</summary>
	public static readonly IReadOnlyList<string> NamedCommands = new[] {
		"cut", "copy", "paste", "duplicate", "delete", "bring-to-front", "bring-forward", "send-backward", "send-to-back",
		"unwrap", "create-empty-style", "create-based-on-style"
	};

	public static readonly (string Header, string Command)[] Menu = DesignerStandardCommands.EditMenu(pasteHere: false).Append(("-", ""))
		.Concat(new[] {
			("Bring to Front", "bring-to-front"), ("Bring Forward", "bring-forward"), ("Send Backward", "send-backward"), ("Send to Back", "send-to-back"), ("-", ""),
			("Wrap in Grid", "wrap-grid"), ("Wrap in StackPanel", "wrap-stackpanel"), ("Wrap in Canvas", "wrap-canvas"), ("Wrap in Viewbox", "wrap-viewbox"), ("Unwrap", "unwrap"), ("-", ""),
			("Edit Style/Create Empty", "create-empty-style"), ("Edit Style/Create Based On Current", "create-based-on-style"), ("-", "") })
		.Concat(DesignerStandardCommands.AlignmentMenu).Append(("-", ""))
		.Concat(DesignerStandardCommands.GridUnitMenu).ToArray();

	/// <summary>The Document Outline's menu: the surface menu without the grid units, which act on the track under the
	/// pointer. Paste is spelled out as the target is the row, not the selection.</summary>
	public static readonly (string Header, string Command)[] OutlineMenu = Menu
		.Where(entry => DesignerStandardCommands.GridUnit(entry.Command) == null)
		.Select(entry => entry.Command == "paste" ? ("Paste Into", "paste") : entry)
		.Reverse().SkipWhile(entry => entry.Item1 == "-").Reverse().ToArray();

	/// <summary>A menu with its texts in the user's language. The words that all designers have are translated by the IDE; the commands
	/// and the slashes that make the submenus stay.</summary>
	public static IReadOnlyList<(string Header, string Command)> Localized(IEnumerable<(string Header, string Command)> menu)
		=> menu.Select(entry => (LocalizedHeader(entry.Header, entry.Command), entry.Command)).ToArray();

	static string LocalizedHeader(string header, string command)
		=> header == "Paste Into" ? WinUIText.Get("Menu.PasteInto", "Paste Into")
			: WrapContainer(command) is { } container ? string.Format(WinUIText.Get("Menu.WrapIn", "Wrap in {0}"), container)
			: string.Join('/', header.Split('/').Select(DesignerText.Menu));

	static readonly string[] WrapContainers = { "Grid", "StackPanel", "Canvas", "Viewbox" };

	/// <summary>The container type a "wrap-*" command wraps in, or null.</summary>
	public static string WrapContainer(string command) => DesignerStandardCommands.WrapContainer(command, WrapContainers);

	/// <summary>The property and value of a "set:HorizontalAlignment:Left" command, or null when the command is not an
	/// alignment the designer offers.</summary>
	public static (string Property, string Value)? Alignment(string command) => DesignerStandardCommands.Alignment(command);

	/// <summary>Whether the view has a handler for <paramref name="command"/>.</summary>
	public static bool IsHandled(string command)
		=> NamedCommands.Contains(command) || WrapContainer(command) != null || Alignment(command) != null
			|| command.StartsWith("grid-row-", StringComparison.Ordinal) || command.StartsWith("grid-column-", StringComparison.Ordinal);
}
