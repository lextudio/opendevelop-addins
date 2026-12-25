using System.Collections.Generic;
using System.Linq;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>The words that a container or a build is asked for with, for tools that take Docker's options.</summary>
	public static class CliArguments
	{
		/// <summary>The one place the Run form becomes arguments; the window shows this exact list before running it.</summary>
		/// <param name="cpusFlag">The tool's flag for the CPU count: Apple's takes <c>-c</c>, the others <c>--cpus</c>.</param>
		public static IReadOnlyList<string> ToArguments(this ContainerSpecification container, string cpusFlag = "-c")
		{
			if (string.IsNullOrWhiteSpace(container.Image))
				throw new ContainerOperationException("An image is required.");
			var args = new List<string> { "run", "-d" };
			void Add(string flag, string? value)
			{
				if (!string.IsNullOrWhiteSpace(value))
					args.AddRange([flag, value]);
			}
			Add("--name", container.Name);
			foreach (string port in container.Ports)
				Add("-p", port);
			foreach (string variable in container.EnvironmentArguments())
				Add("-e", variable);
			foreach (string volume in container.Volumes)
				Add("-v", volume);
			Add(cpusFlag, container.Cpus is > 0 ? container.Cpus.ToString() : null);
			Add("-m", container.Memory);
			Add("--network", container.Network);
			Add("-w", container.WorkingDirectory);
			Add("--entrypoint", container.Entrypoint);
			args.Add(container.Image);
			args.AddRange(container.Command);
			return args;
		}

		/// <summary>"KEY=value", and "KEY" for one that takes its value from this computer.</summary>
		public static string[] EnvironmentArguments(this ContainerSpecification container) =>
			container.Environment.Select(e => e.Value == null ? e.Key : e.Key + "=" + e.Value).ToArray();

		/// <summary>The variables of such entries. The last of several with one name counts, as for the tools.</summary>
		public static IReadOnlyDictionary<string, string?> ParseEnvironment(IEnumerable<string> entries)
		{
			var result = new Dictionary<string, string?>();
			foreach (string entry in entries) {
				int equals = entry.IndexOf('=');
				result[equals < 0 ? entry : entry[..equals]] = equals < 0 ? null : entry[(equals + 1)..];
			}
			return result;
		}

		public static IReadOnlyList<string> ToArguments(this ImageBuild build) => string.IsNullOrWhiteSpace(build.File)
			? ["build", "-t", build.Tag, build.ContextFolder]
			: ["build", "-t", build.Tag, "-f", build.File, build.ContextFolder];
	}
}
