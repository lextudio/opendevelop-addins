using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.SourceAnalysis
{
	/// <summary>StyleCop analysis, written against OpenDevelop.Extensibility: its options pages and the Check commands.</summary>
	[Contribution]
	public sealed class SourceAnalysisExtension : Extension
	{
		internal const string Title = "${res:AddIns.SourceAnalysis.Title}";

		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.SourceAnalysis", new Version(1, 0), "Matt Everson", "SourceAnalysis",
				"Integrates StyleCop code analysis"),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static HostContribution ProjectOptions { get; } = HostContribution.ProjectOptionsPanel(typeof(AnalysisProjectOptionsPanel), Title);
	}

	/// <summary>Tools &gt; Options &gt; Tools &gt; StyleCop: where StyleCop is. Its buttons act at once, so accepting the dialog stores nothing.</summary>
	[Contribution]
	public sealed class SourceAnalysisOptionsPage : OptionsPage
	{
		public override OptionsPageConfiguration OptionsPageConfiguration => new(SourceAnalysisExtension.Title) {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => new AnalysisIdeOptionsPanel(), cancellationToken);
	}
}
