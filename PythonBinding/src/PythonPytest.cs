using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Testing;
using OpenDevelop.Extensibility.Workspaces;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// The pytest tests of Python projects, and of folders opened as workspaces that have a pytest or Python project file, in
	/// the Unit Tests pad. pytest runs in the project's interpreter with the plugin
	/// <c>od_pytest</c> (beside the add-in), which writes what it collects and each result to a file this provider reads.
	/// </summary>
	[Contribution]
	public sealed class PytestTestProvider : TestProvider
	{
		public const string PluginModule = "od_pytest";
		public const string ReportVariable = "OD_PYTEST_REPORT";

		int subscribed;

		/// <summary>The folder workspaces whose tests were discovered, so that a save in one discovers them again.</summary>
		readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> folders = new(StringComparer.Ordinal);

		/// <summary>The files that make an opened folder one whose tests pytest finds.</summary>
		public static readonly IReadOnlyList<string> FolderMarkers = ["pyproject.toml", "pytest.ini", "conftest.py"];

		public override TestProviderConfiguration TestProviderConfiguration => new("pytest", ".pyproj") { FolderMarkers = FolderMarkers };

		public override async Task<IReadOnlyList<TestItem>> DiscoverTestsAsync(TestDiscoveryContext context, CancellationToken cancellationToken)
		{
			await SubscribeOnceAsync(cancellationToken);
			if (Directory.Exists(context.ProjectPath))
				folders.TryAdd(Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.ProjectPath)), 0);
			var run = await PytestRun.ForProjectAsync(Extensibility, context.ProjectPath, cancellationToken);
			string report = Path.Combine(Path.GetTempPath(), "od-pytest-" + Guid.NewGuid().ToString("N") + ".jsonl");
			try {
				var output = new StringBuilder();
				int exitCode = await run.RunAsync(["--collect-only", "-q"], report, line => { lock (output) output.AppendLine(line); }, cancellationToken);
				var records = PytestReport.Read(report);
				var items = PytestReport.Tree(run.Folder, records);
				if (items.Count == 0 && exitCode is not (0 or 5))
					throw new InvalidOperationException(PytestRun.Explain(run.Python, output.ToString(), records));
				return items;
			} finally {
				TryDelete(report);
			}
		}

		public override async Task RunTestsAsync(TestRunContext context, CancellationToken cancellationToken)
		{
			var run = await PytestRun.ForProjectAsync(Extensibility, context.ProjectPath, cancellationToken);
			string report = Path.Combine(Path.GetTempPath(), "od-pytest-" + Guid.NewGuid().ToString("N") + ".jsonl");
			File.WriteAllText(report, "");
			using var tail = new PytestReportTail(report);
			try {
				var arguments = new List<string> { "-q" };
				arguments.AddRange(context.TestIds);
				if (context.Debug) {
					await DebugPythonFileCommand.StartAdapterAsync(Extensibility, run.Python, run.CreateDebugLaunch(arguments, report), cancellationToken);
					// The debugger runs pytest; its last line says the session ended.
					while (!await tail.ForwardAsync(context.Results, cancellationToken))
						await Task.Delay(200, cancellationToken);
					return;
				}
				var lines = new List<string>();
				var running = run.RunAsync(arguments, report, line => { lock (lines) lines.Add(line); }, cancellationToken);
				while (!running.IsCompleted) {
					await ForwardOutputAsync(lines, context.Results, cancellationToken);
					await tail.ForwardAsync(context.Results, cancellationToken);
					await Task.WhenAny(running, Task.Delay(200, cancellationToken));
				}
				int exitCode = await running;
				await ForwardOutputAsync(lines, context.Results, cancellationToken);
				await tail.ForwardAsync(context.Results, cancellationToken);
				if (exitCode is not (0 or 1 or 5) && !tail.SawResult)
					throw new InvalidOperationException(PytestRun.Explain(run.Python, "", tail.Records));
			} finally {
				TryDelete(report);
			}
		}

		static async Task ForwardOutputAsync(List<string> lines, ITestResultSink sink, CancellationToken cancellationToken)
		{
			string[] pending;
			lock (lines) {
				pending = lines.ToArray();
				lines.Clear();
			}
			if (pending.Length > 0)
				await sink.OutputAsync(string.Concat(pending.Select(l => l + "\n")), cancellationToken);
		}

		/// <summary>A saved Python file may add or remove tests: the pad discovers its project's tests again.</summary>
		async Task SubscribeOnceAsync(CancellationToken cancellationToken)
		{
			if (Interlocked.Exchange(ref subscribed, 1) == 0)
				await Extensibility.Documents().SubscribeAsync(new SavedFiles(this), PythonLanguage.PathPattern, cancellationToken);
		}

		/// <summary>The discovered folder workspace that holds <paramref name="file"/> (the innermost), or null.</summary>
		internal string? FolderOf(string file)
		{
			string full = Path.GetFullPath(file);
			return folders.Keys.Where(f => full.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.Ordinal))
				.OrderByDescending(f => f.Length).FirstOrDefault();
		}

		sealed class SavedFiles(PytestTestProvider provider) : IDocumentEventsListener
		{
			public async Task SavedAsync(DocumentEventArgs e, CancellationToken cancellationToken)
			{
				if (string.IsNullOrEmpty(e.FilePath))
					return;
				var project = await PythonProjectInterpreter.ForFileAsync(provider.Extensibility, e.FilePath, cancellationToken);
				string? tests = project?.ProjectPath ?? provider.FolderOf(e.FilePath);
				if (tests != null)
					await provider.Extensibility.Testing().InvalidateTestsAsync(tests, cancellationToken);
			}
		}

		static void TryDelete(string path)
		{
			try {
				File.Delete(path);
			} catch (IOException) {
			} catch (UnauthorizedAccessException) {
			}
		}
	}

	/// <summary>How pytest runs for a project: its interpreter, its folder (pytest's rootdir) and its environment.</summary>
	public sealed record PytestRun(string Python, string Folder, IReadOnlyDictionary<string, string> Environment)
	{
		/// <summary>The folder of <c>od_pytest.py</c>, beside the add-in.</summary>
		public static string PluginFolder => Path.Combine(Path.GetDirectoryName(typeof(PytestRun).Assembly.Location)!, "pytest");

		/// <summary>The run of a <c>.pyproj</c>, or of a folder workspace when <paramref name="projectPath"/> is a folder.</summary>
		public static async Task<PytestRun> ForProjectAsync(OpenDevelopExtensibility extensibility, string projectPath, CancellationToken cancellationToken)
		{
			if (Directory.Exists(projectPath)) {
				// A folder has no project properties: the interpreter is the one Options names or the environment in the folder.
				string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectPath));
				var folderSettings = await PythonSettings.ReadAsync(extensibility, cancellationToken);
				string folderPython = PythonInterpreterLocator.Locate(Path.Combine(root, "conftest.py"), folderSettings.Interpreter)
					?? throw new InvalidOperationException("No Python interpreter was found for the folder " + root + ".");
				return new PytestRun(folderPython, root, Variables([]));
			}
			var properties = await extensibility.Workspaces().GetProjectPropertiesAsync(projectPath, PythonProject.PropertyNames, cancellationToken);
			string folder = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
			string? Get(string name) => properties.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;
			var settings = await PythonSettings.ReadAsync(extensibility, cancellationToken);
			string? own = PythonProjectInterpreter.Resolve(projectPath, Get(PythonProjectInterpreter.PropertyName));
			bool overridden = !string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable(PythonInterpreterLocator.OverrideVariable));
			string? python = own != null && !overridden ? (File.Exists(own) ? own : null) : PythonInterpreterLocator.Locate(projectPath, settings.Interpreter);
			if (python == null)
				throw new InvalidOperationException(own != null && !overridden
					? "The interpreter " + Path.GetFileName(projectPath) + " names (InterpreterPath) does not exist: " + own
					: "No Python interpreter was found for " + Path.GetFileName(projectPath) + ".");
			var searchPaths = (Get("SearchPath") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(p => Path.GetFullPath(Path.Combine(folder, p)));
			return new PytestRun(python, folder, Variables(searchPaths));
		}

		/// <summary>PYTHONPATH with the plugin's folder and the project's search paths before the inherited one.</summary>
		public static IReadOnlyDictionary<string, string> Variables(IEnumerable<string> searchPaths)
		{
			var path = new List<string> { PluginFolder };
			path.AddRange(searchPaths);
			if (System.Environment.GetEnvironmentVariable("PYTHONPATH") is { Length: > 0 } inherited)
				path.Add(inherited);
			return new Dictionary<string, string> {
				["PYTHONPATH"] = string.Join(Path.PathSeparator, path),
				["PYTHONUNBUFFERED"] = "1",
			};
		}

		IEnumerable<string> PytestArguments(IEnumerable<string> arguments)
			// "." is the folder pytest runs in, as the OS gives it: the project's path itself may go through a symbolic link (macOS's
			// /var), and pytest then makes node ids that no argument can select.
			=> new[] { "-p", PytestTestProvider.PluginModule, "--rootdir", "." }.Concat(arguments);

		/// <summary>Runs <c>python -m pytest</c> in the project's folder; its output lines go to <paramref name="output"/>.</summary>
		public async Task<int> RunAsync(IEnumerable<string> arguments, string report, Action<string> output, CancellationToken cancellationToken)
		{
			var start = new ProcessStartInfo(Python) {
				WorkingDirectory = Folder,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
			};
			start.ArgumentList.Add("-m");
			start.ArgumentList.Add("pytest");
			foreach (string argument in PytestArguments(arguments))
				start.ArgumentList.Add(argument);
			foreach (var (name, value) in Environment)
				start.Environment[name] = value;
			start.Environment[PytestTestProvider.ReportVariable] = report;
			using var process = new Process { StartInfo = start };
			process.OutputDataReceived += (_, e) => { if (e.Data != null) output(e.Data); };
			process.ErrorDataReceived += (_, e) => { if (e.Data != null) output(e.Data); };
			process.Start();
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			try {
				await process.WaitForExitAsync(cancellationToken);
			} catch (OperationCanceledException) {
				try {
					process.Kill(entireProcessTree: true);
				} catch (InvalidOperationException) {
				}
				throw;
			}
			process.WaitForExit(); // the last output lines
			return process.ExitCode;
		}

		/// <summary>pytest under debugpy, in the IDE's debugger, with its output in the Output pad.</summary>
		public DebugAdapterLaunch CreateDebugLaunch(IEnumerable<string> arguments, string report)
		{
			var args = new JsonArray();
			foreach (string argument in PytestArguments(arguments))
				args.Add(argument);
			var env = new JsonObject { [PytestTestProvider.ReportVariable] = report };
			foreach (var (name, value) in Environment)
				env[name] = value;
			var configuration = new JsonObject {
				["type"] = "python",
				["module"] = "pytest",
				["args"] = args,
				["cwd"] = Folder,
				["python"] = new JsonArray(Python),
				["console"] = PythonSettings.OutputConsole,
				["redirectOutput"] = true,
				["justMyCode"] = true,
				["env"] = env,
			};
			return new DebugAdapterLaunch("pytest: " + Path.GetFileName(Folder), Python, ["-m", "debugpy.adapter"], configuration.ToJsonString()) {
				AdapterId = "python",
				WorkingDirectory = Folder,
				Environment = new Dictionary<string, string> { ["PYTHONUNBUFFERED"] = "1" },
				BreakpointExtensions = [".py"],
			};
		}

		/// <summary>Why pytest gave nothing: not installed, a collection error, or its own output.</summary>
		public static string Explain(string python, string output, IReadOnlyList<JsonObject> records)
		{
			if (output.Contains("No module named pytest", StringComparison.Ordinal))
				return "pytest is not installed in " + python + " (\"uv pip install pytest\" or \"python -m pip install pytest\").";
			var errors = records.Where(r => (string?)r["event"] == "collecterror").Select(r => (string?)r["message"]).ToArray();
			if (errors.Length > 0)
				return "pytest could not collect the tests:\n" + string.Join("\n", errors);
			return "pytest failed" + (output.Length > 0 ? ":\n" + output.Trim() : ".");
		}
	}

	/// <summary>Reads the JSON lines <c>od_pytest</c> writes and turns what it collected into the pad's tree.</summary>
	public static class PytestReport
	{
		public static IReadOnlyList<JsonObject> Read(string path)
		{
			if (!File.Exists(path))
				return [];
			return File.ReadAllLines(path).Select(Parse).OfType<JsonObject>().ToArray();
		}

		public static JsonObject? Parse(string line)
		{
			if (string.IsNullOrWhiteSpace(line))
				return null;
			try {
				return JsonNode.Parse(line) as JsonObject;
			} catch (JsonException) {
				return null;
			}
		}

		/// <summary>
		/// Folders, files, classes, tests and the cases of parameterized tests, from the collected items of the run in
		/// <paramref name="rootFolder"/>. A node's id is what pytest selects it by: a folder or file path, a node id, or a
		/// parameterized test's node id without its parameters.
		/// </summary>
		public static IReadOnlyList<TestItem> Tree(string rootFolder, IEnumerable<JsonObject> records)
		{
			var root = new Node("", "", TestItemKind.Folder);
			foreach (var record in records.Where(r => (string?)r["event"] == "item")) {
				string nodeId = (string?)record["nodeid"] ?? "";
				string name = (string?)record["name"] ?? "";
				string originalName = (string?)record["originalname"] ?? name;
				string? file = (string?)record["file"];
				int line = (int?)record["line"] ?? 0;
				string[] parts = nodeId.Split("::");
				if (parts.Length < 2)
					continue;
				string filePath = parts[0];
				var node = root;
				string[] segments = filePath.Split('/');
				for (int i = 0; i < segments.Length - 1; i++) {
					string id = string.Join('/', segments.Take(i + 1));
					node = node.Child(id, segments[i], TestItemKind.Folder, Path.Combine(rootFolder, id), 0);
				}
				node = node.Child(filePath, segments[^1], TestItemKind.File, file, 0);
				for (int i = 1; i < parts.Length - 1; i++)
					node = node.Child(string.Join("::", parts.Take(i + 1)), parts[i], TestItemKind.Class, file, 0);
				string prefix = string.Join("::", parts.Take(parts.Length - 1));
				if (name != originalName && name.StartsWith(originalName, StringComparison.Ordinal)) {
					var test = node.Child(prefix + "::" + originalName, originalName, TestItemKind.Method, file, line);
					test.Child(nodeId, name.Substring(originalName.Length), TestItemKind.Case, file, line);
				} else {
					node.Child(nodeId, parts[^1], TestItemKind.Method, file, line);
				}
			}
			return root.Children.Select(c => c.ToItem()).ToArray();
		}

		sealed class Node(string id, string label, TestItemKind kind)
		{
			readonly Dictionary<string, Node> byId = new();
			public readonly List<Node> Children = new();
			string? file;
			int line;

			public Node Child(string id, string label, TestItemKind kind, string? file, int line)
			{
				if (!byId.TryGetValue(id, out var child)) {
					child = new Node(id, label, kind) { file = file, line = line };
					byId[id] = child;
					Children.Add(child);
				}
				return child;
			}

			public TestItem ToItem() => new(id, label, kind) {
				FilePath = file,
				Line = line,
				Children = Children.Select(c => c.ToItem()).ToArray(),
			};
		}

		/// <summary>A result record as the pad's report.</summary>
		public static TestResultReport? ToResult(JsonObject record)
		{
			if ((string?)record["event"] != "result" || (string?)record["nodeid"] is not { Length: > 0 } nodeId)
				return null;
			var outcome = (string?)record["outcome"] switch {
				"passed" => TestOutcome.Passed,
				"skipped" => TestOutcome.Skipped,
				"failed" => TestOutcome.Failed,
				_ => TestOutcome.Errored,
			};
			return new TestResultReport(nodeId, outcome) {
				Duration = (double?)record["duration"] is double seconds ? TimeSpan.FromSeconds(seconds) : null,
				Message = (string?)record["message"],
				StackTrace = (string?)record["longrepr"],
				FilePath = (string?)record["file"],
				Line = (int?)record["line"] ?? 0,
			};
		}
	}

	/// <summary>Follows the report file of a run and passes its records to the pad as they come.</summary>
	sealed class PytestReportTail(string path) : IDisposable
	{
		readonly FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		readonly StringBuilder partial = new();
		readonly Decoder decoder = Encoding.UTF8.GetDecoder(); // keeps a character split between two reads
		readonly List<JsonObject> records = new();

		public bool SawResult { get; private set; }

		public IReadOnlyList<JsonObject> Records => records;

		/// <summary>Passes on the records written since the last call; true once the session has ended.</summary>
		public async Task<bool> ForwardAsync(ITestResultSink sink, CancellationToken cancellationToken)
		{
			var buffer = new byte[8192];
			var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
			int read;
			while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
				partial.Append(chars, 0, decoder.GetChars(buffer, 0, read, chars, 0));
			bool finished = false;
			string text = partial.ToString();
			int end = text.LastIndexOf('\n');
			if (end < 0)
				return false;
			partial.Remove(0, end + 1);
			foreach (string line in text.Substring(0, end).Split('\n')) {
				if (PytestReport.Parse(line) is not { } record)
					continue;
				records.Add(record);
				switch ((string?)record["event"]) {
					case "started":
						await sink.StartedAsync((string)record["nodeid"]!, cancellationToken);
						break;
					case "result":
						if (PytestReport.ToResult(record) is { } result) {
							SawResult = true;
							await sink.ReportAsync(result, cancellationToken);
						}
						break;
					case "collecterror":
						await sink.OutputAsync((string?)record["message"] + "\n", cancellationToken);
						break;
					case "finished":
						finished = true;
						break;
				}
			}
			return finished;
		}

		public void Dispose() => stream.Dispose();
	}
}
