// The GTK 4 designer's toolbox, shared by the IDE-side view and the design host, which offers it per document
// (DesignerSessionState.Toolbox): Libadwaita widgets only for a document that requires libadwaita.

using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.GtkDesigner
{
	static class GtkToolbox
	{
		/// <summary>GTK's widgets that a .ui file places in a window. Not here: windows and dialogs (a document of their own), a
		/// GtkPopover (a property of its button, not a child), and classes GTK deprecated.</summary>
		public static readonly string[] ToolNames = {
			"GtkBox", "GtkGrid", "GtkCenterBox", "GtkPaned", "GtkScrolledWindow", "GtkFrame", "GtkAspectFrame", "GtkExpander", "GtkRevealer", "GtkOverlay", "GtkFlowBox",
			"GtkNotebook", "GtkStack", "GtkStackSwitcher", "GtkStackSidebar", "GtkHeaderBar", "GtkActionBar", "GtkSearchBar",
			"GtkLabel", "GtkInscription", "GtkButton", "GtkToggleButton", "GtkLinkButton", "GtkMenuButton", "GtkColorDialogButton", "GtkFontDialogButton",
			"GtkEntry", "GtkPasswordEntry", "GtkSearchEntry", "GtkEditableLabel", "GtkTextView", "GtkCheckButton", "GtkSwitch", "GtkSpinButton", "GtkScale", "GtkDropDown", "GtkCalendar",
			"GtkListBox", "GtkListView", "GtkGridView", "GtkColumnView", "GtkColumnViewColumn",
			"GtkImage", "GtkPicture", "GtkDrawingArea", "GtkProgressBar", "GtkLevelBar", "GtkSpinner", "GtkSeparator"
		};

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
