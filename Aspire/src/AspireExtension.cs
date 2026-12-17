using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Views;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.Aspire
{
	[Contribution]
	public sealed class AspireExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.Aspire", new Version(1, 0), "OpenDevelop", "Aspire",
				"Creates Aspire apps, adds Aspire to an open solution, runs the AppHost, and shows its resources with their state, logs, links and debugging."),
		};
	}

	/// <summary>Tools &gt; Aspire: shows the Aspire tool window.</summary>
	[Contribution]
	public sealed class ShowAspireCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Aspire...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<AspireToolWindow>(activate: true, cancellationToken);
	}

	/// <summary>Project menu: adds the clicked project to the solution's AppHost, which is created when there is none.</summary>
	[Contribution]
	public sealed class AddAspireToProjectCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Add Aspire Support...") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = ActivationConstraint.ActiveProjectCapability("AspNetCore"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var project = await Extensibility.Workspaces().GetActiveProjectAsync(context, cancellationToken);
			if (project != null)
				await AspireActions.ReportAsync(Extensibility, () => new AspireActions(Extensibility).AddSupportAsync(project.Path, null, cancellationToken), cancellationToken);
		}
	}

	/// <summary>Solution menu: the same, with every project that can run offered and checked.</summary>
	[Contribution]
	public sealed class AddAspireToSolutionCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Add Aspire Support...") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerSolutionContextMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> AspireActions.ReportAsync(Extensibility, () => new AspireActions(Extensibility).AddSupportAsync(null, null, cancellationToken), cancellationToken);
	}

	/// <summary>File menu: a new Aspire solution.</summary>
	[Contribution]
	public sealed class NewAspireAppCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("New Aspire App...") {
			Placements = [CommandPlacement.KnownPlacements.FileMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> AspireActions.ReportAsync(Extensibility, () => new AspireActions(Extensibility).NewAppAsync(null, cancellationToken), cancellationToken);
	}

	[Contribution]
	public sealed class AspireToolWindow : ToolWindow
	{
		AspireData? data;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Aspire") {
			Placement = ToolWindowPlacement.Bottom,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data?.Dispose();
			data = new AspireData(Extensibility);
			_ = data.StartAsync();
			return Task.FromResult(new RemoteUserControl(data, AspireXaml.Load("AspireView.xaml")));
		}

		public override void Dispose()
		{
			data?.Dispose();
			data = null;
			base.Dispose();
		}
	}

	static class AspireXaml
	{
		public static string Load(string name)
		{
			using var stream = typeof(AspireXaml).Assembly.GetManifestResourceStream("ICSharpCode.Aspire." + name)
				?? throw new InvalidOperationException("Not embedded: " + name);
			using var reader = new StreamReader(stream);
			return reader.ReadToEnd();
		}
	}
}
