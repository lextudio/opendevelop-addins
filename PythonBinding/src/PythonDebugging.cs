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
			EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.py$"),
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.py$"),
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
			var settings = await PythonSettings.ReadAsync(extensibility, cancellationToken);
			string? python = await PythonSettings.FindInterpreterAsync(extensibility, settings, file, cancellationToken);
			if (python == null)
				return;
			await StartAdapterAsync(extensibility, python, CreateLaunch(python, file, settings), cancellationToken);
		}

		/// <summary>Starts debugpy's adapter; a refusal is shown with how to install debugpy.</summary>
		internal static async Task StartAdapterAsync(OpenDevelopExtensibility extensibility, string python, DebugAdapterLaunch launch, CancellationToken cancellationToken)
		{
			try {
				await extensibility.Shell().StartDebugAdapterAsync(launch, cancellationToken);
			} catch (InvalidOperationException ex) {
				string message = ex.Message;
				if (message.Contains("debugpy", StringComparison.OrdinalIgnoreCase) || message.Contains("No module", StringComparison.Ordinal)
					|| message.Contains("ended", StringComparison.OrdinalIgnoreCase))
					message += "\n\nDebugging Python needs debugpy in " + python + " (\"uv pip install debugpy\" or \"python -m pip install debugpy\"); see " + DebugpyHelpUrl + ".";
				await extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
			}
		}

		/// <summary>
		/// debugpy's adapter, started with <paramref name="python"/>, launching <paramref name="file"/> in
		/// <paramref name="workingDirectory"/> (the file's folder by default) with <paramref name="environment"/> added.
		/// </summary>
		public static DebugAdapterLaunch CreateLaunch(string python, string file, PythonSettings? settings = null, string? workingDirectory = null,
			IReadOnlyDictionary<string, string>? environment = null)
		{
			settings ??= PythonSettings.Defaults;
			string folder = workingDirectory ?? Path.GetDirectoryName(file)!;
			var arguments = new JsonArray();
			foreach (string argument in CommandLine.Split(settings.Arguments))
				arguments.Add(argument);
			var configuration = new JsonObject {
				["type"] = "python",
				["program"] = file,
				["args"] = arguments,
				["cwd"] = folder,
				["python"] = new JsonArray(python),
				["console"] = settings.Console,
				["justMyCode"] = settings.JustMyCode,
				// In the Output pad only when the program does not run in the terminal, which shows it already.
				["redirectOutput"] = settings.Console == PythonSettings.OutputConsole,
			};
			if (environment is { Count: > 0 }) {
				var env = new JsonObject();
				foreach (var (name, value) in environment)
					env[name] = value;
				configuration["env"] = env;
			}
			return new DebugAdapterLaunch("Python: " + Path.GetFileName(file), python, ["-m", "debugpy.adapter"], configuration.ToJsonString()) {
				AdapterId = "python",
				WorkingDirectory = folder,
				Environment = new Dictionary<string, string> { ["PYTHONUNBUFFERED"] = "1" },
				BreakpointExtensions = [".py"],
			};
		}
	}

	/// <summary>
	/// Debug > Attach to debugpy...: attaches the IDE's debugger to a Python program started with
	/// <c>python -m debugpy --listen 5678 app.py</c> (or <c>debugpy.listen()</c>), on this machine or another.
	/// </summary>
	[Contribution]
	public sealed class AttachToDebugpyCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Attach to debugpy...") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu],
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? address = await Extensibility.Shell().ShowPromptAsync(
				"The address debugpy listens on (python -m debugpy --listen 5678 app.py), as host:port or a port:",
				new InputPromptOptions {
					DefaultText = "localhost:5678",
					ValidationCallback = (text, ct) => Task.FromResult(TryParseAddress(text, out _, out _) ? null : "Enter host:port, such as localhost:5678, or a port."),
				}, cancellationToken);
			if (address == null || !TryParseAddress(address, out string host, out int port))
				return;
			string? file = await context.GetActiveDocumentPathAsync(cancellationToken);
			var settings = await PythonSettings.ReadAsync(Extensibility, cancellationToken);
			string? python = await PythonSettings.FindInterpreterAsync(Extensibility, settings, file ?? Path.Combine(Environment.CurrentDirectory, "app.py"), cancellationToken);
			if (python == null)
				return;
			await DebugPythonFileCommand.StartAdapterAsync(Extensibility, python, CreateAttach(python, host, port, settings), cancellationToken);
		}

		/// <summary>host:port, or a port alone for localhost.</summary>
		public static bool TryParseAddress(string? text, out string host, out int port)
		{
			host = "localhost";
			port = 0;
			text = text?.Trim();
			if (string.IsNullOrEmpty(text))
				return false;
			int colon = text.LastIndexOf(':');
			string portText = colon < 0 ? text : text[(colon + 1)..];
			if (colon > 0)
				host = text[..colon].Trim('[', ']');
			else if (colon == 0)
				return false;
			return host.Length > 0 && int.TryParse(portText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port)
				&& port is > 0 and <= 65535;
		}

		/// <summary>debugpy's adapter, started with <paramref name="python"/>, attaching to a listening debugpy.</summary>
		public static DebugAdapterLaunch CreateAttach(string python, string host, int port, PythonSettings? settings = null)
		{
			var configuration = new JsonObject {
				["type"] = "python",
				["connect"] = new JsonObject { ["host"] = host, ["port"] = port },
				["justMyCode"] = (settings ?? PythonSettings.Defaults).JustMyCode,
			};
			return new DebugAdapterLaunch("Python: attach " + host + ":" + port, python, ["-m", "debugpy.adapter"], configuration.ToJsonString()) {
				Request = "attach",
				AdapterId = "python",
				BreakpointExtensions = [".py"],
			};
		}
	}

	/// <summary>
	/// Run Python File (Debug menu, editor context menu): runs the active file in the integrated terminal with the
	/// interpreter and arguments the debugger would use, without debugging.
	/// </summary>
	[Contribution]
	public sealed class RunPythonFileCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Run Python File") {
			Placements = [CommandPlacement.KnownPlacements.DebugMenu, CommandPlacement.KnownPlacements.EditorContextMenu],
			EnabledWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.py$"),
			VisibleWhen = ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.py$"),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? file = await context.GetActiveDocumentPathAsync(cancellationToken);
			if (string.IsNullOrEmpty(file) || !file.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
				return;
			await Extensibility.Documents().SaveDocumentAsync(file, cancellationToken);
			var settings = await PythonSettings.ReadAsync(Extensibility, cancellationToken);
			string? python = await PythonSettings.FindInterpreterAsync(Extensibility, settings, file, cancellationToken);
			if (python != null)
				await Extensibility.Shell().OpenTerminalAsync(CreateRequest(python, file, settings), cancellationToken);
		}

		/// <summary>The terminal program: <c>python -u file args</c> in the file's folder, one terminal per file.</summary>
		public static TerminalRequest CreateRequest(string python, string file, PythonSettings? settings = null, string? workingDirectory = null,
			IReadOnlyDictionary<string, string>? environment = null)
		{
			var arguments = new List<string> { "-u", file };
			arguments.AddRange(CommandLine.Split((settings ?? PythonSettings.Defaults).Arguments));
			return new TerminalRequest(python, arguments, workingDirectory ?? Path.GetDirectoryName(file)!, "Python: " + Path.GetFileName(file), "PythonBinding.Run:" + file) {
				Environment = environment is { Count: > 0 } ? environment : null,
			};
		}
	}

	/// <summary>
	/// Finds the Python to run a file with: OD_PYTHON_BIN, else the interpreter chosen in Options, else the nearest virtual environment (.venv or venv) in the file's
	/// folder or above, else VIRTUAL_ENV, else python3 (python on Windows) on the PATH or in the usual folders.
	/// </summary>
	public static class PythonInterpreterLocator
	{
		public const string OverrideVariable = "OD_PYTHON_BIN";

		/// <summary>OD_PYTHON_BIN, else <paramref name="configured"/> (the Options setting), as the only candidate when set.</summary>
		public static string? Locate(string file, string? configured = null)
		{
			string? overridePath = Environment.GetEnvironmentVariable(OverrideVariable);
			if (string.IsNullOrWhiteSpace(overridePath))
				overridePath = configured;
			return Locate(file, overridePath, Environment.GetEnvironmentVariable("VIRTUAL_ENV"), ToolLocator.SearchFolders().ToArray(), OperatingSystem.IsWindows());
		}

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
