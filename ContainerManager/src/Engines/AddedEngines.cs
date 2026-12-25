using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.ContainerManager
{
	/// <summary>An engine the user added by hand: a program that takes Docker's or Podman's commands, with an environment of its own.</summary>
	public sealed partial record AddedEngine(string Name, string Program, IReadOnlyDictionary<string, string> Environment)
	{
		public const string IdPrefix = "opendevelop.added:";

		/// <summary>The name is what the choice of a solution is kept by; another program or environment under it is still the same engine.</summary>
		public string Id => IdPrefix + Name.ToLowerInvariant();

		/// <summary>The address of its server, where the environment says one.</summary>
		public string? Address => Environment.GetValueOrDefault("DOCKER_HOST") ?? Environment.GetValueOrDefault("CONTAINER_HOST");

		internal ContainerEngine Engine => new(Id, Name, Path.GetFileNameWithoutExtension(Program)) { Detail = Address ?? Program };
		internal string NotFoundMessage => $"'{Program}' was not found. Correct it in Tools > Options > Containers.";

		// A value may have a semicolon of its own, as a list of folders does on Windows.
		[GeneratedRegex(@"(?:^|;)\s*(?<name>[^\s=;][^=;]*)=(?<value>.*?)(?=;\s*[^\s=;][^=;]*=|;?\s*$)", RegexOptions.Singleline)]
		private static partial Regex Variables();

		/// <summary>"DOCKER_HOST=ssh://me@build; DOCKER_API_VERSION=1.43"</summary>
		public static IReadOnlyDictionary<string, string> ParseEnvironment(string text)
		{
			var result = new Dictionary<string, string>();
			foreach (Match match in Variables().Matches(text))
				result[match.Groups["name"].Value.Trim()] = match.Groups["value"].Value.Trim();
			return result;
		}
	}

	/// <summary>Tools &gt; Options &gt; Containers. The IDE builds the page from the declaration.</summary>
	static class ContainerSettings
	{
		static readonly SettingCategory category = new("containerManager", "Containers");

		[Contribution]
		public static Setting<ArraySettingItem[]> AddedEngines { get; } = Create();

		static Setting<ArraySettingItem[]> Create()
		{
			var setting = Setting.ObjectArray("ICSharpCode.ContainerManager.AddedEngines", "More container engines", [
				new ArraySettingItemProperty.String("name", "Name", "") { MaxStringLength = 60, Example = "Build server", Uniqueness = SettingUniquenessConstraint.CaseInsensitive },
				new ArraySettingItemProperty.String("program", "Program", "docker") { Example = "docker" },
				new ArraySettingItemProperty.String("environment", "Environment", "") { Example = "DOCKER_HOST=ssh://me@build" },
			], []);
			setting.ParentCategory = category;
			setting.Description = "Engines that are not found by themselves, for the list in the Containers windows. The program takes the commands of Docker or Podman; it is a full path or a name on the PATH. "
				+ "Its environment is written NAME=value; NAME=value and kept as plain text, so do not put a password there.";
			return setting;
		}

		public static IReadOnlyList<AddedEngine> Read(IEnumerable<ArraySettingItem> items) => items
			.Select(i => (Name: i.GetValue<string>("name").Trim(), Program: i.GetValue<string>("program").Trim(), Environment: i.GetValue<string>("environment")))
			// A row that the user has not filled in yet
			.Where(i => i.Name.Length > 0 && i.Program.Length > 0)
			.Select(i => new AddedEngine(i.Name, i.Program, AddedEngine.ParseEnvironment(i.Environment))).DistinctBy(e => e.Id).ToArray();
	}

	/// <summary>Makes an engine of each row. A program that says it is Podman is one, whatever its name; any other counts as Docker.</summary>
	public sealed class AddedEngineFinder(Func<CancellationToken, Task<IReadOnlyList<AddedEngine>>> read, Func<string, string?> locate, Func<IReadOnlyDictionary<string, string>, ICommandRunner> createRunner)
	{
		public async Task<IReadOnlyList<CliContainerRuntime>> FindAsync(CancellationToken ct) =>
			await Task.WhenAll((await read(ct).ConfigureAwait(false)).Select(e => CreateAsync(e, ct))).ConfigureAwait(false);

		async Task<CliContainerRuntime> CreateAsync(AddedEngine engine, CancellationToken ct)
		{
			string? Locate() => locate(engine.Program);
			var runner = createRunner(engine.Environment);
			bool isPodman = false;
			// An engine whose program is missing is listed all the same, and says so: the user asked for it.
			if (Locate() is { } program) {
				try {
					var version = await runner.RunAsync(program, ["--version"], ct).ConfigureAwait(false);
					isPodman = version.StandardOutput.StartsWith("podman", StringComparison.OrdinalIgnoreCase);
				} catch (ContainerOperationException) {
					// Its state tells the reason.
				}
			}
			return isPodman ? new PodmanRuntime(Locate, runner, engine) : new DockerRuntime(Locate, runner, engine);
		}

		/// <summary>A full path as it is, or a name as <see cref="DockerEngineFinder"/> looks for one.</summary>
		public static string? Locate(string program) => Path.IsPathFullyQualified(program) ? File.Exists(program) ? program : null
			: program.Contains('/') || program.Contains('\\') ? null
			: DockerEngineFinder.Locate(OperatingSystem.IsWindows() && program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program[..^4] : program);
	}
}
