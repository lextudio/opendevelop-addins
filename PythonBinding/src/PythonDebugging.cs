// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// Debug > Debug Python File: runs the active Python file under debugpy, in the IDE's debugger (breakpoints, stepping,
	/// Call Stack, Locals, Watch). The interpreter is the file's virtual environment, else python3 on the PATH; debugpy must
	/// be installed in it.
	/// </summary>
	[Contribution]
	public sealed class DebugPythonFileCommand : Command
	{
		public const string DebugpyHelpUrl = "https://github.com/microsoft/debugpy";

		public override CommandConfiguration CommandConfiguration => new("Debug Python File") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu, CommandPlacement.KnownPlacements.EditorContextMenu],
			EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, PythonLanguage.PathPattern),
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, PythonLanguage.PathPattern),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? file = await context.GetActiveDocumentPathAsync(cancellationToken);
			if (string.IsNullOrEmpty(file) || !file.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
				return;
			await StartAsync(Extensibility, file, cancellationToken);
		}

		/// <summary>Saves the file and starts it under debugpy; a missing interpreter or debugpy is said in a message.</summary>
		public static async Task StartAsync(OpenDevelopExtensibility extensibility, string file, CancellationToken cancellationToken)
		{
			await extensibility.Documents().SaveDocumentAsync(file, cancellationToken);
			string? python = PythonInterpreterLocator.Locate(file);
			if (python == null) {
				await extensibility.Shell().ShowPromptAsync("No Python interpreter was found to debug " + Path.GetFileName(file)
					+ ". Create a virtual environment beside it (\"uv venv\"), or put python3 on the PATH.", PromptOptions.OK, cancellationToken);
				return;
			}
			try {
				await extensibility.Shell().StartDebugAdapterAsync(CreateLaunch(python, file), cancellationToken);
			} catch (InvalidOperationException ex) {
				string message = ex.Message;
				if (message.Contains("debugpy", StringComparison.OrdinalIgnoreCase) || message.Contains("No module", StringComparison.Ordinal)
					|| message.Contains("ended", StringComparison.OrdinalIgnoreCase))
					message += "\n\nDebugging Python needs debugpy in " + python + " (\"uv pip install debugpy\" or \"python -m pip install debugpy\"); see " + DebugpyHelpUrl + ".";
				await extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
			}
		}

		/// <summary>debugpy's adapter, started with <paramref name="python"/>, launching <paramref name="file"/>.</summary>
		public static DebugAdapterLaunch CreateLaunch(string python, string file)
		{
			string folder = Path.GetDirectoryName(file)!;
			var configuration = new JsonObject {
				["type"] = "python",
				["program"] = file,
				["cwd"] = folder,
				["python"] = new JsonArray(python),
				["console"] = "internalConsole",
				["justMyCode"] = true,
				["redirectOutput"] = true,
			};
			return new DebugAdapterLaunch("Python: " + Path.GetFileName(file), python, ["-m", "debugpy.adapter"], configuration.ToJsonString()) {
				AdapterId = "python",
				WorkingDirectory = folder,
				Environment = new Dictionary<string, string> { ["PYTHONUNBUFFERED"] = "1" },
				BreakpointExtensions = [".py"],
			};
		}
	}

	/// <summary>
	/// Finds the Python to run a file with: OD_PYTHON_BIN, else the nearest virtual environment (.venv or venv) in the file's
	/// folder or above, else VIRTUAL_ENV, else python3 (python on Windows) on the PATH or in the usual folders.
	/// </summary>
	public static class PythonInterpreterLocator
	{
		public const string OverrideVariable = "OD_PYTHON_BIN";

		public static string? Locate(string file)
			=> Locate(file, Environment.GetEnvironmentVariable(OverrideVariable), Environment.GetEnvironmentVariable("VIRTUAL_ENV"),
				ToolLocator.SearchFolders().ToArray(), OperatingSystem.IsWindows());

		public static string? Locate(string file, string? overridePath, string? virtualEnv, IReadOnlyList<string> folders, bool isWindows)
		{
			if (!string.IsNullOrWhiteSpace(overridePath))
				return File.Exists(overridePath) ? Path.GetFullPath(overridePath) : null;
			for (var folder = Path.GetDirectoryName(Path.GetFullPath(file)); folder != null; folder = Path.GetDirectoryName(folder)) {
				foreach (string name in new[] { ".venv", "venv" }) {
					string? python = InEnvironment(Path.Combine(folder, name), isWindows);
					if (python != null)
						return python;
				}
			}
			if (!string.IsNullOrWhiteSpace(virtualEnv) && InEnvironment(virtualEnv, isWindows) is { } active)
				return active;
			foreach (string name in isWindows ? new[] { "python.exe", "py.exe" } : new[] { "python3", "python" }) {
				string? found = folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
				if (found != null)
					return found;
			}
			return null;
		}

		static string? InEnvironment(string environment, bool isWindows)
		{
			string python = isWindows ? Path.Combine(environment, "Scripts", "python.exe") : Path.Combine(environment, "bin", "python");
			return File.Exists(python) ? python : null;
		}
	}
}
