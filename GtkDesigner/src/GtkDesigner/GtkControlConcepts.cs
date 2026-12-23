// GTK's control types mapped onto OpenDevelop's shared control concepts. Shared by the IDE-side mapper
// (GtkControlMapper) and the design host, which reports them in its handshake (DesignerCapabilities.ControlConcepts)
// so a designer view with no GTK code still shows GTK rows with the shared glyphs and categories.
//
// The mappings live with the GTK designer rather than in DesignerToolboxCatalog because they change with GTK, not
// with OpenDevelop: a GTK 4 upgrade that renames a class is a one-line fix here.

using System;
using System.Collections.Generic;

namespace ICSharpCode.GtkDesigner
{
	/// <summary>GtkWidget class names (stripped of their "Gtk"/"Adw" prefix) to the shared concepts.</summary>
	static class GtkControlConcepts
	{
		public static readonly IReadOnlyDictionary<string, string> All = new Dictionary<string, string>(StringComparer.Ordinal) {
			// Containers. GTK's Box is the StackPanel analogue; CenterBox centers one child.
			{ "Box", "Stack" },
			{ "Grid", "Grid" },
			{ "HBox", "Stack" },
			{ "VBox", "Stack" },
			{ "CenterBox", "Stack" },
			{ "Paned", "Dock" },
			{ "HPaned", "Dock" },
			{ "VPaned", "Dock" },
			{ "ScrolledWindow", "Scroll" },
			{ "Overlay", "Container" },
			{ "Revealer", "Expander" },
			{ "Expander", "Expander" },
			{ "Notebook", "Tab" },
			{ "Stack", "Stack" },
			{ "StackSwitcher", "Tab" },
			{ "StackSidebar", "Tab" },
			{ "Frame", "Border" },
			{ "AspectFrame", "Border" },
			{ "FlowBox", "Stack" },
			{ "ActionBar", "Container" },
			{ "SearchBar", "Container" },
			{ "ViewPort", "Canvas" },

			// Text. GtkEntry is the TextBox, which is exactly the case the shared concept exists for.
			{ "Label", "Label" },
			{ "Inscription", "Label" },
			{ "Entry", "Text Input" },
			{ "SearchEntry", "Text Input" },
			{ "EditableLabel", "Text Input" },
			{ "Text", "Multiline Text" },
			{ "TextView", "Multiline Text" },
			{ "PasswordEntry", "Password" },

			// Inputs. GtkSwitch is a toggle, GtkDropDown is the ComboBox, GtkSpinButton the NumericUpDown.
			{ "Button", "Button" },
			{ "CheckButton", "Check Box" },
			{ "RadioButton", "Radio Button" },
			{ "LinkButton", "Link" },
			{ "ColorDialogButton", "Expander Input" },
			{ "FontDialogButton", "Expander Input" },
			{ "Switch", "Toggle Button" },
			{ "ToggleButton", "Toggle Button" },
			{ "MenuButton", "Drop-down Button" },
			{ "DropDown", "Combo Box" },
			{ "ComboBoxText", "Combo Box" },
			{ "SpinButton", "Numeric" },
			{ "Scale", "Slider" },
			{ "Calendar", "Calendar" },
			{ "ProgressBar", "Progress" },
			{ "LevelBar", "Progress" },
			{ "ListBox", "List Box" },
			{ "ListView", "List View" },
			{ "TreeView", "Tree View" },
			{ "ColumnView", "List View" },
			{ "GridView", "Data Grid" },
			{ "ColorButton", "Expander Input" },
			{ "FontButton", "Expander Input" },

			// Media.
			{ "Image", "Image" },
			{ "Picture", "Image" },
			{ "DrawingArea", "Canvas" },

			// Menus.
			{ "Menu", "Menu Bar" },
			{ "MenuBar", "Menu Bar" },
			{ "MenuItem", "Menu Item" },
			{ "SeparatorMenuItem", "Menu Item" },
			{ "Statusbar", "Status Bar" },
			{ "Separator", "Border" },

			// Windows.
			{ "Window", "Window" },
			{ "ApplicationWindow", "Window" },
			{ "Dialog", "Dialog" },
			{ "MessageDialog", "Dialog" },
			{ "AboutDialog", "Dialog" },

			// Libadwaita widgets, whose GIR names carry the same namespace prefix ("AdwHeaderBar").
			// They are GTK's own controls wearing a different library's name, so they resolve through
			// the same shared concepts.
			{ "HeaderBar", "Container" },
			{ "StatusPage", "Label" },
			{ "Clamp", "Container" },
			{ "PreferencesPage", "Tab" },
			{ "PreferencesGroup", "Expander" },
			{ "PreferencesDialog", "Dialog" },
			{ "ActionRow", "Button" },
			{ "EntryRow", "Text Input" },
			{ "SwitchRow", "Toggle Button" },
			{ "ButtonRow", "Button" },
			{ "ButtonContent", "Button" },
			{ "ComboRow", "Combo Box" },
			{ "SpinRow", "Numeric" },
			{ "ExpanderRow", "Expander" },
			{ "Avatar", "Image" },
			{ "Banner", "Label" },
			{ "Spinner", "Progress" },
			{ "ToolbarView", "Container" },
			{ "StatusBar", "Status Bar" },
			{ "OverlaySplitButton", "Split Button" },
			{ "ViewStack", "Tab" },
			{ "ViewSwitcher", "Tab" },
			{ "ViewSwitcherBar", "Tab" },
			{ "WindowTitle", "Label" },
		};
	}
}
