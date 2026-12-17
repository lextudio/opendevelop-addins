using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;

namespace ICSharpCode.Aspire
{
	/// <summary>Finds the Aspire CLI: OD_ASPIRE, then PATH, then where its installers put it.</summary>
	public static class AspireLocator
	{
		public const string Override = "OD_ASPIRE";

		public static string? Locate() => ToolSearch.Locate("aspire", Override, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable, File.Exists, Known);

		static IEnumerable<string> Known(Func<string, string?> env)
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			var file = OperatingSystem.IsWindows() ? "aspire.exe" : "aspire";
			yield return Path.Combine(home, ".aspire", "bin", file);
			yield return Path.Combine(home, ".dotnet", "tools", file);
			if (!OperatingSystem.IsWindows()) {
				yield return "/opt/homebrew/bin/aspire";
				yield return "/usr/local/bin/aspire";
			}
		}
	}

	/// <summary>The Aspire CLI command lines this add-in uses, in one place (checked with Aspire CLI 17.0.2).</summary>
	public static class AspireCommands
	{
		static readonly Regex SafeCharacters = new(@"^[A-Za-z0-9._:=/\\, @+-]+$", RegexOptions.CultureInvariant);
		static readonly Regex ResourceNamePattern = new("^[A-Za-z_][A-Za-z0-9_-]*$", RegexOptions.CultureInvariant);
		static readonly string[] Quiet = { "--non-interactive", "--nologo" };

		/// <summary>No character that cmd.exe treats specially; only an npm install's aspire.cmd needs it.</summary>
		public static bool IsSafeForCmd(string value) => SafeCharacters.IsMatch(value);

		public static string[] Version() => new[] { "--version" };
		public static string[] Doctor() => With("doctor", "--format", "Json");
		public static string[] ListAppHosts() => With("ps", "--format", "Json");
		public static string[] Follow(string appHost) => With("describe", "--apphost", FullPath(appHost), "--follow", "--format", "Json");
		public static string[] Stop(string appHost) => With("stop", "--apphost", FullPath(appHost));

		/// <summary>For the terminal: the CLI builds and runs the AppHost and shows its progress; Ctrl+C there stops everything.
		/// Without --non-interactive the CLI first asks macOS to trust the development certificate, with a password prompt, and waits for
		/// the answer: pressing Run must not change the system's trust settings. Non-interactive, it only warns.</summary>
		public static string[] Run(string appHost) => With("run", "--apphost", FullPath(appHost));
		/// <summary>For the terminal: the CLI asks which integration (Redis, PostgreSQL, ...) and adds its package.</summary>
		public static string[] AddIntegration(string appHost) => new[] { "add", "--apphost", FullPath(appHost), "--nologo" };
		public static string[] Logs(string appHost, string resource) => new[] { "logs", Resource(resource), "--apphost", FullPath(appHost), "--follow", "--nologo" };

		public static readonly IReadOnlyList<string> ResourceActions = new[] { "start", "stop", "restart", "rebuild" };

		public static string[] OnResource(string appHost, string resource, string action)
		{
			if (!ResourceActions.Contains(action))
				throw new AspireException("Unknown resource command: " + action);
			return With("resource", Resource(resource), action, "--apphost", FullPath(appHost));
		}

		/// <summary>Creates an AppHost for the solution in the working directory. It does not add the project to the solution.</summary>
		public static string[] Init() => With("init", "--language", "csharp", "--suppress-agent-init");

		/// <summary>The starter solution: AppHost, service defaults, a web front end and an API. (aspire-empty makes a single file without a solution.)</summary>
		public static string[] New(string name, string output, bool useRedis)
			=> With("new", "aspire-starter", "--name", name, "--output", FullPath(output), "--use-redis-cache", useRedis ? "true" : "false",
				"--test-framework", "None", "--localhost-tld", "false", "--suppress-agent-init");

		static string[] With(params string[] arguments) => arguments.Concat(Quiet).ToArray();

		static string FullPath(string path) => Path.IsPathFullyQualified(path) ? path : throw new AspireException("A full path is needed: " + path);

		static string Resource(string name) => ResourceNamePattern.IsMatch(name) ? name : throw new AspireException("Not a resource name: " + name);
	}

	/// <summary>Runs the Aspire CLI. Tests replace it; the product uses <see cref="AspireProcess"/>.</summary>
	public interface IAspireProcess
	{
		Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken);

		/// <summary>Calls <paramref name="onLine"/> for every output line until the program ends or <paramref name="cancellationToken"/> stops it.</summary>
		Task StreamAsync(string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Action<string> onLine, CancellationToken cancellationToken);
	}

	public sealed class AspireProcess : IAspireProcess
	{
		// Set by the IDE's own MSBuild host; they would point the CLI's dotnet at another SDK than the one chosen in Options.
		static readonly string[] HostVariables = { "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBUILD_EXE_PATH", "DOTNET_HOST_PATH", "DOTNET_MSBUILD_SDK_RESOLVER_CLI_DIR" };

		public static void RemoveHostVariables(ProcessStartInfo info)
		{
			foreach (var name in HostVariables)
				info.Environment.Remove(name);
		}

		public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
		{
			using var process = Start(executable, arguments, workingDirectory, environment);
			var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
			await WaitAsync(process, Task.WhenAll(stdout, stderr), cancellationToken).ConfigureAwait(false);
			return new CommandResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
		}

		public async Task StreamAsync(string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Action<string> onLine, CancellationToken cancellationToken)
		{
			using var process = Start(executable, arguments, null, environment);
			async Task ReadAsync()
			{
				while (await process.StandardOutput.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
					onLine(line);
			}
			await WaitAsync(process, Task.WhenAll(ReadAsync(), process.StandardError.ReadToEndAsync(cancellationToken)), cancellationToken).ConfigureAwait(false);
		}

		static Process Start(string executable, IReadOnlyList<string> arguments, string? workingDirectory, IReadOnlyDictionary<string, string> environment)
		{
			var psi = ProcessCommandRunner.CreateStartInfo(executable, arguments, AspireCommands.IsSafeForCmd);
			if (workingDirectory != null)
				psi.WorkingDirectory = workingDirectory;
			RemoveHostVariables(psi);
			foreach (var (name, value) in environment)
				psi.Environment[name] = value;
			try {
				var process = Process.Start(psi) ?? throw new InvalidOperationException("no process");
				process.StandardInput.Close();
				return process;
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				throw new AspireException($"Cannot start '{Path.GetFileName(executable)}': {ex.Message}");
			}
		}

		static async Task WaitAsync(Process process, Task readers, CancellationToken cancellationToken)
		{
			try {
				await readers.ConfigureAwait(false);
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				await readers.ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
				throw;
			}
		}
	}

	/// <summary>The environment that makes the Aspire CLI use the .NET SDK chosen in Tools &gt; Options, and no other.</summary>
	public static class SdkEnvironment
	{
		public static IReadOnlyDictionary<string, string> For(string? dotnetPath, string? path)
		{
			if (string.IsNullOrEmpty(dotnetPath) || Path.GetDirectoryName(dotnetPath) is not { Length: > 0 } root)
				return new Dictionary<string, string>();
			return new Dictionary<string, string> {
				["DOTNET_ROOT"] = root,
				["PATH"] = string.IsNullOrEmpty(path) ? root : root + Path.PathSeparator + path,
			};
		}
	}

	/// <summary>The one place that runs the Aspire CLI, and what is known about the AppHost being watched. Every change raises one event.</summary>
	public sealed class AspireService
	{
		public const string NotFoundMessage = "The Aspire CLI (aspire) was not found. Install it as described at https://aspire.dev/get-started/install-cli/, "
			+ "or choose its location in Tools > Options > Aspire.";

		readonly IAspireProcess process;
		readonly Func<string?> locate;
		readonly object sync = new();
		readonly Dictionary<string, AspireResource> resources = new(StringComparer.Ordinal);

		public AspireService(IAspireProcess process, Func<string?> locate)
		{
			this.process = process;
			this.locate = locate;
		}

		/// <summary>The path chosen in Tools &gt; Options &gt; Aspire; empty means "find it". A chosen file that does not exist is reported, not replaced.</summary>
		public string? ConfiguredPath { get; set; }
		public IReadOnlyDictionary<string, string> Environment { get; set; } = new Dictionary<string, string>();
		public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
		/// <summary>Creating a project downloads the templates and restores packages the first time.</summary>
		public TimeSpan CreateTimeout { get; set; } = TimeSpan.FromMinutes(5);

		public string? Version { get; private set; }
		public RunningAppHost? Running { get; private set; }
		public string? LocatedPath => string.IsNullOrWhiteSpace(ConfiguredPath) ? locate() : File.Exists(ConfiguredPath.Trim()) ? ConfiguredPath.Trim() : null;
		public string RequirePath() => LocatedPath ?? throw new AspireException(string.IsNullOrWhiteSpace(ConfiguredPath)
			? NotFoundMessage : "The aspire chosen in Tools > Options > Aspire does not exist: " + ConfiguredPath);

		public IReadOnlyList<AspireResource> Resources {
			get { lock (sync) return resources.Values.Where(r => !r.IsInternal).OrderBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Name, StringComparer.Ordinal).ToArray(); }
		}

		public event EventHandler? Changed;

		public async Task<string> ReadVersionAsync(CancellationToken ct)
		{
			Version = null;
			try {
				var text = (await RunAsync(AspireCommands.Version(), null, Timeout, ct).ConfigureAwait(false)).Trim();
				return Version = text.Split('+', '\n')[0].Trim();
			} finally {
				Changed?.Invoke(this, EventArgs.Empty);
			}
		}

		/// <summary>The running instance of <paramref name="appHost"/>, or null.</summary>
		public async Task<RunningAppHost?> FindRunningAsync(string appHost, CancellationToken ct)
		{
			var hosts = AspireJson.ReadAppHosts(await RunAsync(AspireCommands.ListAppHosts(), null, Timeout, ct).ConfigureAwait(false));
			var wanted = RealPath.Of(appHost);
			return hosts.FirstOrDefault(h => string.Equals(RealPath.Of(h.Path), wanted, RealPath.Comparison));
		}

		/// <summary>Follows the resources of <paramref name="host"/> until it stops or <paramref name="ct"/> is cancelled, and then forgets them.</summary>
		public async Task FollowAsync(RunningAppHost host, string appHost, CancellationToken ct)
		{
			lock (sync) resources.Clear();
			Running = host;
			Changed?.Invoke(this, EventArgs.Empty);
			try {
				await process.StreamAsync(RequirePath(), AspireCommands.Follow(appHost), Environment, line => {
					if (AspireJson.ReadResource(line) is not { } resource)
						return;
					lock (sync) {
						// A restart reports one nameless state between the old process and the new one; keep the last known state instead.
						if (resource.State.Length == 0 && resources.ContainsKey(resource.Name))
							return;
						resources[resource.Name] = resource;
					}
					Changed?.Invoke(this, EventArgs.Empty);
				}, ct).ConfigureAwait(false);
			} finally {
				lock (sync) resources.Clear();
				Running = null;
				Changed?.Invoke(this, EventArgs.Empty);
			}
		}

		public Task StopAsync(string appHost, CancellationToken ct) => RunAsync(AspireCommands.Stop(appHost), null, Timeout, ct);
		public Task OnResourceAsync(string appHost, string resource, string action, CancellationToken ct) => RunAsync(AspireCommands.OnResource(appHost, resource, action), null, CreateTimeout, ct);
		public Task CreateAppAsync(string name, string output, bool useRedis, CancellationToken ct) => RunAsync(AspireCommands.New(name, output, useRedis), null, CreateTimeout, ct);

		public async Task<IReadOnlyList<string>> DoctorAsync(CancellationToken ct)
		{
			// doctor exits with an error when a check fails, and still prints the result.
			var result = await InvokeAsync(AspireCommands.Doctor(), null, Timeout, ct).ConfigureAwait(false);
			return AspireJson.ReadDoctorProblems(result.StdOut);
		}

		/// <summary>Runs <c>aspire init</c> for the solution in <paramref name="solutionDirectory"/> and returns the AppHost project it made.</summary>
		public async Task<string> CreateAppHostAsync(string solutionDirectory, CancellationToken ct)
		{
			if (Directory.EnumerateFiles(solutionDirectory).Count(f => Path.GetExtension(f).ToLowerInvariant() is ".sln" or ".slnx") > 1)
				throw new AspireException("The solution's folder holds several solution files, and aspire init cannot choose one by itself. Run it in a terminal, then add the AppHost project to the solution.");
			var before = AppHostFiles(solutionDirectory).ToHashSet(StringComparer.Ordinal);
			await RunAsync(AspireCommands.Init(), solutionDirectory, CreateTimeout, ct).ConfigureAwait(false);
			return AppHostFiles(solutionDirectory).FirstOrDefault(f => !before.Contains(f))
				?? throw new AspireException("aspire init finished but made no AppHost project in " + solutionDirectory + ".");
		}

		static IEnumerable<string> AppHostFiles(string directory)
			=> Directory.EnumerateDirectories(directory, "*AppHost").SelectMany(d => Directory.EnumerateFiles(d, "*.csproj"));

		async Task<string> RunAsync(IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan limit, CancellationToken ct)
		{
			var result = await InvokeAsync(arguments, workingDirectory, limit, ct).ConfigureAwait(false);
			if (result.ExitCode != 0)
				throw new AspireException(Describe(result, arguments));
			return result.StdOut;
		}

		async Task<CommandResult> InvokeAsync(IReadOnlyList<string> arguments, string? workingDirectory, TimeSpan limit, CancellationToken ct)
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(limit);
			try {
				return await process.RunAsync(RequirePath(), arguments, workingDirectory, Environment, timeout.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
				throw new AspireException($"aspire {arguments[0]} did not finish within {limit.TotalSeconds:0} seconds.");
			}
		}

		static string Describe(CommandResult result, IReadOnlyList<string> arguments)
		{
			var text = string.IsNullOrWhiteSpace(result.StdErr) ? result.StdOut : result.StdErr;
			var message = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(4));
			return message.Length > 0 ? JsonRead.Truncate(message) : $"aspire {arguments[0]} failed with exit code {result.ExitCode}.";
		}
	}

	/// <summary>A path with every symbolic link resolved, so that the CLI's path (/private/tmp) equals the IDE's (/tmp).</summary>
	public static class RealPath
	{
		public static StringComparison Comparison => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

		public static string Of(string path) => Of(path, 0);

		static string Of(string path, int depth)
		{
			var full = Path.GetFullPath(path);
			var root = Path.GetPathRoot(full) ?? "";
			var current = root;
			try {
				foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)) {
					current = Path.Combine(current, part);
					FileSystemInfo info = Directory.Exists(current) ? new DirectoryInfo(current) : new FileInfo(current);
					if (info.Exists && info.ResolveLinkTarget(returnFinalTarget: true) is { } target)
						current = depth < 20 ? Of(target.FullName, depth + 1) : target.FullName; // the target's own folders can be links too
				}
				return current;
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return full;
			}
		}
	}
}
