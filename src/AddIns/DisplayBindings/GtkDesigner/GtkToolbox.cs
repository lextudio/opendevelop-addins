// The GTK 4 designer's toolbox, shared by the IDE-side view and the design host, which offers it per document
// (DesignerSessionState.Toolbox): Libadwaita widgets only for a document that requires libadwaita.

using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.GtkDesigner
{
	static class GtkToolbox
	{
		public static readonly string[] ToolNames = { "GtkBox", "GtkGrid", "GtkCenterBox", "GtkPaned", "GtkScrolledWindow", "GtkLabel", "GtkButton", "GtkEntry", "GtkPasswordEntry", "GtkCheckButton", "GtkSwitch", "GtkSpinButton", "GtkDropDown", "GtkListBox", "GtkListView", "GtkGridView", "GtkColumnView", "GtkColumnViewColumn", "GtkImage", "GtkPicture", "GtkProgressBar", "GtkSeparator" };

		/// <summary>Libadwaita widgets, offered only for a document that declares &lt;requires lib="libadwaita"&gt;.</summary>
		public static readonly string[] AdwToolNames = { "AdwHeaderBar", "AdwToolbarView", "AdwStatusPage", "AdwClamp", "AdwPreferencesPage", "AdwPreferencesGroup", "AdwPreferencesWindow", "AdwNavigationView", "AdwNavigationPage", "AdwNavigationSplitView", "AdwTabView", "AdwTabBar", "AdwActionRow", "AdwEntryRow", "AdwSwitchRow", "AdwButtonContent", "AdwAvatar", "AdwBanner", "AdwSpinner" };

		public const string GtkGroup = "GTK 4";
		public const string AdwGroup = "Libadwaita";

		public static bool RequiresAdw(string text) => Regex.IsMatch(text ?? "", @"<requires\s+lib\s*=\s*""libadwaita""");

		public static bool IsToolName(string? name, bool requiresAdw)
			=> name != null && (ToolNames.Contains(name, StringComparer.Ordinal) || requiresAdw && AdwToolNames.Contains(name, StringComparer.Ordinal));

		/// <summary>The bare widget name a row shows: "GtkButton" and "AdwActionRow" carry namespace prefixes.</summary>
		public static string DisplayName(string typeName)
			=> typeName.Length > 3 && (typeName.StartsWith("Gtk", StringComparison.Ordinal) || typeName.StartsWith("Adw", StringComparison.Ordinal)) && char.IsUpper(typeName[3])
				? typeName.Substring(3) : typeName;
	}
}
