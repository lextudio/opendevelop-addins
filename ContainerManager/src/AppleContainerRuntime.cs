using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Apple's <c>container</c> CLI (macOS 26, Apple silicon). Top-level verbs, its own JSON, and a system service to start.</summary>
	public sealed class AppleContainerRuntime : CliContainerRuntime
	{
		public AppleContainerRuntime() : this(ContainerCliLocator.Locate, new ProcessCommandRunner()) { }

		public AppleContainerRuntime(Func<string?> locate, ICommandRunner runner) : base(locate, runner) { }

		public override string CliName => "container";

		protected override string NotFoundMessage =>
			"The 'container' tool was not found. It needs macOS 26 on Apple silicon; install it from github.com/apple/container or set OD_CONTAINER_CLI.";

		protected override IReadOnlyList<ContainerInfo> ParseContainers(string json) => ContainerJson.ParseContainers(json);
		protected override IReadOnlyList<ImageInfo> ParseImages(string json) => ContainerJson.ParseImages(json);

		protected override IReadOnlyList<ContainerStats> ParseStats(string json) => ContainerJson.ParseStats(json);
		protected override IReadOnlyList<VolumeInfo> ParseVolumes(string json) => ContainerJson.ParseVolumes(json);
		protected override IReadOnlyList<NetworkInfo> ParseNetworks(string json) => ContainerJson.ParseNetworks(json);

		protected override string[] QuietRunOptions => new[] { "--progress", "none" };

		protected override string[] StatsOptions => new[] { "--no-stream" };
		// Without --all the tool removes only untagged images.
		protected override string[] PruneOptions(PruneTarget target) => target == PruneTarget.Images ? new[] { "--all" } : Array.Empty<string>();

		public override bool SupportsCopy => true;

		public override Task CopyToAsync(string id, string folder, string target, CancellationToken ct = default) =>
			RunCheckedAsync(Container("copy", folder, Operand(id) + ":" + target), ct);

		public override bool SupportsDiskUsage => true;

		public override async Task<IReadOnlyList<DiskUsage>> GetDiskUsageAsync(CancellationToken ct = default) =>
			ContainerJson.ParseDiskUsage(await RunCheckedAsync(new[] { "system", "df", "--format", "json" }, ct));

		public override async Task<IReadOnlyList<EngineFact>> GetEngineFactsAsync(CancellationToken ct = default)
		{
			var result = await Runner.RunAsync(Executable, new[] { "system", "status", "--format", "json" }, ct);
			// An older tool prints this report as text only.
			return result.Succeeded ? ContainerJson.ParseEngineFacts(result.StandardOutput) : Array.Empty<EngineFact>();
		}

		public override async Task<RuntimeStatus> GetStatusAsync(CancellationToken ct = default)
		{
			var exe = LocatedExecutable;
			if (exe == null)
				return new RuntimeStatus(false, false, null, OperatingSystem.IsMacOS()
					? "The 'container' tool was not found. Install it from github.com/apple/container or set OD_CONTAINER_CLI."
					: "Apple's container tool is only available on macOS.");
			var version = await Runner.RunAsync(exe, new[] { "--version" }, ct);
			var status = await Runner.RunAsync(exe, new[] { "system", "status" }, ct);
			var text = (status.StandardOutput + status.StandardError).Trim();
			var running = status.Succeeded && text.Contains("running", StringComparison.OrdinalIgnoreCase)
				&& !text.Contains("not running", StringComparison.OrdinalIgnoreCase);
			return new RuntimeStatus(true, running, version.Succeeded ? version.StandardOutput.Trim() : null,
				running ? "Container service is running." : "The container service is not running. Use Start System.");
		}

		public override Task StartSystemAsync(CancellationToken ct = default) => RunCheckedAsync(new[] { "system", "start" }, ct);
		public override Task StopSystemAsync(CancellationToken ct = default) => RunCheckedAsync(new[] { "system", "stop" }, ct);
	}
}
