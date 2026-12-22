using System.Windows;
using System.Windows.Media;

namespace OpenDevelop.Profiler.AddIn.Views;

/// <summary>
/// The IDE theme's brushes for controls that draw themselves. The static <see cref="SystemColors"/> brushes are the
/// operating system's: the theme only replaces the resources behind their keys.
/// </summary>
internal static class ThemeBrushes
{
	static readonly DependencyProperty WatchedProperty = DependencyProperty.RegisterAttached(
		"Watched", typeof(object), typeof(ThemeBrushes),
		new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

	/// <summary>Draws the element again when the theme changes.</summary>
	public static void RedrawWithTheme(this FrameworkElement element) =>
		element.SetResourceReference(WatchedProperty, SystemColors.WindowBrushKey);

	public static Brush ThemeBrush(this FrameworkElement element, ResourceKey key) =>
		element.TryFindResource(key) as Brush ?? Brushes.Gray;
}
