using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace ICSharpCode.ContainerManager
{
	/// <summary>A .NET program that runs in a container.</summary>
	/// <param name="User">The user id it runs as.</param>
	/// <param name="HasDebuggerPipe">Whether its runtime opened the pipes a debugger connects to.</param>
	public sealed record ContainerProcess(int Id, string User, bool HasDebuggerPipe, IReadOnlyList<string> CommandLine)
	{
		/// <summary>"App" for <c>dotnet /app/App.dll</c> as for <c>/app/App</c>.</summary>
		public string Name => Path.GetFileNameWithoutExtension(
			(Path.GetFileName(CommandLine[0]) == "dotnet" ? CommandLine.Skip(1).FirstOrDefault(a => a.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) : null) ?? CommandLine[0]);
	}

	/// <summary>What a container has for debugging: its architecture, its <c>dotnet</c>, and the .NET programs that run in it.</summary>
	public sealed record ContainerPrograms(string Architecture, string? DotNetHost, IReadOnlyList<Version> Runtimes, IReadOnlyList<ContainerProcess> Processes)
	{
		const char Separator = '\u001f';

		/// <summary>
		/// Run in the container by its <c>sh</c>. The pipes tell a .NET program also when it runs as another user, whose memory map even
		/// root may not read there. They are named by process id and start time (field 22 of <c>stat</c>), which tells those of an earlier
		/// process apart, as after a restart of the container.
		/// </summary>
		public const string Script = """
			echo "arch=$(uname -m)"
			for h in dotnet /usr/share/dotnet/dotnet /usr/lib/dotnet/dotnet /usr/local/share/dotnet/dotnet; do
				if command -v "$h" >/dev/null 2>&1; then
					echo "host=$(command -v "$h")"
					"$h" --list-runtimes 2>/dev/null | while read -r n v r; do echo "runtime=$n $v"; done
					break
				fi
			done
			for d in /proc/[0-9]*; do
				p=${d#/proc/}
				[ "$p" = "$$" ] && continue
				c=$(tr '\0\n' '\037 ' < "$d/cmdline" 2>/dev/null) || continue
				[ -n "$c" ] || continue
				s=$(cat "$d/stat" 2>/dev/null) || continue
				s=${s##*) }
				set -- $s
				[ $# -ge 20 ] || continue
				shift 19
				t=$1
				u=
				while read -r k v r; do [ "$k" = Uid: ] && u=$v; done < "$d/status"
				if [ -e "/tmp/clr-debug-pipe-$p-$t-in" ]; then k=yes
				elif grep -q libcoreclr.so "$d/maps" 2>/dev/null; then k=no
				else case "${c%%"$(printf '\037')"*}" in dotnet|*/dotnet) k=no;; *) continue;; esac; fi
				echo "process=$p $u $k $c"
			done
			exit 0
			""";

		public static ContainerPrograms Parse(string output)
		{
			string architecture = "";
			string? host = null;
			var runtimes = new List<Version>();
			var processes = new List<ContainerProcess>();
			foreach (string line in output.Split('\n')) {
				int equals = line.IndexOf('=');
				if (equals < 0)
					continue;
				string value = line[(equals + 1)..].TrimEnd('\r');
				switch (line[..equals]) {
					case "arch":
						architecture = value switch { "aarch64" => "arm64", "x86_64" => "x64", _ => value };
						break;
					case "host":
						host = value;
						break;
					case "runtime":
						var words = value.Split(' ');
						if (words is ["Microsoft.NETCore.App", _, ..] && Version.TryParse(words[1].Split('-')[0], out var version))
							runtimes.Add(version);
						break;
					case "process":
						var parts = value.Split(' ', 4);
						if (parts.Length == 4 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int id)) {
							var command = parts[3].TrimEnd(Separator).Split(Separator);
							// The debugger's own adapter, of another session
							if (!command.Any(a => a.EndsWith("/SharpDbg.Cli.dll", StringComparison.Ordinal)))
								processes.Add(new ContainerProcess(id, parts[1], parts[2] == "yes", command));
						}
						break;
				}
			}
			return new ContainerPrograms(architecture, host, runtimes, processes);
		}

		/// <summary>The reason why the debugger cannot be used in this container; null when it can.</summary>
		public string? Refusal(string container)
		{
			if (Processes.Count == 0)
				return $"No .NET program runs in {container}.";
			if (!Processes.Any(p => p.HasDebuggerPipe))
				return RefusalOf(Processes[0], container);
			if (DotNetHost == null || !Runtimes.Any(r => r.Major >= AdapterRuntime))
				return $"The debugger itself runs on .NET {AdapterRuntime} or later, which {container} does not have"
					+ (Runtimes.Count > 0 ? $" (it has {string.Join(", ", Runtimes)})." : ".");
			return Architecture is "arm64" or "x64" ? null : $"There is no debugger for the architecture of {container} ({Architecture}).";
		}

		public static string? RefusalOf(ContainerProcess process, string container) => process.HasDebuggerPipe ? null
			: $"{process.Name} in {container} accepts no debugger: DOTNET_EnableDiagnostics may be 0 there, or /tmp may not be writable.";

		const int AdapterRuntime = 10;
	}

	/// <summary>Attaches the IDE's debugger to a .NET program in a running container. The program goes on running when the session stops.</summary>
	public sealed class ContainerDebugging(DebuggerShell shell, ContainerEngineClient engine)
	{
		const string AdapterFolder = "/opt/opendevelop/debugger-";

		/// <summary>
		/// Prints the folder that has all of the adapter's files at their size, if one has: an interrupted copy is not used. Arguments: the
		/// folder's name to try, which copies add something to, then size and name of each file.
		/// </summary>
		internal const string FindAdapterScript = """
			b=$1
			shift
			for d in "$b"*; do
				[ -d "$d" ] || continue
				(while [ $# -ge 2 ]; do
					[ -r "$d/$2" ] && [ "$(($(wc -c < "$d/$2")))" = "$1" ] || exit 1
					shift 2
				done) && { echo "$d"; break; }
			done
			exit 0
			""";

		internal static bool CanAttach(EngineState state) =>
			state.Operations.Contains(OperationKind.CopyFolder) && state.Operations.Contains(OperationKind.RunScript) && state.Commands.Contains(CommandKind.Exec);

		/// <param name="progress">Told what goes on; the first time, the adapter is copied into the container.</param>
		/// <returns>False when the user did not choose a program.</returns>
		public async Task<bool> AttachAsync(string container, Action<string> progress, CancellationToken cancellationToken)
		{
			var state = await engine.GetStateAsync(cancellationToken).ConfigureAwait(false);
			if (!CanAttach(state))
				throw new ContainerOperationException($"Attaching needs to copy the debugger into the container and to run it there, which is not available with {engine.Engine.Name}.");
			progress($"Looking for .NET programs in {container}...");
			string output;
			try {
				output = await engine.RunScriptAsync(container, ContainerPrograms.Script, Array.Empty<string>(), cancellationToken).ConfigureAwait(false);
			} catch (ContainerOperationException ex) {
				throw new ContainerOperationException($"The programs in {container} cannot be listed, for which it needs a shell (sh). {ex.Message}");
			}
			var programs = ContainerPrograms.Parse(output);
			if (programs.Refusal(container) is { } refusal)
				throw new ContainerOperationException(refusal);
			if (await ChooseAsync(container, programs.Processes, cancellationToken).ConfigureAwait(false) is not { } process)
				return false;
			if (ContainerPrograms.RefusalOf(process, container) is { } reason)
				throw new ContainerOperationException(reason);

			var adapter = await shell.PrepareAsync(programs.Architecture, cancellationToken).ConfigureAwait(false);
			string folder = AdapterFolder + adapter.Version;
			var files = Directory.GetFiles(adapter.Folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
				.SelectMany(f => new[] { new FileInfo(f).Length.ToString(CultureInfo.InvariantCulture), Path.GetRelativePath(adapter.Folder, f).Replace('\\', '/') });
			var find = files.Prepend(folder).ToArray();
			string found = (await engine.RunScriptAsync(container, FindAdapterScript, find, cancellationToken).ConfigureAwait(false)).Trim();
			if (found.Length == 0) {
				progress($"Copying the debugger into {container}...");
				// A name of its own: the tool would copy into a folder that is there, such as one of an interrupted copy.
				await engine.CopyToAsync(container, adapter.Folder, folder + "-" + Guid.NewGuid().ToString("N")[..6], cancellationToken).ConfigureAwait(false);
				found = (await engine.RunScriptAsync(container, FindAdapterScript, find, cancellationToken).ConfigureAwait(false)).Trim();
				if (found.Length == 0)
					throw new ContainerOperationException($"The debugger could not be copied into {container}.");
			}
			progress($"Attaching to {process.Name} in {container}...");
			// As the program's user: its runtime answers nobody else, not even root.
			var command = await engine.GetCommandLineAsync(new(CommandKind.Exec, container) { User = process.User }, cancellationToken).ConfigureAwait(false);
			await shell.AttachAsync(new DotNetDebugAttach($"{process.Name} in {container}", command.Executable, command.Arguments, found, process.Id) { DotNetHost = programs.DotNetHost!, ToolEnvironment = command.Environment }, cancellationToken).ConfigureAwait(false);
			return true;
		}

		async Task<ContainerProcess?> ChooseAsync(string container, IReadOnlyList<ContainerProcess> processes, CancellationToken cancellationToken)
		{
			if (processes.Count == 1)
				return processes[0];
			string list = string.Join(Environment.NewLine, processes.Select(p => $"{p.Id}: {string.Join(' ', p.CommandLine)}"));
			string? answer = await shell.AskAsync($"Several .NET programs run in {container}. Process id to attach to:{Environment.NewLine}{Environment.NewLine}{list}", new InputPromptOptions {
				Title = "Attach Debugger", DefaultText = processes.First(p => p.HasDebuggerPipe).Id.ToString(CultureInfo.InvariantCulture),
				Validation = new InputValidation(string.Join('|', processes.Select(p => p.Id)), "Enter one of the listed process ids."),
			}, cancellationToken).ConfigureAwait(false);
			return processes.FirstOrDefault(p => p.Id.ToString(CultureInfo.InvariantCulture) == answer?.Trim());
		}
	}

	/// <summary>What <see cref="ContainerDebugging"/> needs of the IDE; the tests have their own.</summary>
	public class DebuggerShell(OpenDevelopExtensibility? extensibility)
	{
		public virtual Task<DotNetDebugAdapter> PrepareAsync(string architecture, CancellationToken ct) => extensibility!.Shell().PrepareDotNetDebugAdapterAsync(architecture, ct);
		public virtual Task AttachAsync(DotNetDebugAttach attach, CancellationToken ct) => extensibility!.Shell().AttachDotNetDebuggerAsync(attach, ct);
		public virtual Task<string?> AskAsync(string message, InputPromptOptions options, CancellationToken ct) => extensibility!.Shell().ShowPromptAsync(message, options, ct);
	}
}
