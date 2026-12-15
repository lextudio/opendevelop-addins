using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AzureFunctions
{
	public sealed record CommandResult(int ExitCode, string StdOut, string StdErr);

	/// <summary>Runs one program and collects its output. Tests replace it; the product uses <see cref="ProcessCommandRunner"/>.</summary>
	public interface ICommandRunner
	{
		Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, CancellationToken cancellationToken = default);
	}

	/// <summary>A tool call failed or printed something this add-in cannot read. The message is shown to the user.</summary>
	public sealed class FuncException : Exception
	{
		public FuncException(string message) : base(message) { }
	}

	/// <summary>What the Environment line of the window shows: each tool is either found (with its version, when known) or null.</summary>
	public sealed record FuncStatus(string? FuncPath, string? FuncVersion, string? DotnetVersion, string? AzuritePath, string Detail)
	{
		public bool FuncAvailable => FuncPath != null;
		public static FuncStatus NotLoaded { get; } = new(null, null, null, null, "Not loaded yet.");
	}

	/// <summary>Finds an executable: an override variable, then PATH, then the usual install locations (the IDE is often started from the desktop, whose PATH lacks the user's shell additions).</summary>
	public static class ToolLocator
	{
		public const string FuncOverride = "OD_FUNC";
		public const string AzuriteOverride = "OD_AZURITE";

		public static string? Func() => Locate("func", FuncOverride, FuncKnown);
		public static string? Azurite() => Locate("azurite", AzuriteOverride, _ => Array.Empty<string>());

		static IEnumerable<string> FuncKnown(Func<string, string?> env)
		{
			if (OperatingSystem.IsWindows()) {
				foreach (var root in new[] { env("ProgramFiles"), env("LOCALAPPDATA") })
					if (!string.IsNullOrEmpty(root))
						yield return Path.Combine(root, "Azure Functions Core Tools", "func.exe");
				yield break;
			}
			yield return "/opt/homebrew/bin/func";
			yield return "/usr/local/bin/func";
			yield return "/usr/bin/func";
		}

		static string? Locate(string name, string overrideVariable, Func<Func<string, string?>, IEnumerable<string>> known)
			=> Locate(name, overrideVariable, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable, File.Exists, known);

		public static string? Locate(string name, string overrideVariable, bool isWindows, Func<string, string?> env, Func<string, bool> exists,
			Func<Func<string, string?>, IEnumerable<string>>? known = null)
		{
			var overridePath = env(overrideVariable);
			if (!string.IsNullOrWhiteSpace(overridePath))
				return exists(overridePath) ? overridePath : null;
			var separator = isWindows ? ';' : ':';
			var names = isWindows ? new[] { name + ".exe", name + ".cmd" } : new[] { name };
			foreach (var dir in (env("PATH") ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				foreach (var n in names) {
					var candidate = Path.Combine(dir, n);
					if (exists(candidate))
						return candidate;
				}
			if (known != null)
				foreach (var candidate in known(env))
					if (exists(candidate))
						return candidate;
			return null;
		}
	}

	/// <summary>
	/// The Core Tools command lines this add-in uses, in one place. Every user-typed value is validated here: characters no shell
	/// treats specially (a space is allowed), and never a leading dash, so a value cannot become a flag.
	/// </summary>
	public static class FuncCommands
	{
		static readonly Regex SafeCharacters = new(@"^[A-Za-z0-9._:=/\\, @-]+$", RegexOptions.CultureInvariant);
		static readonly Regex FunctionNamePattern = new("^[A-Za-z][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant);

		/// <summary>The text of the function-name rule for an input prompt (the whole text must match).</summary>
		public const string FunctionNameRegex = "[A-Za-z][A-Za-z0-9_]{0,63}";

		/// <summary>Target frameworks of the isolated worker model that are supported (docs/design.md, section 2).</summary>
		public static readonly IReadOnlyList<string> TargetFrameworks = new[] { "net8.0", "net9.0", "net10.0" };

		/// <summary>The built-in trigger templates this add-in offers; the names are the ones <c>func new --template</c> takes.</summary>
		public static readonly IReadOnlyList<string> Templates = new[] { "Http Trigger", "Timer Trigger", "Queue Trigger", "Blob Trigger" };

		public static bool IsSafeValue(string value) => SafeCharacters.IsMatch(value);
		public static bool IsValidFunctionName(string value) => FunctionNamePattern.IsMatch(value);

		public static string[] Version() => new[] { "--version" };

		public static string[] Init(string folder, string targetFramework)
		{
			if (!TargetFrameworks.Contains(targetFramework))
				throw new FuncException($"The target framework '{targetFramework}' is not one of: {string.Join(", ", TargetFrameworks)}.");
			return new[] { "init", Operand(folder, "folder"), "--worker-runtime", "dotnet-isolated", "--target-framework", targetFramework };
		}

		public static string[] New(string template, string functionName)
		{
			if (!Templates.Contains(template))
				throw new FuncException($"The template '{template}' is not one of: {string.Join(", ", Templates)}.");
			if (!IsValidFunctionName(functionName))
				throw new FuncException("A function name starts with a letter and has only letters, digits and underscores.");
			return new[] { "new", "--template", template, "--name", functionName };
		}

		public static string[] Start() => new[] { "start" };

		public static string[] DotnetVersion() => new[] { "--version" };

		/// <summary>Azurite with its data in <paramref name="location"/>, quiet, listening on the default ports.</summary>
		public static string[] AzuriteStart(string location) => new[] { "--silent", "--location", Operand(location, "location") };

		static string Operand(string value, string what)
		{
			if (string.IsNullOrEmpty(value) || value[0] == '-' || !IsSafeValue(value))
				throw new FuncException($"The {what} '{value}' contains characters that are not allowed.");
			return value;
		}
	}

	/// <summary>The keys of local.settings.json that a new project needs for local runs (a storage connection for the host).</summary>
	public static class LocalSettings
	{
		public const string StorageKey = "AzureWebJobsStorage";
		public const string StorageValue = "UseDevelopmentStorage=true";

		/// <summary>True when the file text already names a value for <see cref="StorageKey"/>; a malformed file counts as not set.</summary>
		public static bool HasStorage(string json)
		{
			try {
				using var doc = System.Text.Json.JsonDocument.Parse(json);
				return doc.RootElement.TryGetProperty("Values", out var values) && values.ValueKind == System.Text.Json.JsonValueKind.Object
					&& values.TryGetProperty(StorageKey, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString()!.Length > 0;
			} catch (System.Text.Json.JsonException) {
				return false;
			}
		}

		/// <summary>The file text with the storage key set to the emulator, or null when it cannot be read as the expected shape.</summary>
		public static string? WithEmulatorStorage(string json)
		{
			try {
				var root = System.Text.Json.Nodes.JsonNode.Parse(json) as System.Text.Json.Nodes.JsonObject;
				if (root == null)
					return null;
				var values = root["Values"] as System.Text.Json.Nodes.JsonObject;
				if (values == null) {
					if (root["Values"] != null)
						return null;
					values = new System.Text.Json.Nodes.JsonObject();
					root["Values"] = values;
				}
				values[StorageKey] = StorageValue;
				return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
			} catch (System.Text.Json.JsonException) {
				return null;
			}
		}
	}

	/// <summary>The one place that runs the tools: calls are serialized, each has a time limit, and the result is a snapshot with one change event.</summary>
	public sealed class FuncService
	{
		public static FuncService Default { get; } = new FuncService(new ProcessCommandRunner(), ToolLocator.Func, ToolLocator.Azurite);

		readonly ICommandRunner runner;
		readonly Func<string?> locateFunc, locateAzurite;
		readonly SemaphoreSlim gate = new(1, 1);

		public FuncService(ICommandRunner runner, Func<string?> locateFunc, Func<string?> locateAzurite)
		{
			this.runner = runner;
			this.locateFunc = locateFunc;
			this.locateAzurite = locateAzurite;
		}

		/// <summary>The paths the user chose in Tools &gt; Options &gt; Azure Functions; empty means "find it". A chosen path is used alone: one that does not exist is reported, not replaced.</summary>
		public string? ConfiguredFuncPath { get; set; }
		public string? ConfiguredAzuritePath { get; set; }

		string? LocateFunc() => string.IsNullOrWhiteSpace(ConfiguredFuncPath) ? locateFunc() : File.Exists(ConfiguredFuncPath) ? ConfiguredFuncPath : null;
		string? LocateAzurite() => string.IsNullOrWhiteSpace(ConfiguredAzuritePath) ? locateAzurite() : File.Exists(ConfiguredAzuritePath) ? ConfiguredAzuritePath : null;

		string FuncNotFoundMessage() => string.IsNullOrWhiteSpace(ConfiguredFuncPath)
			? NotFoundMessage
			: $"The func chosen in Tools > Options > Azure Functions does not exist: {ConfiguredFuncPath}";

		public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
		/// <summary>A real <c>func init</c> or <c>func new</c> takes about 30 seconds on an arm64 Mac (Core Tools 4.17.0), so the limit is generous.</summary>
		public TimeSpan CreateTimeout { get; set; } = TimeSpan.FromSeconds(180);
		public FuncStatus Status { get; private set; } = FuncStatus.NotLoaded;
		public string? LastError { get; private set; }

		public event EventHandler? Changed;

		public async Task RefreshAsync(CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				LastError = null;
				try {
					Status = await ReadStatusAsync(ct).ConfigureAwait(false);
				} catch (FuncException ex) {
					LastError = ex.Message;
				} catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested) {
					LastError = "The tools could not be read: " + ex.Message;
				}
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary><c>func init</c> then <c>func new</c> for a first function; returns the project folder.</summary>
		public async Task<string> CreateProjectAsync(string folder, string targetFramework, string template, string functionName, CancellationToken ct = default)
		{
			var init = FuncCommands.Init(folder, targetFramework);
			var first = FuncCommands.New(template, functionName);
			var path = Status.FuncPath ?? LocateFunc() ?? throw new FuncException(FuncNotFoundMessage());
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				Directory.CreateDirectory(folder);
				await RunAsync(path, init, null, CreateTimeout, ct).ConfigureAwait(false);
				await RunAsync(path, first, folder, CreateTimeout, ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
			return folder;
		}

		/// <summary>Adds a function to the project in <paramref name="folder"/>.</summary>
		public async Task AddFunctionAsync(string folder, string template, string functionName, CancellationToken ct = default)
		{
			var arguments = FuncCommands.New(template, functionName);
			var path = Status.FuncPath ?? LocateFunc() ?? throw new FuncException(FuncNotFoundMessage());
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				await RunAsync(path, arguments, folder, CreateTimeout, ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
		}

		internal const string NotFoundMessage =
			"The func command was not found. Install Azure Functions Core Tools (https://learn.microsoft.com/azure/azure-functions/functions-run-local), "
			+ "or choose its location in Tools > Options > Azure Functions (or set " + ToolLocator.FuncOverride + "). See " + HelpLink.Url;

		async Task<FuncStatus> ReadStatusAsync(CancellationToken ct)
		{
			var azurite = LocateAzurite();
			string? dotnetVersion = null;
			try {
				dotnetVersion = (await RunAsync("dotnet", FuncCommands.DotnetVersion(), null, Timeout, ct).ConfigureAwait(false)).Trim();
			} catch (FuncException) {
				// No .NET SDK on PATH: the window shows it as missing.
			}
			var path = LocateFunc();
			if (path == null)
				return new FuncStatus(null, null, dotnetVersion, azurite, FuncNotFoundMessage());
			var version = (await RunAsync(path, FuncCommands.Version(), null, Timeout, ct).ConfigureAwait(false)).Trim();
			return new FuncStatus(path, version.Split('\n')[0].Trim(), dotnetVersion, azurite, "");
		}

		async Task<string> RunAsync(string path, IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan limit, CancellationToken ct)
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(limit);
			CommandResult result;
			try {
				result = await runner.RunAsync(path, arguments, workingDirectory, timeout.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
				throw new FuncException($"{Path.GetFileNameWithoutExtension(path)} did not finish within {limit.TotalSeconds:0} seconds: {string.Join(' ', arguments.Take(3))}");
			}
			if (result.ExitCode != 0)
				throw new FuncException(FirstLines(result.StdErr, result.StdOut, path, arguments));
			return result.StdOut;
		}

		static string FirstLines(string stderr, string stdout, string path, IReadOnlyList<string> arguments)
		{
			var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
			var message = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4));
			return message.Length > 0 ? message : $"{Path.GetFileNameWithoutExtension(path)} {string.Join(' ', arguments.Take(2))} failed.";
		}
	}

	public sealed class ProcessCommandRunner : ICommandRunner
	{
		public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, CancellationToken cancellationToken = default)
		{
			var psi = new ProcessStartInfo {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			if (workingDirectory != null)
				psi.WorkingDirectory = workingDirectory;
			// npm installs of Core Tools are .cmd scripts on Windows, which only cmd.exe can start; every argument is a value
			// FuncCommands validated (no shell metacharacters), so passing them through cmd.exe is safe.
			if (OperatingSystem.IsWindows() && executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) {
				foreach (var a in arguments)
					if (!FuncCommands.IsSafeValue(a))
						throw new FuncException("Refusing to pass an unsafe argument to cmd.exe: " + a);
				psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
				psi.ArgumentList.Add("/d");
				psi.ArgumentList.Add("/c");
				psi.ArgumentList.Add(executable);
			} else {
				psi.FileName = executable;
			}
			foreach (var a in arguments)
				psi.ArgumentList.Add(a);
			using var process = new Process { StartInfo = psi };
			try {
				process.Start();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				throw new FuncException($"Cannot start '{Path.GetFileName(executable)}': {ex.Message}");
			}
			process.StandardInput.Close();
			var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
			try {
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				await Task.WhenAll(stdout, stderr).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
				throw;
			}
			return new CommandResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
		}
	}

	/// <summary>What the options page says about a chosen path and about what the automatic search finds.</summary>
	public static class ToolPathHint
	{
		public static string Describe(string chosen, string? found)
		{
			if (!string.IsNullOrWhiteSpace(chosen))
				return File.Exists(chosen.Trim()) ? "This file will be used." : "This file does not exist; the window will report the tool as not found.";
			return found != null ? "Found automatically: " + found : "Not found automatically.";
		}
	}

	/// <summary>The add-in's page in the OpenDevelop manual, opened in the user's browser.</summary>
	public static class HelpLink
	{
		public const string Url = "https://opendevelop.net/manual/azure-functions";

		/// <summary>Starts the default browser on <see cref="Url"/>. The address is a constant; nothing the user typed reaches the shell.</summary>
		public static void Open()
		{
			try {
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Url) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) {
				throw new InvalidOperationException("Could not open the browser. The documentation is at " + Url, ex);
			}
		}
	}

	/// <summary>The checks of the New Project and New Function forms, as text for the window's message line; null means the input is fine.</summary>
	public static class FuncRequests
	{
		static readonly Regex ProjectNamePattern = new("^[A-Za-z][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);

		public static string? ValidateNewProject(string parent, string name, string framework, string template, Func<string, bool> directoryExists, Func<string, bool> directoryHasEntries)
		{
			parent = parent.Trim(); name = name.Trim(); framework = framework.Trim(); template = template.Trim();
			if (parent.Length == 0 || !Path.IsPathFullyQualified(parent))
				return "Choose a folder, as a full path, to create the project in.";
			if (!ProjectNamePattern.IsMatch(name))
				return "A project name starts with a letter and has letters, digits, '_', '.' and '-'.";
			if (!FuncCommands.TargetFrameworks.Contains(framework))
				return "The target framework is one of: " + string.Join(", ", FuncCommands.TargetFrameworks) + ".";
			if (!FuncCommands.Templates.Contains(template))
				return "The trigger template is one of: " + string.Join(", ", FuncCommands.Templates) + ".";
			var folder = Path.Combine(parent, name);
			if (directoryExists(folder) && directoryHasEntries(folder))
				return $"The folder {folder} is not empty.";
			return null;
		}

		public static string? ValidateNewFunction(string template, string functionName)
		{
			if (!FuncCommands.Templates.Contains(template.Trim()))
				return "The trigger template is one of: " + string.Join(", ", FuncCommands.Templates) + ".";
			if (!FuncCommands.IsValidFunctionName(functionName.Trim()))
				return "A function name starts with a letter and has only letters, digits and underscores.";
			return null;
		}
	}
}
