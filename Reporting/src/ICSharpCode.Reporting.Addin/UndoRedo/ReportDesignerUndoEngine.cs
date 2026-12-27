/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 21.05.2014
 * Time: 19:37
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Linq;
using ICSharpCode.Reporting.BaseClasses;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.WinForms;

namespace ICSharpCode.Reporting.Addin.UndoRedo
{
	/// <summary>
	/// Description of ReportDesignerUndoEngine.
	/// </summary>
	public class ReportDesignerUndoEngine : UndoEngine, IUndoHandler
	{		
		Stack<UndoEngine.UndoUnit> undoStack = new Stack<UndoEngine.UndoUnit>();
		Stack<UndoEngine.UndoUnit> redoStack = new Stack<UndoEngine.UndoUnit>();
		
		public ReportDesignerUndoEngine(IServiceProvider provider) : base(provider)
		{
		}
		
		#region IUndoHandler
		public bool EnableUndo {
			get {
				return undoStack.Count > 0;
			}
		}
		
		public bool EnableRedo {
			get {
				return redoStack.Count > 0;
			}
		}		

		public void Undo()
		{
			if (undoStack.Count > 0) {
				UndoEngine.UndoUnit unit = undoStack.Pop();
				unit.Undo();
				redoStack.Push(unit);
			}
		}
		
		public void Redo()
		{
			if (redoStack.Count > 0) {
				UndoEngine.UndoUnit unit = redoStack.Pop();
				unit.Undo();
				undoStack.Push(unit);
			}
		}
		#endregion
		
		protected override UndoUnit CreateUndoUnit(string name, bool primary) => new ReportUndoUnit(this, name);

		/// <summary>Whether a change is one of the report. The Properties pad listens to the events of the items it shows, and in a designer
		/// each new listener counts as a change of the item.</summary>
		internal static bool ChangesReport(System.ComponentModel.MemberDescriptor member) => member is not System.ComponentModel.EventDescriptor;

		sealed class ReportUndoUnit(UndoEngine engine, string name) : UndoUnit(engine, name)
		{
			// The base class has no record of what is in a list, so the columns that group and sort the report are kept here.
			readonly List<(object Component, PropertyDescriptor Property, AbstractColumn[] Columns)> changedColumns = [];

			public override bool IsEmpty => changedColumns.Count == 0 && base.IsEmpty;

			public override void ComponentChanging(ComponentChangingEventArgs e)
			{
				if (e.Member is PropertyDescriptor property && property.GetValue(e.Component) is SortColumnCollection columns)
					changedColumns.Add((e.Component, property, columns.ToArray()));
				else if (ChangesReport(e.Member))
					base.ComponentChanging(e);
			}

			public override void ComponentChanged(ComponentChangedEventArgs e)
			{
				if (ChangesReport(e.Member) && !changedColumns.Any(change => change.Property == e.Member))
					base.ComponentChanged(e);
			}

			protected override void UndoCore()
			{
				base.UndoCore();
				// The next call goes the other way, from the columns that are there now.
				changedColumns.Reverse();
				for (int i = 0; i < changedColumns.Count; i++) {
					var (component, property, columns) = changedColumns[i];
					var collection = (SortColumnCollection)property.GetValue(component);
					changedColumns[i] = (component, property, collection.ToArray());
					var changes = (component as IComponent)?.Site?.GetService(typeof(IComponentChangeService)) as IComponentChangeService;
					changes?.OnComponentChanging(component, property);
					collection.Clear();
					foreach (var column in columns)
						collection.Add(column);
					changes?.OnComponentChanged(component, property, null, null);
				}
			}
		}

		protected override void AddUndoUnit(UndoEngine.UndoUnit unit)
		{
			undoStack.Push(unit);
			// What was undone before this change no longer fits.
			redoStack.Clear();
		}
	}
}
