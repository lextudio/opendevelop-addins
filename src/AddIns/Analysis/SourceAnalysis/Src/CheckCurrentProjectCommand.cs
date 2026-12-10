// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Commands;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.SourceAnalysis
{
	/// <summary>Rebuilds the current project with StyleCop: the Analysis menu's item.</summary>
	[Contribution]
	public class CheckCurrentProjectCommand : Command
	{
		/// <summary>A project is current and no build is running.</summary>
		protected static ActivationConstraint CanCheck { get; } = ActivationConstraint.ClientContext(ClientContextKey.Project.Language, ".")
			& !ActivationConstraint.ClientContext(ClientContextKey.Solution.IsBuilding, "^true$");

		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.SourceAnalysis.CheckProjectWithStyleCop}") {
			Placements = [CommandPlacement.KnownPlacements.AnalysisMenu],
			EnabledWhen = CanCheck,
		};

		public sealed override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => new StyleCopBuild().Run());

		/// <summary>The IDE's project build, which saves the files and offers to stop the debugger first.</summary>
		sealed class StyleCopBuild : BuildProject
		{
			public override async void StartBuild()
			{
				var options = new BuildOptions(BuildTarget.Rebuild);
				options.TargetForDependencies = BuildTarget.Build;
				options.ProjectAdditionalProperties["RunSourceAnalysis"] = "true";
				options.ProjectAdditionalProperties["StyleCopFile"] = StyleCopWrapper.FindStyleCopPath() ?? string.Empty;
				options.ProjectAdditionalProperties["CustomAfterMicrosoftCommonTargets"] = Path.Combine(
					Path.GetDirectoryName(typeof(StyleCopBuild).Assembly.Location), "SharpDevelop.SourceAnalysis.targets");
				CallbackMethod(await SD.BuildService.BuildAsync(this.ProjectToBuild, options));
			}
		}
	}

	/// <summary>The same command on a project in the Project Browser, under the shorter name that fits there.</summary>
	[Contribution]
	public sealed class CheckProjectNodeCommand : CheckCurrentProjectCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:AddIns.SourceAnalysis.CheckWithStyleCop}") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			InsertAfter = "AddSeparator",
			InsertBefore = "PropertiesSeparator",
			EnabledWhen = CanCheck,
		};
	}
}
