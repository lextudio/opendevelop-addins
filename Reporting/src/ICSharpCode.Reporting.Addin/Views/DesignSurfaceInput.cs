using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.Drawing.Design;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using System.Windows.Forms.Design;
using System.Windows.Forms.Design.Behavior;
using ICSharpCode.Reporting.Addin.Designer;

namespace ICSharpCode.Reporting.Addin.Views
{
	/// <summary>
	/// Brings the mouse to the designers and paints the selection frames.
	/// The behavior service covers the whole design surface with a transparent window. On Microsoft's Windows Forms a mouse hook
	/// takes the input before that window gets it, window messages carry the rest to the designers, and a drag is an OLE drag.
	/// OpenAvalon's Windows Forms up to 12.0.0-preview.230 has none of these: it calls OnMouseDown and OnPaint of the window that
	/// covers the surface, which does nothing with them. This class does that work from the window's events. Later versions do it
	/// themselves; then only the drop from the Toolbox, which comes from WPF, is left for this class.
	/// </summary>
	public sealed class DesignSurfaceInput
	{
		const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
		const int MinimumSize = 5;

		static readonly FieldInfo waitsForHover = typeof(BehaviorService).GetField("_trackingMouseEvent", Hidden);
		static readonly FieldInfo handleBelow = typeof(BehaviorService).GetField("_hitTestedGlyph", Hidden);

		readonly IDesignerHost host;
		readonly ISelectionService selection;
		readonly BehaviorService service;
		readonly Control cover;

		// The frames and handles. Each of the mouse calls returns whether one of them took it.
		readonly Func<Point, bool> findHandle;
		readonly Func<MouseButtons, Point, bool> downOnHandle, moveOnHandle;
		readonly Func<MouseButtons, bool> upOnHandle;

		/// <summary>The designer that got the press; it gets the release too.</summary>
		ControlDesigner pressed;
		/// <summary>The sides that a press on a handle moves; None moves the whole items.</summary>
		SelectionRules sides;
		/// <summary>The selected items that the mouse moves or resizes, or null.</summary>
		List<Control> dragged;
		Point start, current;
		bool moved;

		ControlDesigner lastClicked;
		Point lastClick;
		long lastClickTime;

		DesignSurfaceInput(IDesignerHost host, BehaviorService service)
		{
			this.host = host;
			this.service = service;
			selection = (ISelectionService)host.GetService(typeof(ISelectionService));
			cover = (Control)typeof(BehaviorService).GetProperty("AdornerWindowControl", Hidden).GetValue(service);
			findHandle = Method<Func<Point, bool>>(service, typeof(BehaviorService), "PropagateHitTest");
			downOnHandle = Method<Func<MouseButtons, Point, bool>>(service, typeof(BehaviorService), "OnMouseDown");
			moveOnHandle = Method<Func<MouseButtons, Point, bool>>(service, typeof(BehaviorService), "OnMouseMove");
			upOnHandle = Method<Func<MouseButtons, bool>>(service, typeof(BehaviorService), "OnMouseUp");
			CoverTray();
			if (HandlesItsInput(cover))
				return;
			var paintHandles = Method<Action<PaintEventArgs>>(service, typeof(BehaviorService), "PropagatePaint");
			cover.MouseDown += (sender, e) => Press(e);
			cover.MouseMove += (sender, e) => Move(e);
			cover.MouseUp += (sender, e) => Release(e);
			cover.Paint += (sender, e) => {
				paintHandles(e);
				PaintLineEnds(e);
				PaintDrag(e.Graphics);
			};
		}

		/// <summary>A press on the empty part of the tray would keep the mouse pointer inside it, which OpenAvalon's Windows Forms cannot do and
		/// fails. A control behind the icons takes the press and does what a click there does: it selects the report.</summary>
		void CoverTray()
		{
			if (host.GetService(typeof(ComponentTray)) is not ComponentTray tray)
				return;
			var back = new Control { BackColor = tray.BackColor, Bounds = tray.ClientRectangle };
			tray.BackColorChanged += (sender, e) => back.BackColor = tray.BackColor;
			tray.SizeChanged += (sender, e) => back.Bounds = tray.ClientRectangle;
			back.MouseDown += (sender, e) => selection.SetSelectedComponents(new[] { host.RootComponent });
			tray.Controls.Add(back);
			back.SendToBack();
		}

		/// <summary>Whether the library brings the mouse to the designers itself: its cover then is one of the windows that are asked first.</summary>
		static bool HandlesItsInput(Control cover) => cover.GetType().GetInterface("Windows.Win32.IPortableMouseOverlay") != null;

		/// <summary>The handles at the ends of a selected line, which its designer paints over the line.</summary>
		void PaintLineEnds(PaintEventArgs e)
		{
			foreach (var line in selection.GetSelectedComponents().OfType<Control>()) {
				if (host.GetDesigner(line) is not LineDesigner designer)
					continue;
				var state = e.Graphics.Save();
				var at = service.ControlRectInAdornerWindow(line).Location;
				e.Graphics.TranslateTransform(at.X, at.Y);
				Method<Action<PaintEventArgs>>(designer, typeof(ControlDesigner), "OnPaintAdornments")(e);
				e.Graphics.Restore(state);
			}
		}

		/// <summary>Connects a loaded design surface.</summary>
		public static DesignSurfaceInput Attach(DesignSurface surface)
			=> new DesignSurfaceInput((IDesignerHost)surface.GetService(typeof(IDesignerHost)), (BehaviorService)surface.GetService(typeof(BehaviorService)));

		/// <summary>A method that only the library itself can call by name. The call finds the override of the target's class.</summary>
		static T Method<T>(object target, Type type, string name) where T : Delegate
			=> type.GetMethod(name, Hidden, typeof(T).GetMethod("Invoke").GetParameters().Select(parameter => parameter.ParameterType).ToArray())
				.CreateDelegate<T>(target);

		static void Call(ControlDesigner designer, string name, Point screen)
			=> Method<Action<int, int>>(designer, typeof(ControlDesigner), name)(screen.X, screen.Y);

		#region Press, move, release

		void Press(MouseEventArgs e)
		{
			if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)
				return;
			pressed = null;
			dragged = null;
			moved = false;
			start = current = e.Location;
			var designer = DesignerAt(e.Location, SelectedTool != null);
			bool twice = IsSecondClick(designer, e);
			findHandle(e.Location);
			if (e.Button == MouseButtons.Left && SelectedTool == null && PressOnFrame() || downOnHandle(e.Button, e.Location) || designer == null)
				return;
			if (e.Button == MouseButtons.Right)
				selection.SetSelectedComponents(new[] { designer.Component }, SelectionTypes.Primary);
			else if (twice) {
				designer.DoDefaultAction();
				return;
			} else {
				Call(designer, "OnMouseDragBegin", cover.PointToScreen(e.Location));
				// The designer captures the mouse for its control, but the moves must go on coming through here.
				cover.Capture = true;
				// A drag that begins in a container selects or draws; its designer does that. Other items move.
				if (designer is not ParentControlDesigner && designer is not LineDesigner { MovesPoint: true })
					DragSelection(SelectionRules.None);
			}
			pressed = designer;
		}

		/// <summary>Begins to resize at a handle or an edge, or to move at the cross of a container.</summary>
		bool PressOnFrame()
		{
			var frame = handleBelow.GetValue(service);
			if (frame == null)
				return false;
			var rules = frame.GetType().GetProperty("SelectionRules")?.GetValue(frame) is SelectionRules found ? found & SelectionRules.AllSizeable : SelectionRules.None;
			if (rules == SelectionRules.None && frame.GetType().Name != "ContainerSelectorGlyph")
				return false;
			DragSelection(rules);
			return true;
		}

		void DragSelection(SelectionRules sides)
		{
			this.sides = sides;
			var needed = sides == SelectionRules.None ? SelectionRules.Moveable : sides;
			var items = selection.GetSelectedComponents().OfType<Control>().Where(item => host.GetDesigner(item) is ControlDesigner designer
				&& (designer.SelectionRules & needed) == needed && (designer.SelectionRules & SelectionRules.Locked) == 0).ToList();
			// What is in a selected container moves with it.
			dragged = items.Where(item => !items.Any(other => other != item && other.Contains(item))).ToList();
		}

		void Move(MouseEventArgs e)
		{
			if (e.Button != MouseButtons.Left || pressed == null && dragged == null) {
				findHandle(e.Location);
				// The service would ask Windows for a hover message, with a function that other systems do not have. Nothing here waits for it.
				waitsForHover.SetValue(service, true);
				moveOnHandle(e.Button, e.Location);
				if (SelectedTool != null)
					cover.Cursor = ContainerAt(cover.PointToScreen(e.Location)) != null ? Cursors.Cross : Cursors.Default;
				return;
			}
			current = e.Location;
			var least = SystemInformation.DragSize;
			moved |= Math.Abs(current.X - start.X) >= least.Width || Math.Abs(current.Y - start.Y) >= least.Height;
			if (!moved)
				return;
			if (pressed is LineDesigner { MovesPoint: true })
				Call(pressed, "OnMouseDragMove", cover.PointToScreen(current));
			service.Invalidate();
		}

		void Release(MouseEventArgs e)
		{
			if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right)
				return;
			var designer = pressed;
			var items = dragged;
			pressed = null;
			dragged = null;
			current = e.Location;
			if (e.Button == MouseButtons.Right) {
				findHandle(e.Location);
				if (!upOnHandle(e.Button) && designer != null)
					Call(designer, "OnContextMenu", cover.PointToScreen(e.Location));
				return;
			}
			bool dragsItems = items != null && moved;
			if (moved)
				lastClicked = null;
			try {
				if (dragsItems)
					Drop(items);
			} finally {
				if (designer != null) {
					// This draws nothing that stays, but tells a container how large the frame is.
					if (moved && designer is ParentControlDesigner)
						Call(designer, "OnMouseDragMove", cover.PointToScreen(current));
					Method<Action<bool>>(designer, typeof(ControlDesigner), "OnMouseDragEnd")(dragsItems);
				} else if (items == null) {
					findHandle(e.Location);
					upOnHandle(e.Button);
				}
				moved = false;
				service.Invalidate();
			}
		}

		bool IsSecondClick(ControlDesigner designer, MouseEventArgs e)
		{
			long now = Environment.TickCount64;
			var size = SystemInformation.DoubleClickSize;
			bool second = designer != null && designer == lastClicked && e.Button == MouseButtons.Left && now - lastClickTime <= SystemInformation.DoubleClickTime
				&& Math.Abs(e.X - lastClick.X) <= size.Width && Math.Abs(e.Y - lastClick.Y) <= size.Height;
			// A third click begins anew.
			lastClicked = second || e.Button != MouseButtons.Left ? null : designer;
			lastClick = e.Location;
			lastClickTime = now;
			return second;
		}

		#endregion

		#region Moving and resizing items

		/// <summary>Where the item goes, on the cover.</summary>
		Rectangle Target(Control item)
		{
			var bounds = service.ControlRectInAdornerWindow(item);
			int x = current.X - start.X, y = current.Y - start.Y;
			if (sides == SelectionRules.None) {
				bounds.Offset(x, y);
				return bounds;
			}
			int left = bounds.Left, top = bounds.Top, right = bounds.Right, bottom = bounds.Bottom;
			if (sides.HasFlag(SelectionRules.LeftSizeable))
				left = Math.Min(left + x, right - MinimumSize);
			if (sides.HasFlag(SelectionRules.TopSizeable))
				top = Math.Min(top + y, bottom - MinimumSize);
			if (sides.HasFlag(SelectionRules.RightSizeable))
				right = Math.Max(right + x, left + MinimumSize);
			if (sides.HasFlag(SelectionRules.BottomSizeable))
				bottom = Math.Max(bottom + y, top + MinimumSize);
			return Rectangle.FromLTRB(left, top, right, bottom);
		}

		/// <summary>Gives the items their new place, as one step for Undo.</summary>
		void Drop(List<Control> items)
		{
			if (items.Count == 0)
				return;
			var targets = items.Select(Target).ToList();
			ParentControlDesigner container = null;
			if (sides == SelectionRules.None) {
				// Items live in sections and rows, not on the page itself. A drop elsewhere leaves them where they are.
				container = DesignerAt(current, true, items) as ParentControlDesigner;
				if (container == null || container.Component == host.RootComponent || !items.All(container.CanParent))
					return;
			}
			using (var transaction = host.CreateTransaction(sides == SelectionRules.None ? "Move" : "Resize")) {
				for (int i = 0; i < items.Count; i++) {
					var item = items[i];
					if (container != null && item.Parent != container.Control)
						ChangeParent(item, container.Control);
					var at = item.Parent.PointToClient(cover.PointToScreen(targets[i].Location));
					if (sides != SelectionRules.None)
						SetProperty(item, "Size", targets[i].Size);
					// The report places its sections one below the other.
					if (((ControlDesigner)host.GetDesigner(item)).SelectionRules.HasFlag(SelectionRules.Moveable))
						SetProperty(item, "Location", at);
				}
				transaction.Commit();
			}
		}

		void ChangeParent(Control item, Control parent)
		{
			var changes = (IComponentChangeService)host.GetService(typeof(IComponentChangeService));
			void Change(Control container, Action change)
			{
				var controls = TypeDescriptor.GetProperties(container)["Controls"];
				changes.OnComponentChanging(container, controls);
				change();
				changes.OnComponentChanged(container, controls, null, null);
			}
			var old = item.Parent;
			Change(old, () => old.Controls.Remove(item));
			Change(parent, () => {
				parent.Controls.Add(item);
				item.BringToFront();
			});
		}

		static void SetProperty(Control item, string name, object value)
		{
			var property = TypeDescriptor.GetProperties(item)[name];
			if (!Equals(property.GetValue(item), value))
				property.SetValue(item, value);
		}

		void PaintDrag(Graphics graphics)
		{
			if (!moved || pressed is LineDesigner { MovesPoint: true })
				return;
			using var pen = new Pen(SystemColors.Highlight) { DashStyle = DashStyle.Dash };
			if (dragged != null) {
				foreach (var item in dragged)
					graphics.DrawRectangle(pen, Target(item));
			} else if (pressed != null)
				graphics.DrawRectangle(pen, Math.Min(start.X, current.X), Math.Min(start.Y, current.Y), Math.Abs(current.X - start.X), Math.Abs(current.Y - start.Y));
		}

		#endregion

		#region Tools

		ToolboxItem SelectedTool => ((IToolboxService)host.GetService(typeof(IToolboxService)))?.GetSelectedToolboxItem(host);

		/// <summary>Whether an item from the Toolbox can be dropped here.</summary>
		internal bool CanDrop(Point screen) => ContainerAt(screen) != null;

		/// <summary>Creates an item from the Toolbox in the container at this point.</summary>
		public bool Drop(ToolboxItem tool, Point screen)
		{
			var container = ContainerAt(screen);
			if (container == null)
				return false;
			Method<Action<ToolboxItem, Point>>(container, typeof(ParentControlDesigner), "CreateTool")(tool, screen);
			return true;
		}

		ParentControlDesigner ContainerAt(Point screen)
			=> DesignerAt(cover.PointToClient(screen), true) is ParentControlDesigner found && found.Component != host.RootComponent ? found : null;

		#endregion

		/// <summary>The designer of the topmost control below the cover, or that of the innermost container.</summary>
		ControlDesigner DesignerAt(Point at, bool containers, List<Control> without = null)
		{
			var screen = cover.PointToScreen(at);
			ControlDesigner found = null;
			IEnumerable<Control> children = new[] { (Control)host.RootComponent };
			while (children.FirstOrDefault(child => child.Visible && without?.Contains(child) != true
					&& child.ClientRectangle.Contains(child.PointToClient(screen))) is { } hit) {
				if (host.GetDesigner(hit) is ControlDesigner designer && (!containers || designer is ParentControlDesigner))
					found = designer;
				children = hit.Controls.Cast<Control>();
			}
			return found;
		}
	}
}
