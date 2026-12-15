using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.ContainerManager
{
	[Contribution]
	public sealed class AddContainerSupportCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Add Container Support...") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = ActivationConstraint.ActiveProjectCapability("AspNetCore"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			var workspaces = Extensibility.Workspaces();
			var project = await workspaces.GetActiveProjectAsync(context, cancellationToken);
			if (project == null || !project.Capabilities.Contains("AspNetCore")) return;
			var path = Path.Combine(Path.GetDirectoryName(project.Path)!, "Dockerfile");
			if (File.Exists(path)) {
				await Extensibility.Documents().OpenDocumentAsync(path, cancellationToken);
				return;
			}
			var solution = await workspaces.GetSolutionAsync(cancellationToken);
			string contextDirectory = solution == null ? Path.GetDirectoryName(project.Path)! : Path.GetDirectoryName(solution.Path)!;
			if (!DockerfileTemplate.TryCreate(contextDirectory, project.Path, project.AssemblyName, project.TargetFrameworks, out var contents)) {
				await shell.ShowPromptAsync("A supported .NET target framework is needed to create a Dockerfile.", PromptOptions.WarningConfirm, cancellationToken);
				return;
			}
			await workspaces.UpdateAsync(batch => batch.CreateFile(project.Path, path, contents), cancellationToken);
			await Extensibility.Documents().OpenDocumentAsync(path, cancellationToken);
		}
	}

	[Contribution]
	public sealed class OpenContainersFromDockerfileCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Open Container Manager") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerFileContextMenu],
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveSelectionFileName, "(?i)^dockerfile$"),
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<ContainersToolWindow>(activate: true, cancellationToken);
	}

	internal static class DockerfileTemplate
	{
		internal static bool TryCreate(string contextDirectory, string projectPath, string assemblyName, System.Collections.Generic.IReadOnlyList<string> frameworks, out string contents)
		{
			contents = "";
			var framework = frameworks.Select(f => Regex.Match(f, @"^net(\d+)\.(\d+)$"))
				.FirstOrDefault(m => m.Success && int.Parse(m.Groups[1].Value) >= 8);
			if (framework == null || string.IsNullOrWhiteSpace(assemblyName)) return false;
			string version = framework.Groups[1].Value + "." + framework.Groups[2].Value;
			string relativePath = Path.GetRelativePath(contextDirectory, projectPath).Replace('\\', '/');
			if (relativePath == ".." || relativePath.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relativePath)) return false;
			string project = JsonSerializer.Serialize(relativePath);
			string dll = JsonSerializer.Serialize(assemblyName + ".dll");
			contents = $"FROM mcr.microsoft.com/dotnet/sdk:{version} AS build\nWORKDIR /src\nCOPY . .\nRUN [\"dotnet\", \"publish\", {project}, \"-c\", \"Release\", \"-f\", \"{framework.Value}\", \"-o\", \"/app/publish\"]\n\nFROM mcr.microsoft.com/dotnet/aspnet:{version}\nWORKDIR /app\nCOPY --from=build /app/publish .\nEXPOSE 8080\nENTRYPOINT [\"dotnet\", {dll}]\n";
			return true;
		}
	}
}
