using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.ClassDiagram
{
	/// <summary>
	/// The od.class-diagram-* DevFlow actions the add-in's integration tests drive. They lived in the IDE's own action
	/// class, reaching this assembly by reflection, until the add-in moved out of the OpenDevelop repository; DevFlow finds
	/// them here once the add-in is loaded (ClassDiagramStartupCommand loads it).
	/// </summary>
	public static class ClassDiagramDevFlowActions
	{
		[DevFlowAction("od.class-diagram-project-model", Description = "Analyze the selected project's sources the way the Class Diagram command does")]
		// External add-in actions run on the DevFlow request thread; project and WPF state belong to the main thread.
		public static Task<string> GetClassDiagramProjectModel(string projectName)
			=> SD.MainThread.InvokeAsync(() => GetClassDiagramProjectModelOnMainThread(projectName));

		static string GetClassDiagramProjectModelOnMainThread(string projectName)
		{
			try {
				var project = FindProjectByName(projectName);
				if (project == null)
					return JsonSerializer.Serialize(new { success = false, error = "No project named '" + projectName + "'." });
				SD.ProjectService.CurrentProject = project;
				var sourceFiles = ClassDiagramProjectSources.GetSourceFiles(project).ToArray();
				var document = ClassDiagramDocument.Create(sourceFiles);
				return JsonSerializer.Serialize(new {
					success = true,
					sourceFiles,
					typeCount = document.Types.Count()
				});
			} catch (Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}

		[DevFlowAction("od.class-diagram-canvas", Description = "Inspect the rendered WPF canvas of the active Class Diagram view")]
		public static Task<string> GetClassDiagramCanvas(string path)
			=> SD.MainThread.InvokeAsync(() => GetClassDiagramCanvasOnMainThread(path));

		static string GetClassDiagramCanvasOnMainThread(string path)
		{
			var view = string.IsNullOrEmpty(path)
				? SD.Workbench.ActiveViewContent
				: SD.FileService.GetOpenFile(FileName.Create(path));
			// The Class Diagram extension's document editor; its content renders asynchronously (success=false until then).
			if (view is not ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView editorView
				|| editorView.Content.ToolWindowType.FullName != "ICSharpCode.ClassDiagram.ClassDiagramEditor")
				return JsonSerializer.Serialize(new { success = false, error = "The active view is not a Class Diagram." });
			var root = editorView.Content.Root as DependencyObject;
			var canvas = FindLogicalDescendants<Canvas>(root).FirstOrDefault();
			var status = FindLogicalDescendants<TextBlock>(root)
				.Select(item => item.Text)
				.FirstOrDefault(text => text?.Contains(" types,", StringComparison.Ordinal) == true);
			var routes = canvas?.Children.OfType<System.Windows.Shapes.Polyline>()
				.Where(route => Equals(route.Tag, "ClassDiagramRoute")).ToArray()
				?? Array.Empty<System.Windows.Shapes.Polyline>();
			var cards = canvas?.Children.OfType<Border>().ToArray() ?? Array.Empty<Border>();
			var buttons = FindLogicalDescendants<Button>(root).ToArray();
			var dependencies = FindLogicalDescendants<CheckBox>(root).FirstOrDefault(checkBox =>
				string.Equals(checkBox.ToolTip as string, "Dependencies", StringComparison.Ordinal));
			bool IsAxisAligned(Point first, Point second) =>
				Math.Abs(first.X - second.X) < 0.01 || Math.Abs(first.Y - second.Y) < 0.01;
			bool IsOnCardBoundary(Point point) => cards.Any(card => {
				var left = Canvas.GetLeft(card);
				var top = Canvas.GetTop(card);
				var width = card.ActualWidth > 0 ? card.ActualWidth : card.DesiredSize.Width;
				var height = card.ActualHeight > 0 ? card.ActualHeight : card.DesiredSize.Height;
				var inside = point.X >= left - 0.01 && point.X <= left + width + 0.01
					&& point.Y >= top - 0.01 && point.Y <= top + height + 0.01;
				return inside && (Math.Abs(point.X - left) < 0.01 || Math.Abs(point.X - left - width) < 0.01
					|| Math.Abs(point.Y - top) < 0.01 || Math.Abs(point.Y - top - height) < 0.01);
			});
			return JsonSerializer.Serialize(new {
				success = canvas != null,
				cardCount = canvas?.Children.OfType<Border>().Count() ?? 0,
				fitToCanvasAvailable = buttons.Any(button => string.Equals(button.ToolTip as string, "Fit to canvas", StringComparison.Ordinal)),
				dependenciesChecked = dependencies?.IsChecked == true,
				routeCount = routes.Length,
				allRoutesOrthogonal = routes.All(route => route.Points.Cast<Point>().Zip(route.Points.Cast<Point>().Skip(1))
					.All(segment => IsAxisAligned(segment.First, segment.Second))),
				allRouteEndpointsOnCardBoundaries = routes.All(route => route.Points.Count >= 2
					&& IsOnCardBoundary(route.Points[0]) && IsOnCardBoundary(route.Points[^1])),
				bentRouteCount = routes.Count(route => route.Points.Count > 2),
				routePoints = routes.Select(route => route.Points.Cast<Point>().Select(point => new { point.X, point.Y }).ToArray()).ToArray(),
				cardBounds = cards.Select(card => new {
					left = Canvas.GetLeft(card), top = Canvas.GetTop(card),
					width = card.ActualWidth > 0 ? card.ActualWidth : card.DesiredSize.Width,
					height = card.ActualHeight > 0 ? card.ActualHeight : card.DesiredSize.Height
				}).ToArray(),
				visualCount = canvas?.Children.Count ?? 0,
				status
			});
		}

		static IEnumerable<T> FindLogicalDescendants<T>(DependencyObject root) where T : DependencyObject
		{
			if (root == null)
				yield break;
			foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) {
				if (child is T match)
					yield return match;
				foreach (var descendant in FindLogicalDescendants<T>(child))
					yield return descendant;
			}
		}

		static IProject FindProjectByName(string projectName)
			=> SD.ProjectService.CurrentSolution?.Projects.FirstOrDefault(p => string.Equals(p.Name, projectName, StringComparison.OrdinalIgnoreCase));
	}
}
