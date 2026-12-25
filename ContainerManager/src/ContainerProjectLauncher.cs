using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// F5 and Ctrl+F5 with a launch profile whose <c>commandName</c> is <c>Docker</c>, as Visual Studio writes it: the project, as
	/// the IDE built it, runs in a new container of a .NET image, which is removed when it ends.
	/// </summary>
	[Contribution]
	public sealed class ContainerProjectLauncher : ProjectLauncher
	{
		internal const string CommandName = "Docker";

		public override ProjectLauncherConfiguration ProjectLauncherConfiguration => ProjectLauncherConfiguration.ForLaunchProfiles(CommandName);

		public override async Task<bool> LaunchAsync(ProjectLaunchContext context, CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			var solution = await Extensibility.Workspaces().GetSolutionAsync(cancellationToken);
			var profile = solution?.Projects.FirstOrDefault(p => p.Path == context.ProjectPath)?.LaunchProfiles.FirstOrDefault(p => p.Name == context.LaunchProfile)
				?? throw new ContainerOperationException($"The launch profile '{context.LaunchProfile}' was not found.");
			var service = ContainerService.Default;
			var run = ContainerProjectRun.Create(context.ProjectPath, context.OutputAssemblyPath, profile, OperatingSystem.IsWindows());
			if (context.Debug)
				run.ThrowIfNotDebuggable();
			await ContainerEngines.UseForAsync(solution?.Path, cancellationToken);
			await service.RefreshAsync(cancellationToken);
			run.ThrowIfNotPossible(service.Engine.Engine, service.State, context.Debug);
			if (!await HasImageAsync(service, run.Image, cancellationToken))
				return true;

			if (context.Debug) {
				var command = await service.Engine.GetCommandLineAsync(new(CommandKind.RunAttached) { Specification = run.DebugSpecification() }, cancellationToken);
				await shell.StartDotNetDebuggingAsync(new DotNetDebugLaunch(run.DisplayName, command.Executable, command.Arguments, ContainerProjectRun.AdapterFolder, run.Program) {
					ProgramArguments = run.Arguments, WorkingDirectory = run.WorkingDirectory, Environment = run.Environment, ProjectPath = context.ProjectPath,
					ToolEnvironment = command.Environment,
				}, cancellationToken);
			} else {
				var command = await service.Engine.GetCommandLineAsync(new(CommandKind.RunInTerminal) { Specification = run.RunSpecification() }, cancellationToken);
				await shell.OpenTerminalAsync(new TerminalRequest(command.Executable, command.Arguments, Path.GetDirectoryName(context.ProjectPath)!, run.DisplayName, "container:run:" + run.ContainerName) { Environment = command.Environment }, cancellationToken);
			}
			if (run.BrowserAddress != null)
				_ = OpenBrowserAsync(run.HostPort!.Value, run.BrowserAddress);
			// The Containers window shows it, and that it is gone, at its next refresh.
			_ = service.RefreshAsync(CancellationToken.None);
			return true;
		}

		/// <summary>Whether the image is there, downloaded now if the user agrees; false when they do not.</summary>
		async Task<bool> HasImageAsync(ContainerService service, string image, CancellationToken cancellationToken)
		{
			if (ContainerLensText.FindImage(service, image) != null)
				return true;
			if (!await Extensibility.Shell().ShowPromptAsync($"The image {image} is not on this computer. Download it?", PromptOptions.OKCancel, cancellationToken))
				return false;
			if (!await service.ExecuteAsync(r => r.PullImageAsync(image, cancellationToken), cancellationToken))
				throw new ContainerOperationException(service.LastError ?? "The image could not be downloaded.");
			return true;
		}

		static readonly TimeSpan BrowserTimeout = TimeSpan.FromMinutes(1);

		/// <summary>Opens the browser once the program listens. It is not sent a request before, which could stop at a breakpoint.</summary>
		static async Task OpenBrowserAsync(int port, string address)
		{
			using var timeout = new CancellationTokenSource(BrowserTimeout);
			try {
				while (!await IsListeningAsync(port, timeout.Token))
					await Task.Delay(300, timeout.Token);
				using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true });
			} catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception) {
				// It never listened (it ended, or waits at a breakpoint), or there is no browser.
			}
		}

		/// <summary>The runtime accepts a connection to a published port before the program does, but then closes it at once.</summary>
		static async Task<bool> IsListeningAsync(int port, CancellationToken cancellationToken)
		{
			try {
				using var client = new TcpClient();
				await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
				var read = client.GetStream().ReadAsync(new byte[1], cancellationToken).AsTask();
				return await Task.WhenAny(read, Task.Delay(300, cancellationToken)) != read;
			} catch (Exception ex) when (ex is SocketException or IOException) {
				return false;
			}
		}
	}

	/// <summary>Gives a project a launch profile that runs it in a container, and shows it.</summary>
	[Contribution]
	public sealed class AddContainerLaunchProfileCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Add Container Launch Profile") {
			Placements = [CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			VisibleWhen = ActivationConstraint.ActiveProjectCapability("Managed"),
			Icon = "Icons.16x16.Container",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var workspaces = Extensibility.Workspaces();
			var project = await workspaces.GetActiveProjectAsync(context, cancellationToken);
			if (project == null)
				return;
			if (!project.IsRunnable) {
				await Extensibility.Shell().ShowPromptAsync(project.Name + " is not a program that can be started.", PromptOptions.WarningConfirm, cancellationToken);
				return;
			}
			if (!project.LaunchProfiles.Any(p => string.Equals(p.CommandName, ContainerProjectLauncher.CommandName, StringComparison.OrdinalIgnoreCase))) {
				string name = "Container";
				for (int i = 2; project.LaunchProfiles.Any(p => p.Name == name); i++)
					name = "Container " + i;
				await workspaces.UpdateAsync(batch => {
					// Without one of its own the project would only start in the container from now on.
					if (project.LaunchProfiles.Count == 0)
						batch.AddLaunchProfile(project.Path, project.Name, "Project");
					batch.AddLaunchProfile(project.Path, name, ContainerProjectLauncher.CommandName);
				}, cancellationToken);
			}
			await Extensibility.Documents().OpenDocumentAsync(Path.Combine(Path.GetDirectoryName(project.Path)!, "Properties", "launchSettings.json"), cancellationToken);
		}
	}

	/// <summary>
	/// What a launch profile makes of a built project: the image, the mounts, the ports and the program. On macOS and Linux the
	/// project's files are mounted at their own paths, so everything the build wrote down (static web assets, the content root)
	/// holds in the container too; a Windows path gets a Linux form.
	/// </summary>
	public sealed class ContainerProjectRun
	{
		/// <summary>Where the container sees the IDE's debug adapter.</summary>
		public const string AdapterFolder = "/opt/opendevelop/debugger";
		/// <summary>The .NET version the debug adapter needs.</summary>
		const int AdapterRuntime = 10;
		const string Repository = "mcr.microsoft.com/dotnet/";

		public string Image { get; private init; } = "";
		public string ContainerName { get; private init; } = "";
		public string DisplayName { get; private init; } = "";
		/// <summary>The assembly's path in the container.</summary>
		public string Program { get; private init; } = "";
		public string WorkingDirectory { get; private init; } = "";
		public IReadOnlyList<string> Arguments { get; private init; } = Array.Empty<string>();
		public IReadOnlyDictionary<string, string> Environment { get; private init; } = new Dictionary<string, string>();
		public IReadOnlyList<string> Volumes { get; private init; } = Array.Empty<string>();
		public IReadOnlyList<string> Ports { get; private init; } = Array.Empty<string>();
		/// <summary>The port of this computer the web server is reached at; null for a program that is none.</summary>
		public int? HostPort { get; internal init; }
		/// <summary>What to open once the server listens; null when the profile does not ask for it.</summary>
		public string? BrowserAddress { get; private init; }
		Version runtime = new();
		bool ownImage;

		public static ContainerProjectRun Create(string projectPath, string? assembly, LaunchProfileSnapshot profile, bool windowsPaths, Func<int>? freePort = null)
		{
			if (string.IsNullOrEmpty(assembly) || !File.Exists(assembly))
				throw new ContainerOperationException("The project has no built program. Build it first.");
			var (runtimeImage, version, isWeb) = ReadRuntime(assembly);
			string projectDirectory = Path.GetDirectoryName(projectPath)!, output = Path.GetDirectoryName(assembly)!;
			string name = Path.GetFileNameWithoutExtension(assembly);
			string? Property(string key) => profile.Properties.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

			// Its own files, and what a web project's build refers to elsewhere: other projects' and packages' wwwroot folders.
			var folders = new List<string> { projectDirectory };
			foreach (string folder in StaticWebAssetRoots(assembly).Prepend(output).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f)))) {
				if (Directory.Exists(folder) && !folders.Any(f => IsIn(folder, f)))
					folders.Add(folder);
			}

			var environment = new Dictionary<string, string>(profile.EnvironmentVariables);
			var ports = new List<string>((Property("ports") ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
			int? hostPort = null;
			if (isWeb) {
				int containerPort = WebPort(environment);
				// Without a port of this computer it leaves the choice to the launcher
				ports.RemoveAll(p => Regex.IsMatch(p, $"^{containerPort}(/tcp)?$"));
				string? published = ports.FirstOrDefault(p => Regex.IsMatch(p, $":{containerPort}(/tcp)?$"));
				if (published != null) {
					hostPort = int.TryParse(published.Split(':')[^2..][0], out int given) ? given : null;
				} else {
					hostPort = Property("httpPort") is not { } text ? (freePort ?? FreePort)()
						: int.TryParse(text, out int asked) && asked is > 0 and < 65536 ? asked
						: throw new ContainerOperationException($"'{text}' is not a port (httpPort of the launch profile '{profile.Name}').");
					// Only this computer: a program being debugged is not for the network.
					ports.Add($"127.0.0.1:{hostPort}:{containerPort}");
				}
			}
			string? address = hostPort == null ? null : "http://localhost:" + hostPort;
			string? image = Property("image");
			return new ContainerProjectRun {
				Image = image ?? runtimeImage,
				ownImage = image != null && !image.StartsWith(Repository, StringComparison.OrdinalIgnoreCase),
				runtime = version,
				ContainerName = ContainerNameFor(name),
				DisplayName = name + " in " + (address == null ? "a container" : "a container, " + address),
				Program = ContainerPath(assembly, windowsPaths),
				WorkingDirectory = profile.WorkingDirectory is { Length: > 0 } directory && directory[0] == '/' ? directory : ContainerPath(projectDirectory, windowsPaths),
				Arguments = SplitArguments(profile.CommandLineArguments ?? ""),
				Environment = environment,
				Volumes = folders.Select(f => f + ":" + ContainerPath(f, windowsPaths)).ToArray(),
				Ports = ports,
				HostPort = hostPort,
				BrowserAddress = address != null && Property("launchBrowser") == "true" ? BrowserAddressFor(address, Property("launchUrl")) : null,
			};
		}

		/// <summary>The adapter runs on the image's .NET, so an older one cannot be debugged. An image the profile names may have both.</summary>
		public void ThrowIfNotDebuggable()
		{
			if (!ownImage && runtime.Major < AdapterRuntime)
				throw new ContainerOperationException($"The debugger itself runs on .NET {AdapterRuntime}, and {Image} has only .NET {runtime.ToString(2)}. "
					+ $"Name an image that has both in \"image\" of the launch profile, target .NET {AdapterRuntime}, or start without debugging.");
		}

		/// <summary>The project runs from folders of this computer and its port is opened here, which not every engine can do.</summary>
		public void ThrowIfNotPossible(ContainerEngine engine, EngineState state, bool debug)
		{
			if (state.Status != EngineStatus.Running)
				throw new ContainerOperationException(state.Status == EngineStatus.Stopped ? "The container service is not running. Start it in Tools > Container Manager." : state.Message);
			if (state.Platform?.StartsWith("linux", StringComparison.OrdinalIgnoreCase) == false)
				throw new ContainerOperationException($"{engine.Name} runs {state.Platform} containers now. A project needs one that runs Linux containers.");
			if (!state.RunFeatures.Contains(RunFeature.HostFolders))
				throw new ContainerOperationException($"{engine.Name} cannot mount this computer's folders, so the project cannot run there. Choose another container engine.");
			if (HostPort != null && state.PublishedHost != null)
				throw new ContainerOperationException($"{engine.Name} publishes ports on {state.PublishedHost}, not on this computer, so the project cannot be opened there. Choose another container engine.");
			if (!state.Commands.Contains(debug ? CommandKind.RunAttached : CommandKind.RunInTerminal))
				throw new ContainerOperationException($"{engine.Name} cannot {(debug ? "debug" : "run")} a project.");
		}

		/// <summary>The container for the debugger, which adds the command that runs its adapter.</summary>
		public ContainerSpecification DebugSpecification() => new(Image) {
			Name = ContainerName, Ports = Ports,
			Volumes = Volumes.Append(DotNetDebugLaunch.AdapterFolderVariable + ":" + AdapterFolder + ":ro").ToArray(),
			Entrypoint = Entrypoint,
		};

		/// <summary>The container with the program itself.</summary>
		public ContainerSpecification RunSpecification() => new(Image) {
			Name = ContainerName, Ports = Ports, Volumes = Volumes, Entrypoint = Entrypoint, WorkingDirectory = WorkingDirectory,
			Environment = Environment.ToDictionary(e => e.Key, e => (string?)e.Value),
			Command = new[] { "dotnet", Program }.Concat(Arguments).ToArray(),
		};

		/// <summary>An image of the user's own may start its program by itself; Microsoft's do not, and some have no <c>env</c>.</summary>
		string? Entrypoint => ownImage ? "env" : null;

		/// <summary>The image with the frameworks a built program names, their version, and whether ASP.NET Core is one.</summary>
		static (string Image, Version Version, bool IsWeb) ReadRuntime(string assembly)
		{
			string path = Path.ChangeExtension(assembly, ".runtimeconfig.json");
			try {
				using var document = JsonDocument.Parse(File.ReadAllText(path));
				var options = document.RootElement.GetProperty("runtimeOptions");
				if (options.TryGetProperty("includedFrameworks", out _))
					throw new ContainerOperationException("A self-contained program is built for this computer and cannot run in a Linux container.");
				var frameworks = (options.TryGetProperty("frameworks", out var several) ? several.EnumerateArray().ToArray() : new[] { options.GetProperty("framework") })
					.Select(f => (Name: f.GetProperty("name").GetString() ?? "", Version: f.GetProperty("version").GetString() ?? "")).ToArray();
				if (frameworks.FirstOrDefault(f => f.Name is not ("Microsoft.NETCore.App" or "Microsoft.AspNetCore.App")).Name is { } other)
					throw new ContainerOperationException($"A program that needs {other} cannot run in a Linux container.");
				bool isWeb = frameworks.Any(f => f.Name == "Microsoft.AspNetCore.App");
				string text = frameworks[0].Version;
				var version = Version.Parse(text.Split('-')[0]);
				return (Repository + (isWeb ? "aspnet:" : "runtime:") + version.ToString(2) + (text.Contains('-') ? "-preview" : ""), version, isWeb);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or IndexOutOfRangeException) {
				throw new ContainerOperationException($"The program's frameworks could not be read from {path}: {ex.Message}");
			}
		}

		static IReadOnlyList<string> StaticWebAssetRoots(string assembly)
		{
			string path = Path.ChangeExtension(assembly, ".staticwebassets.runtime.json");
			try {
				if (!File.Exists(path))
					return Array.Empty<string>();
				using var document = JsonDocument.Parse(File.ReadAllText(path));
				return document.RootElement.GetProperty("ContentRoots").EnumerateArray().Select(r => r.GetString()).OfType<string>().Where(Path.IsPathFullyQualified).ToArray();
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException) {
				return Array.Empty<string>();
			}
		}

		static bool IsIn(string folder, string parent) => folder == parent || folder.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

		/// <summary>The port the server listens at in the container: the profile's, else 8080, which is also set, as an image may not.</summary>
		static int WebPort(Dictionary<string, string> environment)
		{
			if (environment.TryGetValue("ASPNETCORE_HTTP_PORTS", out string? ports) && int.TryParse(ports.Split(';')[0], out int port))
				return port;
			if (environment.TryGetValue("ASPNETCORE_URLS", out string? urls)) {
				var url = Regex.Match(urls, @"http://(?:\[[^\]]*\]|[^:/;]*)(?::(\d+))?", RegexOptions.IgnoreCase);
				if (url.Success)
					return url.Groups[1].Success ? int.Parse(url.Groups[1].Value) : 80;
			} else {
				environment["ASPNETCORE_HTTP_PORTS"] = "8080";
			}
			return 8080;
		}

		static int FreePort()
		{
			var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			try {
				return ((IPEndPoint)listener.LocalEndpoint).Port;
			} finally {
				listener.Stop();
			}
		}

		/// <summary>The profile's <c>launchUrl</c>: a path, or Visual Studio's <c>{Scheme}://{ServiceHost}:{ServicePort}/path</c>.</summary>
		static string BrowserAddressFor(string address, string? launchUrl)
		{
			string path = Regex.Replace(launchUrl ?? "", @"^\{Scheme\}://\{ServiceHost\}(:\{ServicePort\})?", "");
			return Uri.TryCreate(path, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https" ? absolute.ToString() : address + "/" + path.TrimStart('/');
		}

		/// <summary>New for each start: the one before may still be going away.</summary>
		static string ContainerNameFor(string assemblyName)
		{
			string name = Regex.Replace(assemblyName.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
			return (name.Length == 0 ? "app" : name.Length > 40 ? name[..40].TrimEnd('-') : name) + "-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
		}

		/// <summary>The same path on macOS and Linux; <c>C:\src\App</c> becomes <c>/c/src/App</c>.</summary>
		public static string ContainerPath(string path, bool windowsPaths)
		{
			if (!windowsPaths)
				return path;
			string slashes = path.Replace('\\', '/');
			return slashes.Length > 1 && slashes[1] == ':' ? "/" + char.ToLowerInvariant(slashes[0]) + slashes[2..] : slashes;
		}

		/// <summary>Splits as a command line does: at spaces outside double quotes; <c>\"</c> is a quote.</summary>
		public static IReadOnlyList<string> SplitArguments(string text)
		{
			var result = new List<string>();
			var current = new StringBuilder();
			bool quoted = false, any = false;
			for (int i = 0; i < text.Length; i++) {
				char c = text[i];
				if (c == '\\' && i + 1 < text.Length && text[i + 1] == '"') {
					current.Append(text[++i]);
					any = true;
				} else if (c == '"') {
					quoted = !quoted;
					any = true;
				} else if (char.IsWhiteSpace(c) && !quoted) {
					if (any)
						result.Add(current.ToString());
					current.Clear();
					any = false;
				} else {
					current.Append(c);
					any = true;
				}
			}
			if (any)
				result.Add(current.ToString());
			return result;
		}
	}
}
