using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ICSharpCode.WorkflowDesigner;

/// <summary>
/// Shows a text that can be long, such as the trace of a run, below the canvas: as high as it needs, but at most a third of the
/// designer and with a scroll bar beyond that. Dragging its upper edge changes that maximum.
/// </summary>
sealed class LimitedHeightPane : DockPanel
{
	readonly FrameworkElement designer;
	readonly ScrollViewer scroller;
	double share = 1.0 / 3;

	public LimitedHeightPane(UIElement content, FrameworkElement designer)
	{
		this.designer = designer;
		var background = new FrameworkElementFactory(typeof(Border));
		background.SetValue(Border.BackgroundProperty, Brushes.Transparent);
		var edge = new Thumb { Height = 5, Cursor = Cursors.SizeNS, Template = new ControlTemplate(typeof(Thumb)) { VisualTree = background } };
		edge.DragDelta += (_, e) => {
			if (designer.ActualHeight <= 0) return;
			share = Math.Clamp((scroller!.ActualHeight - e.VerticalChange) / designer.ActualHeight, 0.1, 0.8);
			Limit();
		};
		SetDock(edge, Dock.Top);
		Children.Add(edge);
		scroller = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
		Children.Add(scroller);
		designer.SizeChanged += (_, _) => Limit();
	}

	void Limit() => scroller.MaxHeight = designer.ActualHeight * share;
}
