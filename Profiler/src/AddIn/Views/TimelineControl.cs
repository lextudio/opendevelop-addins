using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OpenDevelop.Profiler.Cpu;

namespace OpenDevelop.Profiler.AddIn.Views;

/// <summary>The range a user dragged on the timeline, or <c>null</c> when the selection was cleared.</summary>
public sealed class TimelineRangeEventArgs(double? startMs, double? endMs) : EventArgs
{
	public double? StartMs { get; } = startMs;
	public double? EndMs { get; } = endMs;
}

/// <summary>
/// A bar graph of sample counts over time. Dragging across it selects a time range; a plain click clears
/// the selection. Every report view recomputes for the selected range.
/// </summary>
public sealed class TimelineControl : FrameworkElement
{
	const double DragThreshold = 3;
	const double DefaultHeight = 64;

	double[] bins = [];
	double durationMs;
	double? selectionStartMs;
	double? selectionEndMs;
	double? dragOriginX;
	double? dragCurrentX;
	IReadOnlyList<ProfileMarker> markers = [];

	public TimelineControl()
	{
		Cursor = Cursors.Cross;
		ClipToBounds = true;
		this.RedrawWithTheme();
	}

	/// <summary>Raised when the selection changes; both values are <c>null</c> when it is cleared.</summary>
	public event EventHandler<TimelineRangeEventArgs>? RangeSelected;

	public void SetData(double[] sampleCounts, double durationInMs)
	{
		bins = sampleCounts;
		durationMs = durationInMs;
		selectionStartMs = selectionEndMs = null;
		InvalidateVisual();
	}

	/// <summary>Shows the moments marked while the capture was recording as lines with their labels.</summary>
	public void SetMarkers(IReadOnlyList<ProfileMarker> markers)
	{
		this.markers = markers;
		InvalidateVisual();
	}

	/// <summary>Selects a range as if it had been dragged, raising <see cref="RangeSelected"/>.</summary>
	public void SelectRange(double startMs, double endMs)
	{
		selectionStartMs = startMs;
		selectionEndMs = endMs;
		InvalidateVisual();
		RangeSelected?.Invoke(this, new TimelineRangeEventArgs(startMs, endMs));
	}

	public void ClearSelection()
	{
		if (selectionStartMs is null)
			return;
		selectionStartMs = selectionEndMs = null;
		InvalidateVisual();
	}

	protected override Size MeasureOverride(Size availableSize) =>
		new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, DefaultHeight);

	protected override void OnRender(DrawingContext context)
	{
		var width = ActualWidth;
		var height = ActualHeight;
		context.DrawRectangle(this.ThemeBrush(SystemColors.WindowBrushKey), null, new Rect(0, 0, width, height));
		if (bins.Length == 0 || width <= 0)
			return;

		var peak = bins.Max();
		var barWidth = width / bins.Length;
		var plotHeight = height - 14; // leave room for the time labels
		if (peak > 0)
		{
			var barBrush = this.ThemeBrush(SystemColors.HighlightBrushKey);
			for (var i = 0; i < bins.Length; i++)
			{
				var barHeight = bins[i] / peak * plotHeight;
				if (barHeight <= 0)
					continue;
				context.DrawRectangle(
					barBrush, null, new Rect(i * barWidth, plotHeight - barHeight, Math.Max(barWidth - 0.5, 0.5), barHeight));
			}
		}

		DrawSelection(context, width, height);
		DrawMarkers(context, width, plotHeight);
		DrawLabel(context, "0 s", 2, height - 13, TextAlignment.Left, width);
		DrawLabel(context, FormatSeconds(durationMs), width - 2, height - 13, TextAlignment.Right, width);
	}

	void DrawSelection(DrawingContext context, double width, double height)
	{
		double? left = null, right = null;
		if (dragOriginX is { } origin && dragCurrentX is { } current)
		{
			left = Math.Min(origin, current);
			right = Math.Max(origin, current);
		}
		else if (selectionStartMs is { } start && selectionEndMs is { } end && durationMs > 0)
		{
			left = start / durationMs * width;
			right = end / durationMs * width;
		}
		if (left is null || right is null)
			return;

		var fill = this.ThemeBrush(SystemColors.HighlightBrushKey).Clone();
		fill.Opacity = 0.25;
		var pen = new Pen(this.ThemeBrush(SystemColors.HighlightBrushKey), 1);
		context.DrawRectangle(fill, pen, new Rect(left.Value, 0, Math.Max(right.Value - left.Value, 1), height - 14));
	}

	void DrawMarkers(DrawingContext context, double width, double plotHeight)
	{
		if (markers.Count == 0 || durationMs <= 0)
			return;
		var pen = new Pen(this.ThemeBrush(SystemColors.ControlTextBrushKey), 1);
		var nextFreeX = 0.0;
		foreach (var marker in markers)
		{
			var x = Math.Clamp(marker.TimeMs / durationMs * width, 0, width);
			context.DrawLine(pen, new Point(x, 0), new Point(x, plotHeight));
			// Labels of markers that sit close together would print over each other: the first one wins.
			if (x + 2 < nextFreeX)
				continue;
			var text = new FormattedText(
				marker.Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10,
				this.ThemeBrush(SystemColors.ControlTextBrushKey), VisualTreeHelper.GetDpi(this).PixelsPerDip);
			context.DrawText(text, new Point(Math.Min(x + 2, Math.Max(width - text.Width, 0)), 0));
			nextFreeX = x + 2 + text.Width + 4;
		}
	}

	void DrawLabel(DrawingContext context, string text, double x, double y, TextAlignment alignment, double width)
	{
		var formatted = new FormattedText(
			text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10,
			this.ThemeBrush(SystemColors.GrayTextBrushKey), VisualTreeHelper.GetDpi(this).PixelsPerDip);
		var left = alignment == TextAlignment.Right ? Math.Max(x - formatted.Width, 0) : x;
		context.DrawText(formatted, new Point(Math.Min(left, Math.Max(width - formatted.Width, 0)), y));
	}

	static string FormatSeconds(double ms) => (ms / 1000).ToString("0.##", CultureInfo.CurrentCulture) + " s";

	protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
	{
		dragOriginX = dragCurrentX = Clamp(e.GetPosition(this).X);
		CaptureMouse();
		e.Handled = true;
	}

	/// <summary>
	/// The samples in the bar under a point, shown as the tooltip as moving the mouse there does; <c>null</c> outside the graph.
	/// </summary>
	internal string? HoverAt(Point point)
	{
		if (bins.Length == 0 || ActualWidth <= 0 || durationMs <= 0)
			return null;
		var index = Math.Clamp((int)(point.X / ActualWidth * bins.Length), 0, bins.Length - 1);
		var from = index * durationMs / bins.Length;
		var to = (index + 1) * durationMs / bins.Length;
		var text = $"{bins[index]:0} samples\n{from / 1000:0.0#} s to {to / 1000:0.0#} s";
		foreach (var marker in markers)
			if (marker.TimeMs >= from && marker.TimeMs < to)
				text += $"\n{marker.Label} ({marker.TimeMs / 1000:0.0##} s)";
		ToolTip = text;
		return text;
	}

	/// <summary>The graph's size, its bars and the selection, for the integration-test probes.</summary>
	internal object Snapshot() => new
	{
		width = ActualWidth,
		height = ActualHeight,
		durationMs,
		bins,
		peak = bins.Length == 0 ? 0 : bins.Max(),
		selectionStartMs,
		selectionEndMs,
		markers = markers.Select(m => new { timeMs = m.TimeMs, label = m.Label }).ToList(),
	};

	protected override void OnMouseMove(MouseEventArgs e)
	{
		if (dragOriginX is null)
		{
			HoverAt(e.GetPosition(this));
			return;
		}
		dragCurrentX = Clamp(e.GetPosition(this).X);
		InvalidateVisual();
	}

	protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
	{
		if (dragOriginX is not { } origin)
			return;
		var end = Clamp(e.GetPosition(this).X);
		dragOriginX = dragCurrentX = null;
		ReleaseMouseCapture();

		if (Math.Abs(end - origin) < DragThreshold || ActualWidth <= 0 || durationMs <= 0)
		{
			selectionStartMs = selectionEndMs = null;
			InvalidateVisual();
			RangeSelected?.Invoke(this, new TimelineRangeEventArgs(null, null));
			return;
		}

		selectionStartMs = Math.Min(origin, end) / ActualWidth * durationMs;
		// The filter's end is exclusive, so nudge it past the last sample the drag covers.
		selectionEndMs = Math.Max(origin, end) / ActualWidth * durationMs + 0.001;
		InvalidateVisual();
		RangeSelected?.Invoke(this, new TimelineRangeEventArgs(selectionStartMs, selectionEndMs));
		e.Handled = true;
	}

	double Clamp(double x) => Math.Clamp(x, 0, Math.Max(ActualWidth, 0));
}
