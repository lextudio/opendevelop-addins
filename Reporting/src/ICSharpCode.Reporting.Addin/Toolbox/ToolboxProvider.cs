using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing.Design;
using System.Linq;
using ICSharpCode.Core.Presentation;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.Views;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.Reporting.Addin.Toolbox
{
	/// <summary>
	/// The report items in the IDE's Toolbox pad. A user drags one onto a section, or selects it and draws it there.
	/// </summary>
	public static class ToolboxProvider
	{
		/// <summary>The data format of a dragged report item. The item itself stays in <see cref="draggedItem"/>.</summary>
		public const string DragFormat = "OpenDevelop.ReportItem";

		const string Scope = "report";
		const string Category = "Report Designer";

		static ToolboxItem draggedItem;
		static bool added;

		/// <summary>The items with their icons, in the order of the Toolbox.</summary>
		public static IReadOnlyList<(ToolboxItem Item, string Icon)> Items { get; } = new (ToolboxItem, string)[] {
			(new ReportToolboxItem(typeof(BaseTextItem), "Label"), "Label"),
			(new ReportToolboxItem(typeof(BaseDataItem), "DataField"), "Column"),
			(new ReportToolboxItem(typeof(BaseLineItem), "Line"), "HorizontalLine"),
			(new ReportToolboxItem(typeof(BaseRectangleItem), "Rectangle"), "Rectangle"),
			(new ReportToolboxItem(typeof(BaseCircleItem), "Circle"), "Ellipse"),
			(new ReportToolboxItem(typeof(GroupHeader), "GroupHeader"), "Namespace"),
			(new ReportToolboxItem(typeof(BaseRowItem), "DataRow"), "Table"),
			(new ReportToolboxItem(typeof(BaseImageItem), "Image"), "Image"),
		};

		/// <summary>Lets the Toolbox pad show the report items, for this report, and returns its control.</summary>
		internal static object ShowFor(DesignerView view)
		{
			var toolbox = SharedToolbox.Instance;
			if (!added) {
				added = true;
				toolbox.AddItems(Items.Select(tool => new SharedToolboxItem(Category, tool.Item.DisplayName, Scope, Icon(tool.Icon), tool.Item,
						data => data.SetData(DragFormat, StartDrag(tool.Item)), () => Select(tool.Item)))
					.Prepend(new SharedToolboxItem(Category, "Pointer", Scope, Icon("FormsDesigner.PointerIcon"), onActivated: () => Select(null))));
			}
			toolbox.SetActiveScopes(view, true, Scope);
			return toolbox.ToolboxControl;
		}

		static System.Windows.Media.ImageSource Icon(string name) => PresentationResourceService.GetBitmapSource("Icons.16x16." + name);

		static void Select(ToolboxItem item) => (SharedToolbox.Instance.ActiveOwner as DesignerView)?.SelectTool(item);

		/// <summary>Selects the pointer again after an item was used.</summary>
		internal static void ResetSelection()
		{
			if (SharedToolbox.Instance.IsScopeActive(Scope))
				SharedToolbox.Instance.ResetSelection();
		}

		/// <summary>Remembers the item that is dragged from now on and returns the text that stands for it in the drag data.</summary>
		public static string StartDrag(ToolboxItem item)
		{
			draggedItem = item;
			return item.DisplayName;
		}

		/// <summary>The item that was dragged last. It counts only while the drag data has <see cref="DragFormat"/>.</summary>
		internal static ToolboxItem DraggedItem => draggedItem;

		/// <summary>The report item in the drag data, or null.</summary>
		internal static ToolboxItem GetDraggedItem(System.Windows.Forms.IDataObject data)
			=> data != null && data.GetDataPresent(DragFormat) ? draggedItem : null;

		/// <summary>Creates its item without a search for the type by name, which does not find an add-in's assembly.</summary>
		sealed class ReportToolboxItem : ToolboxItem
		{
			readonly Type type;

			public ReportToolboxItem(Type type, string displayName) : base(type)
			{
				this.type = type;
				DisplayName = displayName;
			}

			protected override IComponent[] CreateComponentsCore(IDesignerHost host) => new[] { host.CreateComponent(type) };
		}
	}
}
