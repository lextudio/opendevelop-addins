// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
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
			= "PowerShell completion and checks need PowerShell " + PwshVersion.MinimumText + " or later (pwsh), which was not found. "
			+ "Open Help Link tells how to install it; Tools > Options > PowerShell chooses one that is installed elsewhere.";

		internal static DocumentDiagnostic MissingServer(string path) => NeedsPowerShell(path, MissingServerMessage);

		/// <summary>An Error List message on <paramref name="path"/> that the installed PowerShell cannot serve it.</summary>
		internal static DocumentDiagnostic NeedsPowerShell(string path, string message) => new(path, 0, 0, message) {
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
		readonly List<IDisposable> settingSubscriptions = [];
		readonly SemaphoreSlim pushGate = new(1, 1);
		string? told;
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
				var settings = await PowerShellSettings.ReadAsync(Extensibility, cancellationToken);
				string? shell = PwshLocator.Locate(settings.Executable);
				string? problem = shell == null ? PowerShellLanguage.MissingServerMessage : await PwshVersion.CheckAsync(shell, cancellationToken);
				if (shell != null && problem == null) {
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
						new LanguageServerRegistration("powershell", PowerShellLanguage.Extensions, shell, arguments) {
							Settings = told = settings.ServerSettingsJson(),
						}, cancellationToken);
					await FollowSettingsAsync(cancellationToken);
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
					await reporter.ReportDiagnosticAsync(PowerShellLanguage.NeedsPowerShell(path, problem ?? PowerShellLanguage.MissingServerMessage), cancellationToken);
				}
				return false;
			} finally {
				gate.Release();
			}
		}

		/// <summary>Tells the server each change of a setting it uses, without a restart.</summary>
		async Task FollowSettingsAsync(CancellationToken cancellationToken)
		{
			var settings = Extensibility.Settings();
			foreach (var setting in PowerShellSettings.ServerTextSettings)
				settingSubscriptions.Add(await settings.SubscribeAsync(setting, cancellationToken, _ => PushSettings()));
			foreach (var setting in PowerShellSettings.ServerSwitchSettings)
				settingSubscriptions.Add(await settings.SubscribeAsync(setting, cancellationToken, _ => PushSettings()));
		}

		// Each subscription also calls this once at first: settings that did not change are not told again.
		void PushSettings() => _ = Task.Run(async () => {
			await pushGate.WaitAsync();
			try {
				string json = (await PowerShellSettings.ReadAsync(Extensibility, CancellationToken.None)).ServerSettingsJson();
				if (json == told)
					return;
				await Extensibility.Languages().SetLanguageServerSettingsAsync("powershell", json, CancellationToken.None);
				told = json;
			} catch (Exception ex) {
				Log.TraceEvent(TraceEventType.Warning, 0, "Telling PowerShell Editor Services the new settings failed: " + ex.Message);
			} finally {
				pushGate.Release();
			}
		});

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
	/// Finds the PowerShell 7 (pwsh) that runs PowerShell Editor Services: the one chosen in Tools > Options > PowerShell, else
	/// OD_PWSH_BIN, then pwsh on the PATH, then in the folders its installers use (an IDE started from the desktop often has a
	/// PATH without the user's shell additions).
	/// Windows PowerShell 5.1 is not used.
	/// </summary>
	public static class PwshLocator
	{
		public const string OverrideVariable = "OD_PWSH_BIN";

		public static string? Locate()
			=> Locate(Environment.GetEnvironmentVariable(OverrideVariable), SearchFolders().ToArray(), OperatingSystem.IsWindows());

		/// <summary>As <see cref="Locate()"/>, with <paramref name="chosen"/> (from Options) first when it is set.</summary>
		public static string? Locate(string? chosen)
			=> string.IsNullOrWhiteSpace(chosen) ? Locate() : Locate(chosen, [], OperatingSystem.IsWindows());

		/// <summary>The pwsh of the current settings, or null.</summary>
		public static async Task<string?> LocateAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
			=> Locate((await PowerShellSettings.ReadAsync(extensibility, cancellationToken)).Executable);

		/// <summary>The PowerShell to start, or null. A set override is the only candidate, so a wrong one is not silently replaced.</summary>
		public static string? Locate(string? overridePath, IReadOnlyList<string> folders, bool isWindows)
		{
			if (!string.IsNullOrWhiteSpace(overridePath))
				return File.Exists(overridePath) ? Path.GetFullPath(overridePath) : null;
			string name = isWindows ? "pwsh.exe" : "pwsh";
			return folders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
		}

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

	/// <summary>Which PowerShell 7 versions can run the bundled PowerShell Editor Services.</summary>
	public static class PwshVersion
	{
		/// <summary>
		/// The oldest that works: the bundled PSScriptAnalyzer refuses anything older, and PowerShell Editor Services' host is
		/// built for .NET 8, which PowerShell runs on from 7.4.
		/// </summary>
		public static Version Minimum { get; } = new(7, 4, 6);

		public const string MinimumText = "7.4.6";

		static readonly Dictionary<string, (DateTime Written, Version? Version)> known = new(StringComparer.Ordinal);

		/// <summary>
		/// Null when <paramref name="shell"/> can run the server, otherwise the message that says why not. A version that
		/// cannot be read is let through: the server then reports its own failure.
		/// </summary>
		public static async Task<string?> CheckAsync(string shell, CancellationToken cancellationToken)
			=> Problem(shell, await ReadAsync(shell, cancellationToken));

		public static string? Problem(string shell, Version? version)
			=> version == null || version >= Minimum ? null
				: "The PowerShell Binding needs PowerShell " + MinimumText + " or later; " + shell + " is PowerShell "
					+ version + ". Open Help Link tells how to install a newer one.";

		/// <summary>The version <c>$PSVersionTable.PSVersion</c> prints, such as <c>7.6.0</c> or <c>7.6.0-preview.4</c>.</summary>
		public static Version? Parse(string? text)
		{
			string trimmed = (text ?? "").Trim();
			int end = trimmed.IndexOfAny(['-', '+', ' ', '\r', '\n']);
			return Version.TryParse(end < 0 ? trimmed : trimmed[..end], out Version? version) ? version : null;
		}

		/// <summary>The version of <paramref name="shell"/>, asked once for each build of it; null when it does not say.</summary>
		static async Task<Version?> ReadAsync(string shell, CancellationToken cancellationToken)
		{
			DateTime written = File.GetLastWriteTimeUtc(shell);
			lock (known)
				if (known.TryGetValue(shell, out var cached) && cached.Written == written)
					return cached.Version;
			Version? version = null;
			try {
				var start = new ProcessStartInfo(shell) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
				foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "$PSVersionTable.PSVersion.ToString()" })
					start.ArgumentList.Add(argument);
				using var process = Process.Start(start);
				if (process != null) {
					using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
					timeout.CancelAfter(TimeSpan.FromSeconds(20));
					Task<string> output = process.StandardOutput.ReadToEndAsync(timeout.Token);
					_ = process.StandardError.ReadToEndAsync(timeout.Token);
					try {
						await process.WaitForExitAsync(timeout.Token);
						version = Parse(await output);
					} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
						process.Kill(true);
					}
				}
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) {
				// Not startable: Locate found a file that is not a working pwsh; the server start reports it.
			}
			lock (known)
				known[shell] = (written, version);
			return version;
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

		/// <summary>
		/// Lets Windows run the add-in's own scripts and the user's whatever the machine's policy: pwsh's default there,
		/// RemoteSigned, refuses a script marked as downloaded, and a policy can require signatures (VS Code does the same).
		/// </summary>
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
