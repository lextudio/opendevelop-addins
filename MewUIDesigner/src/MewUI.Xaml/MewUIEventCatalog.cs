#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace LeXtudio.MewUI.Xaml;

/// <summary>
/// The events an MXAML attribute can bind on each control, with the parameter list of a handler for them, as Aprillz.MewUI
/// 0.23.0 declares them (a unit test compares both with the runtime). The designer add-in compiles this file too: the host
/// offers and writes the events, and the add-in creates the handler method.
/// </summary>
public static class MewUIEventCatalog
{
	/// <summary>Of every UIElement, so of every catalogued type but TabItem. The argument types are spelled out in full,
	/// since a code-behind file need not have MewUI's using directive.</summary>
	static readonly (string Name, string Parameters)[] shared = {
		("GotFocus", ""), ("LostFocus", ""),
		("MouseEnter", "Aprillz.MewUI.MouseEventArgs e"), ("MouseLeave", "Aprillz.MewUI.MouseEventArgs e"),
		("MouseDown", "Aprillz.MewUI.MouseEventArgs e"), ("MouseUp", "Aprillz.MewUI.MouseEventArgs e"),
		("MouseMove", "Aprillz.MewUI.MouseEventArgs e"), ("MouseDoubleClick", "Aprillz.MewUI.MouseEventArgs e"),
		("MouseWheel", "Aprillz.MewUI.MouseWheelEventArgs e"),
		("KeyDown", "Aprillz.MewUI.KeyEventArgs e"), ("KeyUp", "Aprillz.MewUI.KeyEventArgs e"),
		("SizeChanged", "Aprillz.MewUI.SizeChangedEventArgs e"),
	};

	static readonly Dictionary<string, (string Name, string Parameters)[]> own = new(StringComparer.Ordinal)
	{
		["Window"] = new[] { ("Loaded", ""), ("Closing", "Aprillz.MewUI.ClosingEventArgs e"), ("Closed", ""), ("Activated", ""), ("Deactivated", "") },
		["Button"] = new[] { ("Click", "") },
		["CheckBox"] = new[] { ("CheckedChanged", "bool? isChecked") },
		["RadioButton"] = new[] { ("CheckedChanged", "bool isChecked") },
		["TextBox"] = new[] { ("TextChanged", "string text") },
		["Slider"] = new[] { ("ValueChanged", "double value") },
		["ProgressBar"] = new[] { ("ValueChanged", "double value") },
		["ProgressRing"] = new[] { ("ValueChanged", "double value") },
		["NumericUpDown"] = new[] { ("ValueChanged", "double value") },
		["PasswordBox"] = new[] { ("PasswordChanged", "") },
		["MultiLineTextBox"] = new[] { ("TextChanged", "string text") },
		["ToggleSwitch"] = new[] { ("CheckedChanged", "bool isChecked") },
		["Expander"] = new[] { ("ExpandedChanged", "bool isExpanded") },
		["DatePicker"] = new[] { ("SelectedDateChanged", "System.DateTime? selectedDate") },
		["Calendar"] = new[] { ("SelectedDateChanged", "System.DateTime? selectedDate") },
		["ComboBox"] = new[] { ("SelectionChanged", "object? selectedItem") },
		["ListBox"] = new[] { ("SelectionChanged", "object? selectedItem") },
		["TabControl"] = new[] { ("SelectionChanged", "object? selectedItem") },
		["ScrollViewer"] = new[] { ("ScrollChanged", "") },
	};

	/// <summary>The control's events, its own before those every control has.</summary>
	public static IEnumerable<(string Name, string Parameters)> EventsOf(string type)
		=> (own.TryGetValue(type, out var events) ? events : Array.Empty<(string, string)>()).Concat(type == "TabItem" ? Array.Empty<(string, string)>() : shared);

	/// <summary>The parameter list of a handler for the event, empty for none, or null when the control has no such event.</summary>
	public static string? ParameterList(string type, string eventName)
		=> EventsOf(type).Where(e => e.Name == eventName).Select(e => e.Parameters).FirstOrDefault();

	/// <summary>Whether some control has an event of this name: all that is known about a control outside the catalogue.</summary>
	public static bool IsAnyEvent(string eventName) => own.Values.SelectMany(events => events).Concat(shared).Any(e => e.Name == eventName);
}
