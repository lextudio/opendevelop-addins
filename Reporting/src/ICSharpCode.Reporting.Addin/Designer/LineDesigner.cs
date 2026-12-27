/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 23.03.2014
 * Time: 17:56
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.Windows.Forms;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.TypeProvider;

namespace ICSharpCode.Reporting.Addin.Designer
{
	/// <summary>
	/// Description of LineDesigner.
	/// </summary>
	class LineDesigner:AbstractDesigner
	{
		BaseLineItem baseLine;
		bool dragging;
		bool overToPoint;
		bool overFromPoint;
		
	
		public override void Initialize(IComponent component){
			if (component == null) {
				throw new ArgumentNullException("component");
			}
			base.Initialize(component);
			baseLine = (BaseLineItem)component;
		}
		
		
		/// <summary>A new line has its ends where one of the first size has them: in the middle, 10 from the sides, where the frame leaves them
		/// to the mouse.</summary>
		public override void InitializeNewComponent(System.Collections.IDictionary defaultValues){
			base.InitializeNewComponent(defaultValues);
			var properties = TypeDescriptor.GetProperties(baseLine);
			properties["FromPoint"].SetValue(baseLine, new Point(10, baseLine.Height / 2));
			properties["ToPoint"].SetValue(baseLine, new Point(Math.Max(10, baseLine.Width - 10), baseLine.Height / 2));
		}


		protected override void PostFilterProperties(System.Collections.IDictionary properties){
			TypeProviderHelper.RemoveProperties(properties);
			base.PostFilterProperties(properties);
		}
		
		
		protected override void OnPaintAdornments(PaintEventArgs pe){
			var label = Control as BaseLineItem;
			
			if (SelectionService != null)
			{
				if (SelectionService.GetComponentSelected(label))
				{
					// Paint grab handles.
					var grapRectangle = GetHandle(label.FromPoint);
					ControlPaint.DrawGrabHandle(pe.Graphics, grapRectangle, true, true);
					grapRectangle = GetHandle(label.ToPoint);
					ControlPaint.DrawGrabHandle(pe.Graphics, grapRectangle, true, true);
					
				}
			}
		}
	
		
		static Rectangle GetHandle(Point pt){
			var handle = new Rectangle(pt, new Size(7, 7));
			handle.Offset(-3, -3);
			return handle;
		}
		
		
		protected override void OnSetCursor(){
			// Get mouse cursor position relative to
			// the control's coordinate space.
			
			var label = (BaseLineItem) Control;
			var p = label.PointToClient(Cursor.Position);
			
			// Display a resize cursor if the mouse is
			// over a grab handle; otherwise show a
			// normal arrow.
			if (GetHandle(label.FromPoint).Contains(p) ||
			    GetHandle(label.ToPoint).Contains(p))
			{
				Cursor.Current = Cursors.SizeAll;
			}
			else
			{
				Cursor.Current = Cursors.Default;
			}
		}

		
		#region Drag handling state and methods
		
		/// <summary>Whether the mouse moves an end of the line rather than the whole item.</summary>
		internal bool MovesPoint => dragging;

		Point oldPoint;

		protected override void OnMouseDragBegin(int x, int y){
			var point = this.baseLine.PointToClient(new Point(x, y));
			overFromPoint = GetHandle(baseLine.FromPoint).Contains(point);
			overToPoint = GetHandle(baseLine.ToPoint).Contains(point);
			if (overFromPoint || overToPoint )
			{
				dragging = true;
				oldPoint = overToPoint ? baseLine.ToPoint : baseLine.FromPoint;
				// As the base class does: without it the moves and the release go to what lies below the mouse.
				baseLine.Capture = true;
			}
			else
			{
				dragging = false;
				base.OnMouseDragBegin(x, y);
			}
		}
		
		
		protected override void OnMouseDragMove(int x, int y){
			if (dragging)
			{
				Point p = baseLine.PointToClient(new Point(x, y));
				if (overToPoint) {
					baseLine.ToPoint = p;
				} else {
					baseLine.FromPoint = p;
				}
				
//				this.baseLine.Invalidate();
//				this.dragOffset = p;
			}
			else
			{
				base.OnMouseDragMove(x, y);
			}
		}
		
		
		protected override void OnMouseDragEnd(bool cancel){
			if (dragging)
			{
				// Update property via PropertyDescriptor to
				// make sure that VS.NET notices.
			
//				PropertyDescriptor pd =
//						TypeDescriptor.GetProperties(this.baseLine)["ToPoint"];
//					pd.SetValue(this.baseLine, this.dragOffset);
				/*
				DirectionalLabel label = (DirectionalLabel) Control;
				if (dragDirection)
				{
					Size d = label.Direction;
					PropertyDescriptor pd =
						TypeDescriptor.GetProperties(label)["Direction"];
					pd.SetValue(label, d);
				}
				else
				{
					Point o = label.Origin;
					PropertyDescriptor pd =
						TypeDescriptor.GetProperties(label)["Origin"];
					pd.SetValue(label, o);
				}
				*/				
				// The moves set the point only for the eye. The report and Undo learn of it now, as one change.
				var point = overToPoint ? baseLine.ToPoint : baseLine.FromPoint;
				if (point != oldPoint) {
					string name = overToPoint ? "ToPoint" : "FromPoint";
					var property = TypeDescriptor.GetProperties(baseLine)[name];
					if (overToPoint)
						baseLine.ToPoint = oldPoint;
					else
						baseLine.FromPoint = oldPoint;
					using (var transaction = ((IDesignerHost)GetService(typeof(IDesignerHost))).CreateTransaction(name)) {
						property.SetValue(baseLine, point);
						transaction.Commit();
					}
				}
				dragging = false;
				baseLine.Invalidate();
			}
			
			// Always call base class.
			base.OnMouseDragEnd(cancel);

		}
		
		#endregion	
	}
}
