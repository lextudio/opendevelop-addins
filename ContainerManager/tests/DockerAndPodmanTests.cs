using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using Xunit;

namespace ContainerManager.Tests;

/// <summary>
/// Podman and Docker against what Podman 4.9.3 and Docker 29.1.3 printed (Recordings). What these did not print, such as Windows containers
/// and an image without a name, is written here after Docker's documentation.
/// </summary>
public class DockerAndPodmanTests
{
	static CancellationToken Token => TestContext.Current.CancellationToken;

	static string Podman(string name) => Recording("podman-4.9.3", name);
	static string Recording(string engine, string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Recordings", engine, name + ".json"));

	static CommandResult Ok(string text) => new(0, text, "");

	static FakeRunner PodmanRunner(string containers = "containers") => new() {
		Respond = args => Ok(string.Join(' ', args.Take(2)) switch {
			"container ls" => Podman(containers), "image ls" => Podman("images"), "volume ls" => Podman("volumes"), "network ls" => Podman("networks"),
			"container stats" => Podman("stats"), "system df" => Podman("df"), "info --format" => Podman("info"), _ => "",
		}),
	};

	static readonly ResourceKind[] everything = Enum.GetValues<ResourceKind>();

	[Fact]
	public async Task Podman_IsReadAsItPrints()
	{
		var podman = new ContainerEngineClient(new PodmanRuntime(() => "/usr/bin/podman", PodmanRunner()));
		var state = await podman.GetStateAsync(Token);
		Assert.Equal((EngineStatus.Running, "4.9.3", "linux/arm64"), (state.Status, state.Version, state.Platform));
		Assert.Contains(RunFeature.HostFolders, state.RunFeatures);
		Assert.True(ContainerDebugging.CanAttach(state));
		Assert.DoesNotContain(OperationKind.StopEngine, state.Operations);

		var all = await podman.ListAsync(everything, Token);
		Assert.Empty(all.Errors);
		var web = all.Containers!.Single(c => c.Id == "web");
		Assert.Equal((ContainerStatus.Running, "docker.io/library/nginx:alpine"), (web.Status, web.Image));
		Assert.Equal(["0.0.0.0:8080->80/tcp", "127.0.0.1:5300->53/udp"], web.Ports.Select(p => p.ToString()));
		Assert.Equal(all.Images!.Count, all.Images.Select(i => i.Reference).Distinct().Count());
		Assert.Contains(all.Images, i => i.Reference == "docker.io/library/alpine:latest" && i.SizeBytes == 8953975);
		Assert.Contains(all.Images, i => i.Reference == "localhost/mine:1");
		Assert.Equal(new VolumeResource("data") { Driver = "local", Location = "/var/lib/containers/storage/volumes/data/_data" }, Assert.Single(all.Volumes!));
		Assert.Contains(new NetworkResource("net1") { Driver = "bridge", Subnet = "10.89.5.0/24", Gateway = "10.89.5.1" }, all.Networks!);
		Assert.True(all.Networks!.Single(n => n.Name == "podman").BuiltIn);
		Assert.Equal(new StatisticsSample("web") { CpuPercent = 6.39, MemoryBytes = 0, MemoryLimitBytes = 3195000000, NetworkReceivedBytes = 716, NetworkSentBytes = 266, Processes = 6 }, Assert.Single(all.Statistics!));
		Assert.Contains(new DiskUsageLine(ResourceKind.Containers, 3, 1, 25215, 10821), all.DiskUsage!);
		Assert.Equal(3, all.DiskUsage!.Count);
		Assert.Contains(new EngineProperty("Operating system", "ubuntu 24.04"), all.Facts!);
		Assert.Contains(new EngineProperty("Runs as root", "Yes"), all.Facts!);
	}

	[Fact]
	public async Task Podman_AStoppedContainer() =>
		Assert.Equal(ContainerStatus.Stopped, (await new PodmanRuntime(() => "podman", PodmanRunner("containers-stopped")).ListContainersAsync(Token)).Single(c => c.Id == "web").Status);

	[Fact]
	public async Task Podman_LooksForAShortNameWhereDockerDoes()
	{
		var runner = new FakeRunner();
		var podman = new PodmanRuntime(() => "podman", runner, "machine");
		await podman.PullImageAsync("nginx", Token);
		await podman.PullImageAsync("ghcr.io/a/b:2", Token);
		await podman.PruneAsync(ResourceKind.Volumes, Token);
		Assert.Equal(["--connection machine image pull docker.io/library/nginx:latest", "--connection machine image pull ghcr.io/a/b:2", "--connection machine volume prune --force"],
			runner.Calls.Select(c => string.Join(' ', c)));
	}

	[Fact]
	public async Task AnImageBuiltWithPodman_IsTheOneOfTheComposeFile()
	{
		var service = new ContainerService(new ContainerEngineClient(new PodmanRuntime(() => "podman", PodmanRunner())));
		await service.RefreshAsync(Token);
		Assert.Equal("localhost/mine:1", ContainerLensText.FindImage(service, "mine:1")?.Reference);
		Assert.NotNull(ContainerLensText.FindImage(service, "alpine"));
		Assert.Null(ContainerLensText.FindImage(service, "mine:2"));
	}

	const string DockerInfo = """{"ServerVersion":"29.1.0","OSType":"linux","Architecture":"aarch64","NCPU":8,"MemTotal":8321499136,"Name":"docker-desktop","OperatingSystem":"Docker Desktop","DockerRootDir":"/var/lib/docker"}""";

	static FakeRunner DockerRunner(string info = DockerInfo) => new() {
		Respond = args => Ok(string.Join(' ', args.SkipWhile(a => a is "--context" or "desktop" or "default").Take(2)) switch {
			"container ls" => """
				{"ID":"4c01db0b339c","Image":"nginx:alpine","Names":"web","Ports":"0.0.0.0:8080->80/tcp, [::]:8080->80/tcp, 127.0.0.1:7000-7001->7000-7001/udp, 443/tcp","State":"running","Status":"Up 2 minutes"}
				{"ID":"aa01db0b339c","Image":"redis","Names":"cache","Ports":"","State":"paused","Status":"Up 2 minutes (Paused)"}
				""",
			"image ls" => """
				{"Digest":"<none>","ID":"b7c9a0f7fce2","Repository":"nginx","Size":"53.6MB","Tag":"alpine"}
				{"Digest":"<none>","ID":"c7c9a0f7fce2","Repository":"<none>","Size":"1.093GB","Tag":"<none>"}
				""",
			"volume ls" => """{"Driver":"local","Mountpoint":"/var/lib/docker/volumes/data/_data","Name":"data","Scope":"local","Size":"N/A"}""",
			"network ls" => """
				{"Driver":"bridge","ID":"1","Name":"bridge","Scope":"local"}
				{"Driver":"bridge","ID":"2","Name":"mine","Scope":"local"}
				""",
			"container stats" => """{"BlockIO":"0B / 0B","CPUPerc":"0.07%","Container":"4c","ID":"4c","MemPerc":"0.1%","MemUsage":"7.5MiB / 7.75GiB","Name":"web","NetIO":"1.17kB / 0B","PIDs":"9"}""",
			"system df" => """
				{"Active":"1","Reclaimable":"53.6MB (50%)","Size":"107.2MB","TotalCount":"2","Type":"Images"}
				{"Active":"0","Reclaimable":"1kB","Size":"1kB","TotalCount":"3","Type":"Build Cache"}
				""",
			"info --format" => info, _ => "",
		}),
	};

	[Fact]
	public async Task Docker_IsReadAsItPrints()
	{
		string containers = "containers";
		string Docker(string name) => Recording("docker-29.1.3", name);
		var runner = new FakeRunner {
			Respond = args => Ok(string.Join(' ', args.SkipWhile(a => a is "--context" or "default").Take(2)) switch {
				"--version" => "Docker version 29.1.3, build 29.1.3-0ubuntu3~24.04.2", "context ls" => Docker("contexts"), "info --format" => Docker("info"),
				"container ls" => Docker(containers), "image ls" => Docker("images"), "volume ls" => Docker("volumes"), "network ls" => Docker("networks"),
				"container stats" => Docker("stats"), "system df" => Docker("df"), _ => "",
			}),
		};
		var found = Assert.Single(await new DockerEngineFinder(t => t == "docker" ? "/usr/bin/docker" : null, runner).FindAsync(Token));
		Assert.Equal(("opendevelop.docker:default", "Docker", "unix:///var/run/docker.sock", 50), (found.Engine.Id, found.Engine.Name, found.Engine.Detail, found.Engine.Priority));
		var docker = new ContainerEngineClient(found);
		var state = await docker.GetStateAsync(Token);
		Assert.Equal((EngineStatus.Running, "29.1.3", "linux/arm64"), (state.Status, state.Version, state.Platform));

		var all = await docker.ListAsync(everything, Token);
		Assert.Empty(all.Errors);
		Assert.Equal([("idle", ContainerStatus.Created), ("plain", ContainerStatus.Paused), ("web", ContainerStatus.Running)], all.Containers!.Select(c => (c.Id, c.Status)));
		Assert.Equal(["127.0.0.1:7000->7000/udp", "127.0.0.1:7001->7001/udp", "0.0.0.0:8080->80/tcp"], all.Containers![2].Ports.Select(p => p.ToString()));
		Assert.Equal([("alpine:latest", 13600000L), ("localhost:5000/app:1", 13600000L)], all.Images!.Select(i => (i.Reference, i.SizeBytes!.Value)));
		Assert.Equal(new VolumeResource("data") { Driver = "local", Location = "/var/lib/docker/volumes/data/_data" }, Assert.Single(all.Volumes!));
		Assert.Equal([("bridge", true), ("host", true), ("net1", false), ("none", true)], all.Networks!.Select(n => (n.Name, n.BuiltIn)));
		Assert.Equal((0d, 1010L, 126L, 1), all.Statistics!.Where(s => s.ContainerId == "web").Select(s => (s.CpuPercent!.Value, s.NetworkReceivedBytes!.Value, s.NetworkSentBytes!.Value, s.Processes!.Value)).Single());
		Assert.Equal([new(ResourceKind.Images, 1, 1, 13700000, 13700000), new(ResourceKind.Containers, 3, 1, 16380, 8192), new(ResourceKind.Volumes, 1, 1, 0, 0)], all.DiskUsage!);
		Assert.Contains(new EngineProperty("Operating system", "Ubuntu 24.04.5 LTS"), all.Facts!);

		containers = "containers-stopped";
		Assert.Equal(ContainerStatus.Stopped, (await docker.ListAsync(ResourceKind.Containers, r => r.Containers, Token)).Single(c => c.Id == "plain").Status);
	}

	[Fact]
	public async Task Docker_IsReadAsDocumented()
	{
		var runner = DockerRunner();
		var docker = new ContainerEngineClient(new DockerRuntime(() => "/usr/local/bin/docker", runner, "desktop", "unix:///run/docker.sock"));
		Assert.Equal(("opendevelop.docker:desktop", "Docker (desktop)"), (docker.Engine.Id, docker.Engine.Name));
		var state = await docker.GetStateAsync(Token);
		Assert.Equal((EngineStatus.Running, "29.1.0", "linux/arm64", null), (state.Status, state.Version, state.Platform, state.PublishedHost));

		var all = await docker.ListAsync(everything, Token);
		Assert.Empty(all.Errors);
		Assert.Equal([ContainerStatus.Running, ContainerStatus.Paused], all.Containers!.Select(c => c.Status));
		Assert.Equal(["0.0.0.0:8080->80/tcp", "127.0.0.1:7000->7000/udp", "127.0.0.1:7001->7001/udp"], all.Containers![0].Ports.Select(p => p.ToString()));
		Assert.Equal([("nginx:alpine", 53600000L), ("c7c9a0f7fce2", 1093000000L)], all.Images!.Select(i => (i.Reference, i.SizeBytes!.Value)));
		Assert.Null(Assert.Single(all.Volumes!).CapacityBytes);
		Assert.Equal([true, false], all.Networks!.Select(n => n.BuiltIn));
		Assert.Equal((0.07, 7864320L, 1170L, 9), (all.Statistics![0].CpuPercent, all.Statistics[0].MemoryBytes, all.Statistics[0].NetworkReceivedBytes, all.Statistics[0].Processes));
		Assert.Equal(new DiskUsageLine(ResourceKind.Images, 2, 1, 107200000, 53600000), Assert.Single(all.DiskUsage!));
		Assert.All(runner.Calls, c => Assert.Equal(["--context", "desktop"], c.Take(2)));
	}

	[Fact]
	public async Task Docker_WithoutItsEngine_SaysWhy()
	{
		var docker = new DockerRuntime(() => "docker", DockerRunner("""{"ServerErrors":["Cannot connect to the Docker daemon at unix:///x"],"ClientInfo":{}}"""), "default");
		var state = await docker.GetStateAsync(Token);
		Assert.Equal(EngineStatus.Stopped, state.Status);
		Assert.Contains("Cannot connect to the Docker daemon", state.Message);
		Assert.DoesNotContain(OperationKind.StartEngine, state.Operations);
	}

	[Fact]
	public async Task Docker_WithWindowsContainers_HasNoShOfTheirs()
	{
		var state = await new DockerRuntime(() => "docker", DockerRunner(DockerInfo.Replace("linux", "windows").Replace("aarch64", "x86_64")), "default").GetStateAsync(Token);
		Assert.Equal("windows/amd64", state.Platform);
		Assert.DoesNotContain(CommandKind.Shell, state.Commands);
		Assert.False(ContainerDebugging.CanAttach(state));
	}

	[Theory]
	[InlineData("unix:///var/run/docker.sock", null)]
	[InlineData("npipe:////./pipe/docker_engine", null)]
	[InlineData("tcp://127.0.0.1:2375", null)]
	[InlineData("ssh://core@127.0.0.1:50000/run/podman/podman.sock", null)]
	[InlineData("ssh://me@build.example", "build.example")]
	[InlineData("", null)]
	public async Task AnEngineOnAnotherComputer_HasNoFoldersOfThisOne(string address, string? host)
	{
		var state = await new DockerRuntime(() => "docker", DockerRunner(), "desktop", address).GetStateAsync(Token);
		Assert.Equal(host, state.PublishedHost);
		Assert.Equal(host == null, state.RunFeatures.Contains(RunFeature.HostFolders));
	}

	[Fact]
	public async Task AProjectAndADebugger_GetTheirCommands()
	{
		var docker = new ContainerEngineClient(new DockerRuntime(() => "/bin/docker", new FakeRunner(), "desktop"));
		var project = new ContainerSpecification("aspnet:11") { Volumes = ["/src:/src"], Cpus = 2 };
		var run = await docker.GetCommandLineAsync(new(CommandKind.RunAttached) { Specification = project }, Token);
		Assert.Equal("--context desktop container run --security-opt label=disable -i --rm -v /src:/src --cpus 2 aspnet:11", string.Join(' ', run.Arguments));
		Assert.Equal("docker --context desktop container run -d -v /src:/src --cpus 2 aspnet:11", await docker.PreviewAsync(project));
		Assert.Equal("--context desktop container exec -i -u 1654 web", string.Join(' ', (await docker.GetCommandLineAsync(new(CommandKind.Exec, "web") { User = "1654" }, Token)).Arguments));
		var runner = new FakeRunner();
		await new PodmanRuntime(() => "podman", runner).CopyToAsync("web", "/debugger", "/opt/x", Token);
		Assert.Equal(["container", "cp", "/debugger", "web:/opt/x"], Assert.Single(runner.Calls));
	}

	[Fact]
	public async Task EveryContextAndConnection_IsAnEngine()
	{
		var runner = new FakeRunner {
			Respond = args => string.Join(' ', args.Take(2)) switch {
				"--version" => Ok("Docker version 29.1.0, build 1"),
				"context ls" => Ok("""
					{"Current":false,"DockerEndpoint":"unix:///var/run/docker.sock","Name":"default"}
					{"Current":true,"DockerEndpoint":"unix:///Users/me/.orbstack/run/docker.sock","Name":"orbstack"}
					"""),
				"system connection" => Ok("""[{"Name":"machine","URI":"ssh://core@127.0.0.1:5000/run/podman.sock","Default":true},{"Name":"machine-root","URI":"ssh://root@127.0.0.1:5000/run/podman.sock","Default":false}]"""),
				_ => new CommandResult(1, "", "unknown"),
			},
		};
		var engines = (await new DockerEngineFinder(t => "/bin/" + t, runner).FindAsync(Token)).Select(r => r.Engine).ToArray();
		Assert.Equal(["Docker", "Docker (orbstack)"], engines.Take(2).Select(e => e.Name));
		Assert.Equal("opendevelop.docker:orbstack", engines.MaxBy(e => e.Priority)!.Id);
		Assert.Equal(["Podman (machine)", "Podman (machine-root)"], engines.TakeLast(2).Select(e => e.Name));
		Assert.Equal(OperatingSystem.IsLinux(), engines.Any(e => e.Name == "Podman"));
	}

	[Fact]
	public async Task PodmanUnderTheNameDocker_IsPodmanOnce()
	{
		var runner = new FakeRunner { Respond = args => args[0] == "--version" ? Ok("podman version 4.9.3") : Ok("[]") };
		var only = Assert.Single(await new DockerEngineFinder(t => t == "docker" ? "/usr/bin/docker" : null, runner).FindAsync(Token));
		Assert.Equal(("Podman", "/usr/bin/docker"), (only.Engine.Name, only.GetCommandLine(new(CommandKind.Logs, "x")).Executable));
		Assert.Equal("Podman", Assert.Single(await new DockerEngineFinder(t => "/usr/bin/" + t, runner).FindAsync(Token)).Engine.Name);
		Assert.Empty(await new DockerEngineFinder(_ => null, runner).FindAsync(Token));
		// A docker that does not even say its version is none.
		Assert.Empty(await new DockerEngineFinder(t => t == "docker" ? "/gone" : null, new FakeRunner { Respond = _ => new CommandResult(126, "", "") }).FindAsync(Token));
	}

	[Fact]
	public void ATool_IsFoundWithoutAPath()
	{
		string? Mac(string path) => DockerEngineFinder.Locate("docker", false, n => n switch { "PATH" => "/usr/bin:/bin", "HOME" => "/Users/me", _ => null }, f => f == path);
		Assert.Equal("/Users/me/.orbstack/bin/docker", Mac("/Users/me/.orbstack/bin/docker"));
		Assert.Equal("/usr/local/bin/docker", Mac("/usr/local/bin/docker"));
		Assert.Null(Mac("/elsewhere/docker"));
		Assert.Equal(@"C:\Program Files\Docker\Docker\resources\bin\docker.exe", DockerEngineFinder.Locate("docker", true,
			n => n == "ProgramFiles" ? @"C:\Program Files" : null, f => f.StartsWith(@"C:\Program Files\Docker", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task AnEngineRememberedFromBefore_IsLookedFor()
	{
		var source = new CliEngineSource([], _ => Task.FromResult<IReadOnlyList<CliContainerRuntime>>([new PodmanRuntime(() => "podman", PodmanRunner())]));
		Assert.Equal(EngineStatus.Running, (await source.GetStateAsync("opendevelop.podman:", Token)).Status);
		await Assert.ThrowsAsync<ContainerOperationException>(() => source.GetStateAsync("opendevelop.podman:gone", Token));
	}
}
