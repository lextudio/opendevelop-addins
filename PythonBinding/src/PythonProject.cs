// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Projects;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// Python projects (<c>.pyproj</c> with <c>Sdk="OpenDevelop.Python.Sdk"</c>), loaded the way Visual Studio's Common Project System
	/// loads SDK projects: as plain MSBuild projects whose SDK, shipped in this add-in's <c>Sdks</c> folder, gives their items and
	/// properties, and whose F5 is <see cref="PythonProjectLauncher"/>.
	/// </summary>
	public static class PythonProject
	{
		/// <summary>The SDK a Python project names.</summary>
		public const string SdkName = "OpenDevelop.Python.Sdk";

		/// <summary>Python Tools for Visual Studio's project type, so that solutions written by either IDE agree.</summary>
		public static readonly Guid ProjectTypeGuid = new("{888888A0-9F3D-457C-B088-3A5042F75D52}");

		[Contribution]
		public static ProjectLanguage Language { get; } = new("Python", "Python project files", ProjectTypeGuid, ".pyproj", ".py") {
			// The Projects pad's glyph: the Visual Studio image library's Python one, which the IDE ships.
			ProjectIcon = "Icons.16x16.PythonPackage",
			// A folder with a pyproject.toml opens as a folder workspace (File > Open > Folder), for ty and Ruff.
			FolderMarkers = ["pyproject.toml"],
			// ... and can get a .pyproj (Switch Views), so it also opens as a project; pyproject.toml stays what the tools read.
			FolderProjectFile = new(SdkName, "pyproject.toml"),
		};

		/// <summary>The New Project dialog's Python templates (<c>dotnet new</c> templates beside the add-in).</summary>
		[Contribution]
		public static Templates ProjectTemplates { get; } = new("OpenDevelop.PythonBinding", "Templates");

		/// <summary>The project properties a run reads (Python Tools for Visual Studio's names).</summary>
		public static readonly IReadOnlyList<string> PropertyNames = ["StartupFile", "WorkingDirectory", "CommandLineArguments", "InterpreterPath", "SearchPath"];
	}

	/// <summary>What F5 or Ctrl+F5 on a Python project runs, from the project's properties.</summary>
	/// <param name="StartupFile">The full path of the file to run.</param>
	/// <param name="WorkingDirectory">The full path of the folder it runs in.</param>
	/// <param name="Interpreter">The project's own interpreter (full path); null for the one Options or the environment gives.</param>
	/// <param name="Arguments">The program's arguments, as one command line.</param>
	/// <param name="Environment">PYTHONPATH from the project's search paths; empty when it has none.</param>
	public sealed record PythonProjectRun(string StartupFile, string WorkingDirectory, string? Interpreter, string Arguments,
		IReadOnlyDictionary<string, string> Environment)
	{
		/// <summary>The run of <paramref name="projectPath"/>; null with the reason in <paramref name="error"/> when it names no file that exists.</summary>
		public static PythonProjectRun? From(string projectPath, IReadOnlyDictionary<string, string?> properties, out string? error)
		{
			string folder = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
			string? Get(string name) => properties.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
			string Full(string path) => Path.GetFullPath(Path.Combine(folder, path));
			error = null;
			if (Get("StartupFile") is not { } startup) {
				error = Path.GetFileName(projectPath) + " names no startup file: set <StartupFile> to the .py file to run.";
				return null;
			}
			string file = Full(startup);
			if (!File.Exists(file)) {
				error = "The startup file of " + Path.GetFileName(projectPath) + " does not exist: " + file;
				return null;
			}
			string workingDirectory = Get("WorkingDirectory") is { } directory ? Full(directory) : folder;
			if (!Directory.Exists(workingDirectory)) {
				error = "The working directory of " + Path.GetFileName(projectPath) + " does not exist: " + workingDirectory;
				return null;
			}
			string? interpreter = Get("InterpreterPath") is { } python ? Full(python) : null;
			var searchPaths = (Get("SearchPath") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Full).ToArray();
			var environment = new Dictionary<string, string>();
			if (searchPaths.Length > 0)
				environment["PYTHONPATH"] = string.Join(Path.PathSeparator, searchPaths);
			return new PythonProjectRun(file, workingDirectory, interpreter, Get("CommandLineArguments") ?? "", environment);
		}
	}

	/// <summary>F5 on a Python project debugs its startup file with debugpy; Ctrl+F5 runs it in the integrated terminal.</summary>
	[Contribution]
	public sealed class PythonProjectLauncher : ProjectLauncher
	{
		public override ProjectLauncherConfiguration ProjectLauncherConfiguration => new(PythonProject.SdkName);

		public override async Task<bool> LaunchAsync(ProjectLaunchContext context, CancellationToken cancellationToken)
		{
			var properties = await Extensibility.Workspaces().GetProjectPropertiesAsync(context.ProjectPath, PythonProject.PropertyNames, cancellationToken);
			if (PythonProjectRun.From(context.ProjectPath, properties, out string? error) is not { } run) {
				await Extensibility.Shell().ShowPromptAsync(error!, PromptOptions.OK, cancellationToken);
				return true;
			}
			var settings = await PythonSettings.ReadAsync(Extensibility, cancellationToken);
			// The project's arguments replace the ones Options gives single files.
			settings = settings with { Arguments = run.Arguments };
			string? python = await PythonSettings.FindInterpreterAsync(Extensibility, settings, run.StartupFile, run.Interpreter, context.ProjectPath, cancellationToken);
			if (python == null)
				return true;
			if (context.Debug)
				await DebugPythonFileCommand.StartAdapterAsync(Extensibility, python,
					DebugPythonFileCommand.CreateLaunch(python, run.StartupFile, settings, run.WorkingDirectory, run.Environment), cancellationToken);
			else
				await Extensibility.Shell().OpenTerminalAsync(
					RunPythonFileCommand.CreateRequest(python, run.StartupFile, settings, run.WorkingDirectory, run.Environment), cancellationToken);
			return true;
		}
	}
}
