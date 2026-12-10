using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.UnitTesting;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>
	/// Code coverage, written against OpenDevelop.Extensibility. It runs in the IDE's process and uses the unit testing
	/// extension's <see cref="ITestService"/> contract; its Run with Code Coverage commands join the IDE's test menus.
	/// </summary>
	[Contribution]
	public sealed class CodeCoverageExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.CodeCoverage", new Version(1, 0), "Matt Ward", "CodeCoverage AddIn",
				"Code Coverage AddIn for SharpDevelop using AltCover"),
			RequiresInProcessHosting = true,
		};

		internal static ActivationConstraint SolutionOpen { get; } = ActivationConstraint.SolutionState(SolutionState.Exists);

		/// <summary>The Code Coverage pad's toolbar, which <see cref="CodeCoverageControl"/> builds.</summary>
		internal static CommandPlacement PadToolBar { get; } = CommandPlacement.PadToolBar("CodeCoveragePad");
		internal static CommandPlacement DisplayOptions { get; } = CommandPlacement.ToolBarDropDown(PadToolBar, "CodeCoveragePadDisplayOptions",
			"${res:ICSharpCode.CodeCoverage.DisplayOptions}", "Icons.16x16.Options", order: 20, separatorBefore: true);

		internal const string CoverageTitle = "${res:ICSharpCode.UnitTesting.CodeCoverage}";
		internal const string RunIcon = "CodeCoverage.Icons.16x16.Run";

		[Contribution]
		public static HostContribution Pad { get; } = HostContribution.Pad(typeof(CodeCoveragePad), CoverageTitle,
			OpenDevelop.Extensibility.ToolWindows.ToolWindowPlacement.Bottom, icon: "CodeCoverage.Icons.16x16.Pad", category: "Tools", hidden: true);
		[Contribution]
		public static HostContribution ProjectOptions { get; } = HostContribution.ProjectOptionsPanel(typeof(CodeCoverageProjectOptionsPanel), CoverageTitle);

		// The pad toolbar's toggles (ToggleCodeCoverageCommand, ShowVisitCountCommand, ShowSourceCodeCommand) and the Run
		// with Code Coverage commands (RunAllTestsWithCodeCoverageCommand.cs) are [Contribution] Commands.
	}

	/// <summary>Tools &gt; Options &gt; Tools &gt; Code Coverage: the colours of covered and uncovered code.</summary>
	[Contribution]
	public sealed class CodeCoverageOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new(CodeCoverageExtension.CoverageTitle) {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateOptionsPageAsync(() => new CodeCoverageOptionsPanel(), panel => panel.SaveOptions(), cancellationToken);
	}

	/// <summary>
	/// Asks for the coverage lenses again after a coverage run, and adds Run with Coverage to the test lens's menu (UnitTesting
	/// cannot reference this add-in).
	/// </summary>
	[Contribution]
	public sealed class CodeCoverageStartupCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load Code Coverage") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				TestLensMenuContributors.Register(new RunTestWithCoverageMenuContributor());
				CodeCoverageService.ResultsChanged += (_, _) => Extensibility.Editor().InvalidateCodeLenses<CodeCoverageCodeLensProvider>();
			});
	}
}
