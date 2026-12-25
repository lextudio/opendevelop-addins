// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// DevFlow actions of the add-in, for automated tests.

using System.Collections.Generic;
using System.Text.Json;

using ICSharpCode.SharpDevelop;

using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.StrideGameStudio
{
	[DevFlowUIThread]
	public static class StrideGameStudioDevFlowActions
	{
		[DevFlowAction("od.stride.scene-status", Description = "The state of the Stride scene or prefab editor opened last")]
		public static string SceneStatus()
			=> JsonSerializer.Serialize(StrideGameView.Current?.Describe() ?? new Dictionary<string, object> { ["running"] = false });

		[DevFlowAction("od.stride.click", Description = "Left-click a point of the scene editor opened last; x and y are fractions of the view's size")]
		public static string Click(double x, double y)
			=> JsonSerializer.Serialize(new { success = StrideGameView.Current?.Click(x, y) ?? false });

		[DevFlowAction("od.stride.ensure-launcher", Description = "Resolve (or generate) the startable launcher project for the open Stride game solution and make it the startup project, so od.run-project can run the game")]
		public static string EnsureLauncher()
		{
			var result = StrideLauncherService.EnsureLauncher(SD.ProjectService.CurrentSolution);
			return JsonSerializer.Serialize(new {
				success = result.Success,
				status = result.Status,
				gameProjectName = result.GameProjectName,
				launcherProjectName = result.LauncherProjectName,
				launcherProjectPath = result.LauncherProjectPath,
				generated = result.Generated,
				addedToSolution = result.AddedToSolution,
				setAsStartupProject = result.SetAsStartupProject,
				error = result.Error
			});
		}
	}
}