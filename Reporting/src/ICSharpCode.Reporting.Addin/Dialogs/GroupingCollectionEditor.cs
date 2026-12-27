/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 29.05.2015
 * Time: 19:24
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ICSharpCode.Core;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.XML;
using Xceed.Wpf.Toolkit.PropertyGrid;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.Reporting.Addin.Dialogs
{
	/// <summary>The columns that make the groups of a report.</summary>
	public class GroupingCollectionEditor:ColumnCollectionEditor<GroupColumn>
	{
	}


	/// <summary>The columns that sort a report.</summary>
	public class SortingCollectionEditor:ColumnCollectionEditor<SortColumn>
	{
	}


	/// <summary>
	/// Shows the names of the columns in the Properties pad, with a button that opens the property grid's dialog for collections.
	/// </summary>
	public abstract class ColumnCollectionEditor<T>:ITypeEditor where T:Reporting.Items.SortColumn, new()
	{
		public FrameworkElement ResolveEditor(PropertyItem propertyItem)
		{
			var names = new TextBlock { Text = Names(propertyItem), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
			return DialogButtonEditor.WithButton(propertyItem, names, true, button => {
				// The dialog writes into the columns it shows, also when its window is closed, so it gets copies.
				var columns = Columns(propertyItem).OfType<Reporting.Items.SortColumn>().Select(Copy).ToList();
				if (ShowDialog(columns, propertyItem.DisplayName, Window.GetWindow(button))) {
					SetColumns((ReportSettings)propertyItem.Instance, propertyItem.PropertyDescriptor, columns);
					names.Text = Names(propertyItem);
				}
			});
		}


		/// <summary>Lets the user edit the list. The result is false after Cancel, or OK without a change.</summary>
		protected virtual bool ShowDialog(List<T> columns, string title, Window owner)
		{
			var dialog = CreateDialog(columns);
			dialog.Title = title;
			if (owner != null) {
				dialog.Owner = owner;
				dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
			}
			dialog.CollectionControl.PropertiesLabel = ResourceService.GetString("MainWindow.Windows.PropertiesScoutLabel");
			dialog.CollectionControl.TypeSelectionLabel = ResourceService.GetString("MainWindow.Windows.Debug.LocalVariables.TypeColumn");
			dialog.Loaded += delegate { DialogButtons.Translate(dialog, ResourceService.GetString); };
			return dialog.ShowDialog() == true;
		}


		/// <summary>The dialog takes the types of new items only as a generic list: with an array its window cannot be drawn.</summary>
		internal static Xceed.Wpf.Toolkit.CollectionControlDialog CreateDialog(List<T> columns)
		{
			return new Xceed.Wpf.Toolkit.CollectionControlDialog(typeof(List<T>), new List<System.Type> { typeof(T) }) { ItemsSource = columns };
		}


		static string Names(PropertyItem propertyItem)
		{
			return string.Join(", ", Columns(propertyItem).Select(column => column.ColumnName));
		}


		/// <summary>The grid asks for the editor of a read-only property before the row has its value.</summary>
		static SortColumnCollection Columns(PropertyItem propertyItem)
		{
			return (SortColumnCollection)propertyItem.PropertyDescriptor.GetValue(propertyItem.Instance);
		}


		static T Copy(Reporting.Items.SortColumn column)
		{
			var copy = new T { ColumnName = column.ColumnName, DataTypeName = column.DataTypeName, SortDirection = column.SortDirection };
			if (copy is Reporting.Items.GroupColumn group)
				group.GroupSortColumn = ((Reporting.Items.GroupColumn)column).GroupSortColumn;
			if (copy is IKeepsUnknownElements kept)
				kept.UnknownElements = (column as IKeepsUnknownElements)?.UnknownElements;
			return copy;
		}


		static void SetColumns(ReportSettings settings, PropertyDescriptor property, List<T> columns)
		{
			var changes = settings.Site?.GetService(typeof(IComponentChangeService)) as IComponentChangeService;
			changes?.OnComponentChanging(settings, property);
			var collection = (SortColumnCollection)property.GetValue(settings);
			collection.Clear();
			columns.ForEach(collection.Add);
			changes?.OnComponentChanged(settings, property, null, null);
		}
	}


	/// <summary>The dialog of the property grid has its texts in English only.</summary>
	static class DialogButtons
	{
		internal static void Translate(DependencyObject element, System.Func<string, string> getString)
		{
			if (element is Button { Content: "Add" or "OK" or "Cancel" } button)
				button.Content = getString("Global." + button.Content + "ButtonText").Replace('&', '_');
			for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
				Translate(VisualTreeHelper.GetChild(element, i), getString);
		}
	}
}
