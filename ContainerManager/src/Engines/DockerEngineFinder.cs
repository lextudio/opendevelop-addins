using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Finds Docker's contexts and Podman's connections, each an engine of its own.</summary>
	public sealed class DockerEngineFinder(Func<string, string?> locate, ICommandRunner runner)
	{
		public static DockerEngineFinder CreateDefault() => new(Locate, new ProcessCommandRunner());

		public async Task<IReadOnlyList<CliContainerRuntime>> FindAsync(CancellationToken ct)
		{
			var result = new List<CliContainerRuntime>();
			string? docker = locate("docker"), podman = locate("podman");
			if (docker != null) {
				string? version = await RunAsync(docker, ct, "--version").ConfigureAwait(false);
				// Podman may answer to the name docker. It prints other JSON, so it counts as what it is.
				bool isPodman = version?.StartsWith("podman", StringComparison.OrdinalIgnoreCase) == true;
				if (isPodman)
					podman ??= docker;
				if (isPodman || version == null)
					docker = null;
			}
			if (docker != null) {
				var contexts = await ItemsAsync(docker, ct, "context", "ls", "--format", "{{json .}}").ConfigureAwait(false);
				foreach (var context in contexts)
					if (ContainerJson.Str(context, "Name") is { Length: > 0 } name)
						result.Add(new DockerRuntime(() => docker, runner, name, ContainerJson.Str(context, "DockerEndpoint"), ContainerJson.Find(context, "Current")?.ValueKind == JsonValueKind.True));
				if (result.Count == 0)
					result.Add(new DockerRuntime(() => docker, runner, "default"));
			}
			if (podman != null) {
				var connections = await ItemsAsync(podman, ct, "system", "connection", "list", "--format", "json").ConfigureAwait(false);
				// On Linux it runs containers itself; elsewhere only through a connection, and without one it says what to do.
				if (OperatingSystem.IsLinux() || connections.Count == 0)
					result.Add(new PodmanRuntime(() => podman, runner));
				foreach (var connection in connections)
					if (ContainerJson.Str(connection, "Name") is { Length: > 0 } name)
						result.Add(new PodmanRuntime(() => podman, runner, name, ContainerJson.Str(connection, "URI"), !OperatingSystem.IsLinux() && ContainerJson.Find(connection, "Default")?.ValueKind == JsonValueKind.True));
			}
			return result;
		}

		async Task<string?> RunAsync(string tool, CancellationToken ct, params string[] arguments)
		{
			try {
				var result = await runner.RunAsync(tool, arguments, ct).ConfigureAwait(false);
				return result.Succeeded ? result.StandardOutput : null;
			} catch (ContainerOperationException) {
				return null;
			}
		}

		async Task<IReadOnlyList<JsonElement>> ItemsAsync(string tool, CancellationToken ct, params string[] arguments)
		{
			try {
				return ContainerJson.Items(await RunAsync(tool, ct, arguments).ConfigureAwait(false) ?? "").ToArray();
			} catch (ContainerOperationException) {
				return [];
			}
		}

		internal static string? Locate(string tool) => Locate(tool, OperatingSystem.IsWindows(), Environment.GetEnvironmentVariable, Exists);

		/// <summary>Desktop programs leave links behind that lead nowhere once they are gone.</summary>
		static bool Exists(string path) => File.Exists(path) && new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true) is not { Exists: false };

		/// <summary>PATH first, then where the installers put the tools: a program started from the Dock or the Start menu may have a short PATH.</summary>
		public static string? Locate(string tool, bool isWindows, Func<string, string?> variable, Func<string, bool> fileExists)
		{
			var folders = (variable("PATH") ?? "").Split(isWindows ? ';' : ':', StringSplitOptions.RemoveEmptyEntries).Select(f => f.Trim('"')).ToList();
			void Add(string? root, params string[] below)
			{
				if (!string.IsNullOrEmpty(root))
					folders.AddRange(below.Select(b => root + b));
			}
			if (isWindows) {
				Add(variable("ProgramFiles"), @"\Docker\Docker\resources\bin", @"\RedHat\Podman", @"\Rancher Desktop\resources\resources\win32\bin");
				Add(variable("LOCALAPPDATA"), @"\Programs\Podman", @"\Programs\Rancher Desktop\resources\resources\win32\bin");
			} else {
				Add("/", "usr/local/bin", "opt/homebrew/bin", "opt/podman/bin", "usr/bin");
				Add(variable("HOME"), "/.docker/bin", "/.orbstack/bin", "/.rd/bin");
			}
			return folders.Select(f => f.TrimEnd('/', '\\') + (isWindows ? "\\" + tool + ".exe" : "/" + tool)).FirstOrDefault(fileExists);
		}
	}
}
