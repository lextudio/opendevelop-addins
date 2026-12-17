using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Editor;
using ICSharpCode.UnitTesting;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>
	/// The od.code-coverage.* DevFlow actions the add-in's integration tests drive. They lived in the IDE's own action
	/// class, reaching this assembly by reflection, until the add-in moved out of the OpenDevelop repository; DevFlow finds
	/// them here once the add-in is loaded (its startup command loads it).
	/// </summary>
	public static class CodeCoverageDevFlowActions
	{
		[DevFlowAction("od.code-coverage.status", Description = "Check whether the CodeCoverage addin is loaded")]
		public static string GetStatus() => JsonSerializer.Serialize(new { available = true });

		[DevFlowAction("od.code-coverage.run", Description = "Run all tests in the open solution with code coverage (AltCover) and wait for results to appear")]
		public static async Task<string> RunAsync(int timeoutSeconds = 180)
		{
			// DevFlow invokes actions off the UI thread; the test service, the command and the results all belong to it.
			string error = await SD.MainThread.InvokeAsync(() => {
				var testService = SD.GetService<ITestService>();
				if (testService == null)
					return "ITestService not available.";
				if (testService.OpenSolution == null)
					return "No test solution open.";
				// What Analysis > Test > Run All Tests with Code Coverage runs.
				CodeCoverageTestRun.RunTestsWithCoverageAsync(new ITest[] { testService.OpenSolution });
				return null;
			});
			if (error != null)
				return JsonSerializer.Serialize(new { started = false, error });

			// The command clears old results before adding the new one, so the result count is no completion signal; await
			// the prepare/run/collect task the command exposes instead.
			var coverageTask = CodeCoverageTestRun.CurrentRunTask;
			if (coverageTask == null)
				return JsonSerializer.Serialize(new { started = false, error = "Code coverage run task was not available." });

			var timeoutTask = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds));
			bool completed = await Task.WhenAny(coverageTask, timeoutTask) == coverageTask;
			if (completed)
				await coverageTask;

			int resultCount = await SD.MainThread.InvokeAsync(() => CodeCoverageService.Results.Length);
			return JsonSerializer.Serialize(new {
				started = true,
				completed,
				timedOut = !completed,
				resultCount
			});
		}

		[DevFlowAction("od.code-coverage.results", Description = "Get a summary of the current code coverage results (one entry per instrumented module)")]
		public static Task<string> GetResults() => SD.MainThread.InvokeAsync(GetResultsOnMainThread);

		static string GetResultsOnMainThread()
		{
			var modules = new List<object>();
			foreach (var result in CodeCoverageService.Results) {
				foreach (var module in result.Modules) {
					modules.Add(new {
						name = module.Name,
						methodCount = module.Methods.Count,
						visitedCodeLength = module.GetVisitedCodeLength(),
						unvisitedCodeLength = module.GetUnvisitedCodeLength(),
						branchCoveragePercent = module.GetVisitedBranchCoverage()
					});
				}
			}
			return JsonSerializer.Serialize(new { available = true, highlighted = CodeCoverageService.CodeCoverageHighlighted, modules = modules.ToArray() });
		}

		[DevFlowAction("od.code-coverage.editor-markers", Description = "Inspect code-coverage text markers in the active AvalonEdit document")]
		public static Task<string> GetEditorMarkers() => SD.MainThread.InvokeAsync(GetEditorMarkersOnMainThread);

		static string GetEditorMarkersOnMainThread()
		{
			var view = SD.Workbench.ActiveViewContent;
			var editor = view?.GetService<ITextEditor>();
			var markerService = editor?.Document?.GetService(typeof(ITextMarkerService)) as ITextMarkerService;
			var markers = markerService?.TextMarkers.Where(marker => (marker.Tag as Type) == typeof(CodeCoverageHighlighter)).ToArray()
				?? Array.Empty<ITextMarker>();
			return JsonSerializer.Serialize(new {
				fileName = view?.PrimaryFileName?.ToString(),
				markerServiceAvailable = markerService != null,
				markerCount = markers.Length,
				coloredMarkerCount = markers.Count(marker => marker.BackgroundColor.HasValue)
			});
		}

		[DevFlowAction("od.code-coverage.clear", Description = "Clear the current code coverage results")]
		public static Task<string> Clear() => SD.MainThread.InvokeAsync(() => {
			CodeCoverageService.ClearResults();
			return JsonSerializer.Serialize(new { success = true });
		});
	}
}
