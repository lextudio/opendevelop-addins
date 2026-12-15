using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Dockerfiles and Containerfiles: highlighted always, and served by docker-langserver once it is found.</summary>
	public static class DockerfileLanguage
	{
		/// <summary>The manual page that says how to install the language server.</summary>
		public const string HelpUrl = "https://opendevelop.net/manual/dockerfile";

		internal static readonly string[] Extensions = [".dockerfile", ".containerfile"];
		internal static readonly string[] FileNamePatterns = ["Dockerfile", "Dockerfile.*", "Containerfile", "Containerfile.*"];

		/// <summary>The same files as a regular expression over the full path, for the document events.</summary>
		public const string PathPattern = @"([\\/](Dockerfile|Containerfile)(\.[^\\/]*)?|\.(dockerfile|containerfile))$";

		[Contribution]
		public static FileType Dockerfiles { get; } = new("ContainerManager.Dockerfile", "Dockerfiles", Extensions) {
			FileNamePatterns = FileNamePatterns,
			TextMateLanguage = "dockerfile",
			UsesLanguageServer = true,
			CompletionTriggerCharacters = " =$-:",
			InFileDialogs = false,
		};

		public static string MissingServerMessage(DockerfileServerLaunch launch) => launch.NodeMissing
			? "Dockerfile completion and checks need Node.js, which was not found. Open Help Link tells how to install it."
			: "Dockerfile completion and checks need the npm package " + DockerfileServerLocator.Package + ", which was not found. Open Help Link tells how to install it.";

		internal static DocumentDiagnostic MissingServer(string path, DockerfileServerLaunch launch) => new(path, 0, 0, MissingServerMessage(launch)) {
			Severity = DiagnosticSeverity.Information,
			ProviderName = "Container Manager",
			HelpLink = HelpUrl,
		};
	}

	/// <summary>
	/// Registers docker-langserver at startup when it is installed. When it is not, each Dockerfile that opens gets an Error
	/// List message with a link to the manual, and the search runs again, so installing the server needs no restart.
	/// </summary>
	[Contribution]
	public sealed class RegisterDockerfileLanguageServerCommand : Command, IDocumentEventsListener
	{
		readonly SemaphoreSlim gate = new(1, 1);
		readonly HashSet<string> reported = new(StringComparer.Ordinal);
		DiagnosticsReporter? reporter;
		IDisposable? subscription;
		bool registered;

		public override CommandConfiguration CommandConfiguration => new("Register the Dockerfile language server") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			if (await TryRegisterAsync(null, cancellationToken))
				return;
			subscription = await Extensibility.Documents().SubscribeAsync(this, DockerfileLanguage.PathPattern, cancellationToken);
			// Files the IDE restored before the subscription.
			foreach (string path in await Extensibility.Documents().GetOpenDocumentPathsAsync(cancellationToken))
				if (System.Text.RegularExpressions.Regex.IsMatch(path, DockerfileLanguage.PathPattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase))
					await TryRegisterAsync(path, cancellationToken);
		}

		/// <summary>Registers the server if it is found now; otherwise says on <paramref name="path"/> what is missing.</summary>
		async Task<bool> TryRegisterAsync(string? path, CancellationToken cancellationToken)
		{
			await gate.WaitAsync(cancellationToken);
			try {
				if (registered)
					return true;
				var launch = DockerfileServerLocator.Locate();
				if (launch.Executable != null) {
					await Extensibility.Languages().RegisterLanguageServerAsync(
						new LanguageServerRegistration("dockerfile", DockerfileLanguage.Extensions, launch.Executable, launch.Arguments) {
							FileNamePatterns = DockerfileLanguage.FileNamePatterns,
						}, cancellationToken);
					registered = true;
					if (reporter != null)
						await reporter.ClearDiagnosticsAsync(cancellationToken);
					reported.Clear();
					return true;
				}
				if (path != null && reported.Add(path)) {
					reporter ??= Extensibility.Languages().GetDiagnosticsReporter("ContainerManager.Dockerfile");
					await reporter.ReportDiagnosticAsync(DockerfileLanguage.MissingServer(path, launch), cancellationToken);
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

	/// <param name="Executable">The program to start; null when the server cannot run.</param>
	/// <param name="NodeMissing">With no executable: the server is there but Node.js is not.</param>
	public sealed record DockerfileServerLaunch(string? Executable, IReadOnlyList<string> Arguments, bool NodeMissing = false);

	/// <summary>
	/// Finds docker-langserver, the command of the npm package dockerfile-language-server-nodejs: OD_DOCKERFILE_LSP_BIN, then
	/// the PATH, then the usual npm folders. An IDE started from the desktop often has a PATH without Node.js (nvm), so the
	/// package's script runs with the node next to it instead of through its "env node" line.
	/// </summary>
	public static class DockerfileServerLocator
	{
		public const string OverrideVariable = "OD_DOCKERFILE_LSP_BIN";
		public const string Package = "dockerfile-language-server-nodejs";

		public static DockerfileServerLaunch Locate()
			=> Locate(Environment.GetEnvironmentVariable(OverrideVariable), SearchFolders().ToArray(), OperatingSystem.IsWindows());

		public static DockerfileServerLaunch Locate(string? overridePath, IReadOnlyList<string> folders, bool isWindows)
		{
			if (!string.IsNullOrWhiteSpace(overridePath))
				return File.Exists(overridePath) ? Launch(Path.GetFullPath(overridePath), folders, isWindows) : new(null, []);
			foreach (string folder in folders) {
				string script = Path.Combine(folder, "node_modules", Package, "bin", "docker-langserver");
				if (isWindows && File.Exists(script))
					return Launch(script, [folder, .. folders], isWindows);
				string command = Path.Combine(folder, isWindows ? "docker-langserver.cmd" : "docker-langserver");
				if (File.Exists(command))
					return Launch(command, [folder, .. folders], isWindows);
			}
			return new(null, []);
		}

		static DockerfileServerLaunch Launch(string command, IReadOnlyList<string> folders, bool isWindows)
		{
			if (!IsNodeScript(command))
				return new(command, ["--stdio"]);
			string? node = folders.Select(folder => Path.Combine(folder, isWindows ? "node.exe" : "node")).FirstOrDefault(File.Exists);
			return node == null ? new(null, [], NodeMissing: true) : new(node, [command, "--stdio"]);
		}

		// A version manager's shim (Volta, pnpm) is a program or shell script of its own and starts as it is.
		static bool IsNodeScript(string command)
		{
			using var reader = new StreamReader(command);
			var start = new char[64];
			int read = reader.ReadBlock(start, 0, start.Length);
			string line = new string(start, 0, read).Split('\n')[0];
			return line.StartsWith("#!", StringComparison.Ordinal) && line.Contains("node", StringComparison.Ordinal);
		}

		static IEnumerable<string> SearchFolders()
		{
			foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
				if (Path.IsPathFullyQualified(folder))
					yield return folder;
			if (OperatingSystem.IsWindows()) {
				yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm");
				yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs");
				yield break;
			}
			yield return "/opt/homebrew/bin";
			yield return "/usr/local/bin";
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			yield return Path.Combine(home, ".npm-global", "bin");
			string nvm = Path.Combine(home, ".nvm", "versions", "node");
			if (Directory.Exists(nvm))
				foreach (string version in Directory.GetDirectories(nvm).OrderByDescending(d => Version.TryParse(Path.GetFileName(d).TrimStart('v'), out var v) ? v : new Version(0, 0)))
					yield return Path.Combine(version, "bin");
		}
	}
}
