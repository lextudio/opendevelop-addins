using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.Reporting.Addin.Dialogs
{
	/// <summary>
	/// The box of a text property in the Properties pad, with a button that opens a dialog for it. The pad takes only editors of its
	/// property grid, no UITypeEditor.
	/// </summary>
	public abstract class DialogButtonEditor:ITypeEditor
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			return WithButton(propertyItem, new TextBoxEditor().ResolveEditor(propertyItem), !propertyItem.IsReadOnly, _ => {
				var before = propertyItem.Value as string ?? String.Empty;
				var after = EditValue(propertyItem, before);
				// As if it was typed, so Undo and saving are the same. The dialog may write line ends in another way.
				if (after.ReplaceLineEndings() != before.ReplaceLineEndings())
					propertyItem.Value = after;
			});
		}


		internal static FrameworkElement WithButton(PropertyItem propertyItem, FrameworkElement box, bool enabled, Action<Button> open)
		{
			var button = new Button { Content = "…", MinWidth = 22, Padding = new Thickness(3, 0, 3, 0), IsEnabled = enabled };
			AutomationProperties.SetName(button, propertyItem.DisplayName + "…");
			button.Click += delegate { open(button); };
			DockPanel.SetDock(button, Dock.Right);
			return new DockPanel { Children = { button, box } };
		}


		/// <summary>Shows the dialog and returns the new value, or the old one after Cancel.</summary>
		protected abstract string EditValue(PropertyItem propertyItem, string value);
	}
}
