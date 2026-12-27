using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Forms.Design;
using System.Xml;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.DesignerBinding;
using ICSharpCode.Reporting.Addin.XML;

namespace ICSharpCode.Reporting.Addin.Designer
{
	/// <summary>
	/// Cut, Copy, Paste, Delete and Select All of the report designer, in place of the design surface's own: those copy with BinaryFormatter,
	/// which .NET no longer has, and Delete would also take the report's settings and sections away. The clipboard holds text, the items as a report's file
	/// has them, so they can be pasted into any report.
	/// </summary>
	sealed class ReportEditCommands
	{
		const string ClipboardElement = "ReportItems";
		const int Offset = 8;

		readonly IDesignerHost host;
		readonly ISelectionService selection;
		readonly IMenuCommandService commands;
		readonly Func<string> readClipboard;
		readonly Action<string> writeClipboard;

		/// <summary>
		/// Call it when the report is loaded: the design surface has its own commands by then. Without the two functions it is the system's
		/// clipboard.
		/// </summary>
		public ReportEditCommands(IDesignerHost host, Func<string> readClipboard = null, Action<string> writeClipboard = null)
		{
			this.host = host;
			this.readClipboard = readClipboard ?? Clipboard.GetText;
			this.writeClipboard = writeClipboard ?? Clipboard.SetText;
			selection = (ISelectionService)host.GetService(typeof(ISelectionService));
			commands = (IMenuCommandService)host.GetService(typeof(IMenuCommandService));
			var delete = commands.FindCommand(StandardCommands.Delete);
			Replace(StandardCommands.Cut, Cut, OnlyItems);
			Replace(StandardCommands.Copy, () => Copy(), OnlyItems);
			Replace(StandardCommands.Paste, Paste, CanPaste);
			Replace(StandardCommands.SelectAll, SelectAll, () => true);
			if (delete != null)
				Replace(StandardCommands.Delete, delete.Invoke, () => delete.Enabled && OnlyItems());
		}

		void Replace(CommandID id, Action execute, Func<bool> canExecute)
		{
			if (commands.FindCommand(id) is { } old)
				commands.RemoveCommand(old);
			commands.AddCommand(new EditCommand(id, execute, canExecute));
		}

		sealed class EditCommand : MenuCommand
		{
			readonly Func<bool> canExecute;

			public EditCommand(CommandID id, Action execute, Func<bool> canExecute) : base((sender, e) => execute(), id) => this.canExecute = canExecute;

			public override bool Enabled {
				get => canExecute == null || canExecute(); // The base constructor may ask.
				set { }
			}

			public override int OleStatus => Enabled ? 3 : 1; // supported, enabled

			public override void Invoke()
			{
				if (Enabled)
					base.Invoke();
			}
		}

		/// <summary>The selected items without those inside of another selected one.</summary>
		List<AbstractItem> SelectedItems()
		{
			var selected = selection.GetSelectedComponents().OfType<AbstractItem>().ToHashSet();
			return selected.Where(item => !Ancestors(item).Any(selected.Contains)).ToList();
		}

		static IEnumerable<AbstractItem> Ancestors(Control item)
		{
			for (var parent = item.Parent; parent != null; parent = parent.Parent) {
				if (parent is AbstractItem ancestor)
					yield return ancestor;
			}
		}

		/// <summary>The report's settings and its sections are fixed parts of it: they cannot be cut, copied or deleted.</summary>
		bool OnlyItems()
		{
			var selected = selection.GetSelectedComponents();
			return selected.Count > 0 && selected.Cast<object>().All(item => item is AbstractItem and not BaseSection);
		}

		bool CanPaste()
		{
			try {
				return Sections().Any() && IsReportItems(readClipboard());
			} catch (ExternalException) {
				return false; // Another program has the clipboard open.
			}
		}

		static bool IsReportItems(string text) => text.StartsWith("<" + ClipboardElement + ">", StringComparison.Ordinal);

		IEnumerable<BaseSection> Sections() => host.Container.Components.OfType<BaseSection>().OrderBy(section => section.Top);

		void Cut()
		{
			if (Copy())
				commands.GlobalInvoke(StandardCommands.Delete);
		}

		bool Copy()
		{
			var text = new StringWriter();
			using (var xml = new XmlTextWriter(text)) {
				xml.WriteStartElement(ClipboardElement);
				var writer = new ReportDesignerWriter();
				foreach (var item in SelectedItems())
					writer.Save(item, xml);
				xml.WriteEndElement();
			}
			try {
				writeClipboard(text.ToString());
				return true;
			} catch (ExternalException ex) {
				ShowError(ex);
				return false;
			}
		}

		void Paste()
		{
			try {
				var items = Read(readClipboard());
				if (items.Count > 0)
					Add(items);
			} catch (Exception ex) when (ex is ExternalException or XmlException or InvalidDataException) {
				ShowError(ex);
			}
		}

		static List<AbstractItem> Read(string text)
		{
			var document = new XmlDocument();
			document.LoadXml(text);
			var items = new List<AbstractItem>();
			foreach (var element in document.DocumentElement.ChildNodes.OfType<XmlElement>()) {
				var type = typeof(AbstractItem).Assembly.GetType(typeof(AbstractItem).Namespace + "." + element.LocalName);
				if (type == null || type.IsAbstract || !type.IsSubclassOf(typeof(AbstractItem)) || type == typeof(BaseSection))
					throw new InvalidDataException("'" + element.LocalName + "' is not a report item.");
				items.Add((AbstractItem)new ReportDefinitionDeserializer().Load(element, null));
			}
			return items;
		}

		void Add(List<AbstractItem> items)
		{
			var target = Target(items);
			Place(items, target);
			var root = (ReportRootDesigner)host.GetDesigner(host.RootComponent);
			var changes = (IComponentChangeService)host.GetService(typeof(IComponentChangeService));
			var controls = TypeDescriptor.GetProperties(target)["Controls"];
			using (var transaction = host.CreateTransaction("Paste")) {
				changes.OnComponentChanging(target, controls);
				foreach (var item in items) {
					root.AddToHost(item);
					target.Controls.Add(item);
					item.BringToFront();
				}
				changes.OnComponentChanged(target, controls, null, null);
				transaction.Commit();
			}
			selection.SetSelectedComponents(items, SelectionTypes.Replace);
		}

		/// <summary>
		/// The selected section or container, or the one around the selected item; without a selection the first section. A container goes into a
		/// section, never into another container: after Copy the copied one is still selected.
		/// </summary>
		AbstractItem Target(List<AbstractItem> items)
		{
			bool sectionOnly = items.Any(IsContainer);
			for (var control = selection.PrimarySelection as Control; control != null; control = control.Parent) {
				if (control is BaseSection section)
					return section;
				if (!sectionOnly && control is AbstractItem item && IsContainer(item))
					return item;
			}
			return Sections().First();
		}

		static bool IsContainer(AbstractItem item)
			=> TypeDescriptor.GetAttributes(item)[typeof(DesignerAttribute)] is DesignerAttribute designer
				&& typeof(ParentControlDesigner).IsAssignableFrom(Type.GetType(designer.DesignerTypeName));

		/// <summary>Moves the items together until none lies exactly on one that is there, then into the visible part of the target.</summary>
		static void Place(List<AbstractItem> items, Control target)
		{
			var taken = target.Controls.Cast<Control>().Select(control => control.Location).ToHashSet();
			while (items.Any(item => taken.Contains(item.Location))) {
				foreach (var item in items)
					item.Location += new Size(Offset, Offset);
			}
			foreach (var item in items) {
				item.Location = new Point(Math.Clamp(item.Left, 0, Math.Max(0, target.Width - item.Width)),
					Math.Clamp(item.Top, 0, Math.Max(0, target.Height - item.Height)));
			}
		}

		/// <summary>Every item in a section. The sections and the settings stay out, so that Delete empties the report but leaves its parts.</summary>
		void SelectAll()
			=> selection.SetSelectedComponents(Sections().SelectMany(section => section.Controls.OfType<AbstractItem>()).ToList(), SelectionTypes.Replace);

		void ShowError(Exception exception) => ((IUIService)host.GetService(typeof(IUIService)))?.ShowError(exception);
	}
}
