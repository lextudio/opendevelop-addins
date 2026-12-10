using System;
using OpenDevelop.Extensibility;

namespace ICSharpCode.SourceAnalysis
{
	/// <summary>StyleCop analysis, written against OpenDevelop.Extensibility: its options pages and the Check commands.</summary>
	[Contribution]
	public sealed class SourceAnalysisExtension : Extension
	{
		const string Title = "${res:AddIns.SourceAnalysis.Title}";

		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.SourceAnalysis", new Version(1, 0), "Matt Everson", "SourceAnalysis",
				"Integrates StyleCop code analysis"),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static HostContribution ProjectOptions { get; } = HostContribution.ProjectOptionsPanel(typeof(AnalysisProjectOptionsPanel), Title);

		[Contribution]
		public static HostContribution Options { get; } = HostContribution.OptionsPanel(typeof(AnalysisIdeOptionsPanel), Title, OptionsCategory.Tools);
	}
}
