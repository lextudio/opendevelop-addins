// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace OpenDevelop.PythonBinding
{
	/// <summary>Python sources and stubs: highlighted always, and served by ty once it is found.</summary>
	public static class PythonLanguage
	{
		/// <summary>The page that says how to install ty.</summary>
		public const string HelpUrl = "https://docs.astral.sh/ty/installation/";

		internal static readonly string[] Extensions = [".py", ".pyi"];

		/// <summary>The same files as a regular expression over the full path, for the document events.</summary>
		public const string PathPattern = @"\.pyi?$";

		[Contribution]
		public static FileType PythonFiles { get; } = new("PythonBinding.Python", "Python files", Extensions) {
			TextMateLanguage = "python",
			UsesLanguageServer = true,
			InFileDialogs = true,
		};

		public const string MissingServerMessage
			= "Python completion and checks need Astral's ty, which was not found. Install it with \"uv tool install ty\"; Open Help Link tells other ways.";

		internal static DocumentDiagnostic MissingServer(string path) => new(path, 0, 0, MissingServerMessage) {
			Severity = DiagnosticSeverity.Information,
			ProviderName = "Python Binding",
			HelpLink = HelpUrl,
		};
	}

	/// <summary>
	/// Registers ty at startup when it is installed. When it is not, each Python file that opens gets an Error List message
	/// with a link to ty's installation page, and the search runs again, so installing ty needs no restart.
	/// </summary>
	[Contribution]
	public sealed class RegisterPythonLanguageServerCommand : Command, IDocumentEventsListener
	{
		readonly SemaphoreSlim gate = new(1, 1);
		readonly HashSet<string> reported = new(StringComparer.Ordinal);
		DiagnosticsReporter? reporter;
		IDisposable? subscription;
		IDisposable? tyEnvironment;
		bool registered;

		public override CommandConfiguration CommandConfiguration => new("Register the Python language server") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await TryRegisterAsync(null, cancellationToken))
				return;
			subscription = await Extensibility.Documents().SubscribeAsync(this, PythonLanguage.PathPattern, cancellationToken);
			// Files the IDE restored before the subscription.
			foreach (string path in await Extensibility.Documents().GetOpenDocumentPathsAsync(cancellationToken))
				if (Regex.IsMatch(path, PythonLanguage.PathPattern, RegexOptions.IgnoreCase))
					await TryRegisterAsync(path, cancellationToken);
		}

		/// <summary>Registers ty if it is found now; otherwise says on <paramref name="path"/> that it is missing.</summary>
		async Task<bool> TryRegisterAsync(string? path, CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				if (registered)
					return true;
				string? ty = TyLocator.Locate();
				if (ty != null) {
					// ty checks against the interpreter the code runs with, and follows it when the solution changes.
					var (settings, environment) = await PythonTyEnvironment.StartAsync(Extensibility, cancellationToken);
					tyEnvironment = environment;
					await Extensibility.Languages().RegisterLanguageServerAsync(
						new LanguageServerRegistration("python", PythonLanguage.Extensions, ty, ["server"]) {
							Settings = settings,
							// ty reads its settings when it starts, so a new interpreter needs a new process.
							RestartOnSettingsChange = true,
						}, cancellationToken);
					registered = true;
					subscription?.Dispose();
					subscription = null;
					if (reporter != null)
						await reporter.ClearDiagnosticsAsync(cancellationToken);
					reported.Clear();
					return true;
				}
				if (path != null && reported.Add(path)) {
					reporter ??= Extensibility.Languages().GetDiagnosticsReporter("PythonBinding.Python");
					await reporter.ReportDiagnosticAsync(PythonLanguage.MissingServer(path), cancellationToken);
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
	/// Finds ty, Astral's Python type checker and language server: OD_PYTHON_LSP_BIN, then the PATH, then the folders its
	/// installers use (uv's tool folder, pipx, Cargo, Homebrew). The add-in ships no ty.
	/// </summary>
	public static class TyLocator
	{
		public const string OverrideVariable = "OD_PYTHON_LSP_BIN";

		public static string? Locate() => ToolLocator.Locate("ty", OverrideVariable);

		/// <summary>The ty to start, or null. A set override is the only candidate, so a wrong one is not silently replaced.</summary>
		public static string? Locate(string? overridePath, IReadOnlyList<string> folders, bool isWindows)
			=> ToolLocator.Locate("ty", overridePath, folders, isWindows);
	}

	/// <summary>
	/// Finds a command-line tool such as ty or Ruff: its override variable, then the PATH, then the folders its installers
	/// use (uv's tool folder, pipx, Cargo, Homebrew). An IDE started from the desktop often has a PATH without the user's
	/// shell additions, so those folders are searched as well.
	/// </summary>
	public static class ToolLocator
	{
		public static string? Locate(string name, string overrideVariable)
			=> Locate(name, Environment.GetEnvironmentVariable(overrideVariable), SearchFolders().ToArray(), OperatingSystem.IsWindows());

		/// <summary>The tool to start, or null. A set override is the only candidate, so a wrong one is not silently replaced.</summary>
		public static string? Locate(string name, string? overridePath, IReadOnlyList<string> folders, bool isWindows)
		{
			if (!string.IsNullOrWhiteSpace(overridePath))
				return File.Exists(overridePath) ? Path.GetFullPath(overridePath) : null;
			string file = isWindows ? name + ".exe" : name;
			return folders.Select(folder => Path.Combine(folder, file)).FirstOrDefault(File.Exists);
		}

		internal static IEnumerable<string> SearchFolders()
		{
			foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				string trimmed = folder.Trim().Trim('"');
				if (Path.IsPathFullyQualified(trimmed))
					yield return trimmed;
			}
			// uv tool install: UV_TOOL_BIN_DIR, else $XDG_BIN_HOME, else ~/.local/bin (also pipx's folder), on every OS.
			foreach (string variable in new[] { "UV_TOOL_BIN_DIR", "XDG_BIN_HOME" }) {
				string? folder = Environment.GetEnvironmentVariable(variable);
				if (!string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder))
					yield return folder;
			}
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			yield return Path.Combine(home, ".local", "bin");
			yield return Path.Combine(home, ".cargo", "bin");
			if (OperatingSystem.IsWindows())
				yield break;
			yield return "/opt/homebrew/bin";
			yield return "/usr/local/bin";
		}
	}
}
