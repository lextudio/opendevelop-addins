// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>PowerShell scripts, modules and data files: highlighted always, and served by PowerShell Editor Services once pwsh is found.</summary>
	public static class PowerShellLanguage
	{
		/// <summary>The page that says how to install PowerShell.</summary>
		public const string HelpUrl = "https://learn.microsoft.com/powershell/scripting/install/installing-powershell";

		internal static readonly string[] Extensions = [".ps1", ".psm1", ".psd1"];

		/// <summary>The same files as a regular expression over the full path, for the document events.</summary>
		public const string PathPattern = @"\.ps(1|m1|d1)$";

		[Contribution]
		public static FileType PowerShellFiles { get; } = new("PowerShellBinding.PowerShell", "PowerShell files", Extensions) {
			TextMateLanguage = "powershell",
			UsesLanguageServer = true,
			InFileDialogs = true,
		};

		public const string MissingServerMessage
			= "PowerShell completion and checks need PowerShell 7 (pwsh), which was not found. Open Help Link tells how to install it.";

		internal static DocumentDiagnostic MissingServer(string path) => new(path, 0, 0, MissingServerMessage) {
			Severity = DiagnosticSeverity.Information,
			ProviderName = "PowerShell Binding",
			HelpLink = HelpUrl,
		};
	}

	/// <summary>
	/// Registers PowerShell Editor Services at startup when a PowerShell is installed. When none is, each PowerShell file that
	/// opens gets an Error List message with a link to PowerShell's installation page, and the search runs again, so installing
	/// PowerShell needs no restart.
	/// </summary>
	[Contribution]
	public sealed class RegisterPowerShellLanguageServerCommand : Command, IDocumentEventsListener
	{
		static readonly TraceSource Log = ExtensionLog.For(typeof(RegisterPowerShellLanguageServerCommand).Assembly);
		readonly SemaphoreSlim gate = new(1, 1);
		readonly HashSet<string> reported = new(StringComparer.Ordinal);
		DiagnosticsReporter? reporter;
		IDisposable? subscription;
		bool registered;

		public override CommandConfiguration CommandConfiguration => new("Register the PowerShell language server") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await TryRegisterAsync(null, cancellationToken))
				return;
			subscription = await Extensibility.Documents().SubscribeAsync(this, PowerShellLanguage.PathPattern, cancellationToken);
			// Files the IDE restored before the subscription.
			foreach (string path in await Extensibility.Documents().GetOpenDocumentPathsAsync(cancellationToken))
				if (Regex.IsMatch(path, PowerShellLanguage.PathPattern, RegexOptions.IgnoreCase))
					await TryRegisterAsync(path, cancellationToken);
		}

		/// <summary>Registers the server if a PowerShell is found now; otherwise says on <paramref name="path"/> that it is missing.</summary>
		async Task<bool> TryRegisterAsync(string? path, CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				if (registered)
					return true;
				string? shell = PwshLocator.Locate();
				if (shell != null) {
					string bundle = EditorServicesLaunch.BundleFolder;
					if (!File.Exists(EditorServicesLaunch.StartScript(bundle))) {
						// A broken installation of this add-in, not something the user can fix by installing PowerShell.
						Log.TraceEvent(TraceEventType.Error, 0, "PowerShell Editor Services is missing from " + bundle + "; reinstall the PowerShell Binding.");
						registered = true;
						return true;
					}
					string session = EditorServicesLaunch.PrepareSessionFolder();
					var arguments = EditorServicesLaunch.Arguments(bundle, session, OperatingSystem.IsWindows(), EditorServicesLaunch.HostVersion);
					await Extensibility.Languages().RegisterLanguageServerAsync(
						new LanguageServerRegistration("powershell", PowerShellLanguage.Extensions, shell, arguments), cancellationToken);
					Log.TraceEvent(TraceEventType.Information, 0, "PowerShell files are served by PowerShell Editor Services in " + shell + ", logging to " + session);
					registered = true;
					subscription?.Dispose();
					subscription = null;
					if (reporter != null)
						await reporter.ClearDiagnosticsAsync(cancellationToken);
					reported.Clear();
					return true;
				}
				if (path != null && reported.Add(path)) {
					reporter ??= Extensibility.Languages().GetDiagnosticsReporter("PowerShellBinding.PowerShell");
					await reporter.ReportDiagnosticAsync(PowerShellLanguage.MissingServer(path), cancellationToken);
				}
				return false;
			} finally {
				gate.Release();
			}
		}

		public async Task OpenedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => await TryRegisterAsync(e.FilePath, cancellationToken);

		public async Task ClosedAsync(DocumentEventArgs e, CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				if (reported.Remove(e.FilePath) && reporter != null)
					await reporter.ClearDiagnosticsAsync(e.FilePath, cancellationToken);
			} finally {
				gate.Release();
			}
		}

		public Task SavingAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task SavedAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task ShownAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task HiddenAsync(DocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
		public Task RenamedAsync(RenamedDocumentEventArgs e, CancellationToken cancellationToken) => Task.CompletedTask;
	}

	/// <summary>
	/// Finds the PowerShell that runs PowerShell Editor Services: OD_PWSH_BIN, then pwsh on the PATH, then in the folders its
	/// installers use (an IDE started from the desktop often has a PATH without the user's shell additions), and on Windows
	/// last of all the Windows PowerShell 5.1 that comes with the OS, which the bundled server also supports.
	/// </summary>
	public static class PwshLocator
	{
		public const string OverrideVariable = "OD_PWSH_BIN";

		public static string? Locate()
			=> Locate(Environment.GetEnvironmentVariable(OverrideVariable), SearchFolders().ToArray(), OperatingSystem.IsWindows(), WindowsPowerShell());

		/// <summary>The PowerShell to start, or null. A set override is the only candidate, so a wrong one is not silently replaced.</summary>
		public static string? Locate(string? overridePath, IReadOnlyList<string> folders, bool isWindows, string? windowsPowerShell)
		{
			if (!string.IsNullOrWhiteSpace(overridePath))
				return File.Exists(overridePath) ? Path.GetFullPath(overridePath) : null;
			string name = isWindows ? "pwsh.exe" : "pwsh";
			return folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists)
				?? (isWindows && windowsPowerShell != null && File.Exists(windowsPowerShell) ? windowsPowerShell : null);
		}

		static string? WindowsPowerShell()
			=> OperatingSystem.IsWindows()
				? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")
				: null;

		static IEnumerable<string> SearchFolders()
		{
			foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				string trimmed = folder.Trim().Trim('"');
				if (Path.IsPathFullyQualified(trimmed))
					yield return trimmed;
			}
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			// dotnet tool install --global PowerShell, on every OS.
			yield return Path.Combine(home, ".dotnet", "tools");
			if (OperatingSystem.IsWindows()) {
				string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
				yield return Path.Combine(programFiles, "PowerShell", "7");
				yield return Path.Combine(programFiles, "PowerShell", "7-preview");
				// The Microsoft Store and winget MSIX packages.
				yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
				yield break;
			}
			yield return "/opt/homebrew/bin";
			yield return "/usr/local/bin";
			yield return "/usr/local/microsoft/powershell/7";
			yield return "/usr/bin";
			yield return "/opt/microsoft/powershell/7";
			yield return "/snap/bin";
		}
	}

	/// <summary>How PowerShell Editor Services is started: its Start-EditorServices.ps1 over stdio, with its log and session
	/// details in a folder of this IDE process under the temporary folder.</summary>
	public static class EditorServicesLaunch
	{
		/// <summary>The bundled modules folder: PowerShellEditorServices, PSScriptAnalyzer and PSReadLine.</summary>
		public static string BundleFolder
			=> Path.Combine(Path.GetDirectoryName(typeof(EditorServicesLaunch).Assembly.Location)!, "PowerShellEditorServices");

		public static string StartScript(string bundle) => Path.Combine(bundle, "PowerShellEditorServices", "Start-EditorServices.ps1");

		/// <summary>The command line after the PowerShell executable.</summary>
		public static IReadOnlyList<string> Arguments(string bundle, string sessionFolder, bool isWindows, string hostVersion)
		{
			var arguments = new List<string> { "-NoLogo", "-NoProfile", "-NonInteractive" };
			AddExecutionPolicy(arguments, isWindows);
			arguments.AddRange(["-Command", StartCommand(bundle, Path.Combine(sessionFolder, "EditorServices.log"),
				Path.Combine(sessionFolder, "session.json"), hostVersion, "-Stdio")]);
			return arguments;
		}

		/// <summary>
		/// The command line of a debug console: an interactive PowerShell in the terminal that runs the script being debugged
		/// and serves only the debugger, over a named pipe that it writes to <paramref name="sessionDetailsPath"/>.
		/// </summary>
		public static IReadOnlyList<string> DebugConsoleArguments(string bundle, string logPath, string sessionDetailsPath, bool isWindows, string hostVersion)
		{
			var arguments = new List<string> { "-NoLogo", "-NoProfile" };
			AddExecutionPolicy(arguments, isWindows);
			arguments.AddRange(["-Command", StartCommand(bundle, logPath, sessionDetailsPath, hostVersion, "-DebugServiceOnly -EnableConsoleRepl")]);
			return arguments;
		}

		/// <summary>Windows PowerShell's default policy refuses to run any script, the start script included.</summary>
		internal static void AddExecutionPolicy(List<string> arguments, bool isWindows)
		{
			if (isWindows)
				arguments.AddRange(["-ExecutionPolicy", "Bypass"]);
		}

		static string StartCommand(string bundle, string logPath, string sessionDetailsPath, string hostVersion, string mode)
			=> "& " + Quote(StartScript(bundle))
				+ " -HostName OpenDevelop -HostProfileId OpenDevelop -HostVersion " + hostVersion
				+ " -BundledModulesPath " + Quote(bundle)
				+ " -LogPath " + Quote(logPath)
				+ " -SessionDetailsPath " + Quote(sessionDetailsPath)
				+ " -FeatureFlags @() -AdditionalModules @() " + mode + " -LogLevel Warning";

		/// <summary>The host version PowerShell Editor Services is told: this add-in's.</summary>
		public static string HostVersion => typeof(EditorServicesLaunch).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

		/// <summary>A single-quoted PowerShell string: nothing in it is expanded, and a quote is doubled.</summary>
		public static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

		/// <summary>This process's folder; folders left by IDE processes that have ended are deleted.</summary>
		public static string PrepareSessionFolder()
		{
			string root = Path.Combine(Path.GetTempPath(), "OpenDevelop", "pses");
			DeleteFoldersOfEndedProcesses(root);
			string folder = Path.Combine(root, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
			Directory.CreateDirectory(folder);
			return folder;
		}

		static void DeleteFoldersOfEndedProcesses(string root)
		{
			if (!Directory.Exists(root))
				return;
			foreach (string folder in Directory.EnumerateDirectories(root)) {
				if (!int.TryParse(Path.GetFileName(folder), out int processId) || processId == Environment.ProcessId || IsRunning(processId))
					continue;
				try {
					Directory.Delete(folder, recursive: true);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					// Still in use; the next start tries again.
				}
			}

			static bool IsRunning(int processId)
			{
				try {
					using var process = Process.GetProcessById(processId);
					return !process.HasExited;
				} catch (ArgumentException) {
					return false;
				} catch (InvalidOperationException) {
					return false;
				}
			}
		}
	}
}
