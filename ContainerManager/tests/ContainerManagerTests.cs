using System.Runtime.InteropServices;
using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using Xunit;

namespace ContainerManager.Tests;

sealed class FakeRunner : ICommandRunner
{
	public List<string[]> Calls { get; } = new();
	public Func<string[], CommandResult> Respond { get; set; } = _ => new CommandResult(0, "", "");

	public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
	{
		var args = arguments.ToArray();
		Calls.Add(args);
		return Task.FromResult(Respond(args));
	}
}

public class ContainerJsonTests
{
	const string ContainersJson = """
		[{"status":"running","networks":[{"address":"192.168.64.3/24"}],
		  "configuration":{"id":"web","image":{"reference":"docker.io/library/nginx:latest"},
		    "publishedPorts":[{"hostAddress":"0.0.0.0","hostPort":8080,"containerPort":80,"proto":"tcp"}],
		    "resources":{"cpus":4,"memoryInBytes":1073741824}}},
		 {"status":"stopped","configuration":{"id":"db","image":{"reference":"postgres:16"}}}]
		""";

	[Fact]
	public void ParsesContainers()
	{
		var list = ContainerJson.ParseContainers(ContainersJson);
		Assert.Equal(2, list.Count);
		Assert.Equal("web", list[0].Id);
		Assert.Equal("docker.io/library/nginx:latest", list[0].Image);
		Assert.Equal(ContainerStatus.Running, list[0].Status);
		Assert.Equal("192.168.64.3/24", list[0].Address);
		Assert.Equal("0.0.0.0:8080->80/tcp", list[0].Ports.Single().ToString());
		Assert.Equal(4, list[0].Cpus);
		Assert.Equal(1073741824L, list[0].MemoryBytes);
		Assert.Equal(ContainerStatus.Stopped, list[1].Status);
		Assert.Empty(list[1].Ports);
		Assert.Null(list[1].Cpus);
	}

	[Fact]
	public void KeysAreCaseInsensitiveAndMissingFieldsTolerated()
	{
		var list = ContainerJson.ParseContainers("""[{"Status":"Running","Configuration":{"ID":"x"}}]""");
		Assert.Equal("x", list.Single().Id);
		Assert.Equal(ContainerStatus.Running, list.Single().Status);
		Assert.Equal("", list.Single().Image);
	}

	[Fact]
	public void ParsesImages()
	{
		var list = ContainerJson.ParseImages("""[{"reference":"docker.io/library/alpine:latest","descriptor":{"digest":"sha256:abc","size":1234}}]""");
		Assert.Equal("docker.io/library/alpine:latest", list.Single().Reference);
		Assert.Equal("sha256:abc", list.Single().Digest);
		Assert.Equal(1234L, list.Single().SizeBytes);
	}

	[Fact]
	public void EmptyOutputIsEmptyListAndGarbageIsAnError()
	{
		Assert.Empty(ContainerJson.ParseContainers(""));
		Assert.Throws<ContainerOperationException>(() => ContainerJson.ParseContainers("not json"));
	}
}

public class RealCliSampleTests
{
	// Captured from container 1.7.1 on macOS 27 (arm64), trimmed to the fields the add-in reads.
	const string Container = """[{"configuration":{"id":"odtest","image":{"descriptor":{"digest":"sha256:6944","size":9218},"reference":"docker.io/library/alpine:latest"},"publishedPorts":[{"containerPort":80,"count":1,"hostAddress":"0.0.0.0","hostPort":8081,"proto":"tcp"}],"resources":{"cpus":4,"memoryInBytes":1073741824}},"id":"odtest","status":{"networks":[{"hostname":"odtest","ipv4Address":"192.168.64.2/24"}],"state":"running"}}]""";
	const string Image = """[{"configuration":{"descriptor":{"digest":"sha256:6944","size":9218},"name":"docker.io/library/alpine:latest"},"id":"6944","variants":[{"digest":"sha256:ca85","size":4206972}]}]""";

	[Fact]
	public void ParsesRealContainer()
	{
		var c = ContainerJson.ParseContainers(Container).Single();
		Assert.Equal("odtest", c.Id);
		Assert.Equal("docker.io/library/alpine:latest", c.Image);
		Assert.Equal(ContainerStatus.Running, c.Status);
		Assert.Equal("192.168.64.2/24", c.Address);
		Assert.Equal("0.0.0.0:8081->80/tcp", c.Ports.Single().ToString());
		Assert.Equal(4, c.Cpus);
	}

	[Fact]
	public void ParsesRealImage()
	{
		var i = ContainerJson.ParseImages(Image).Single();
		Assert.Equal("docker.io/library/alpine:latest", i.Reference);
		Assert.Equal("sha256:6944", i.Digest);
		Assert.Equal(4206972L, i.SizeBytes);
	}
}

public class CliArgumentsTests
{
	[Fact]
	public void BuildsArgumentsInOrder()
	{
		var args = new ContainerSpecification("nginx") {
			Name = "web", Ports = new[] { "8080:80" }, Environment = CliArguments.ParseEnvironment(["A=1"]),
			Volumes = new[] { "/a:/b" }, Cpus = 2, Memory = "1G", Command = new[] { "sleep", "9" },
		}.ToArguments();
		Assert.Equal(new[] { "run", "-d", "--name", "web", "-p", "8080:80", "-e", "A=1", "-v", "/a:/b", "-c", "2", "-m", "1G", "nginx", "sleep", "9" }, args);
	}

	[Fact]
	public void ValuesWithShellSyntaxStayOneArgument()
	{
		var args = new ContainerSpecification("img") { Environment = CliArguments.ParseEnvironment(["X=a; rm -rf /"]) }.ToArguments();
		Assert.Contains("X=a; rm -rf /", args);
	}

	[Fact]
	public void ImageIsRequired() =>
		Assert.Throws<ContainerOperationException>(() => new ContainerSpecification("").ToArguments());

	[Fact]
	public void BuildArguments() =>
		Assert.Equal(new[] { "build", "-t", "app:1", "-f", "Containerfile", "/src" }, new ImageBuild("/src", "app:1") { File = "Containerfile" }.ToArguments());
}

public class ContainerPresetTests
{
	[Fact]
	public void PresetsBecomeTheDocumentedRunCommand()
	{
		var azurite = Assert.IsType<ContainerPreset>(ContainerPresets.Find("Azurite"));
		Assert.Equal(new[] { "run", "-d", "--name", "azurite", "-p", "10000:10000", "-p", "10001:10001", "-p", "10002:10002", "mcr.microsoft.com/azure-storage/azurite" },
			azurite.ToSpecification().ToArguments());
		var cosmos = ContainerPresets.Find("cosmosdb")!.ToSpecification();
		Assert.Equal("mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-latest", cosmos.Image);
		Assert.Equal(new[] { "8081:8081", "1234:1234", "8080:8080" }, cosmos.Ports);
	}

	[Fact]
	public void TheFormValuesFollowTheNewContainerFormOrder()
	{
		var values = ContainerPresets.Find("azurite")!.ToFormValues();
		Assert.Equal(8, values.Length);
		Assert.Equal("mcr.microsoft.com/azure-storage/azurite", values[0]);
		Assert.Equal("azurite", values[1]);
		Assert.Equal("10000:10000, 10001:10001, 10002:10002", values[2]);
		Assert.All(values[3..], v => Assert.Equal("", v));
	}

	[Fact]
	public void OnlyANewPresetNameRefillsTheForm()
	{
		var typed = new[] { "cosmosdb", "x", "", "", "", "", "4", "", "" };
		var refilled = Assert.IsType<string[]>(ContainerPresets.Refill(typed, 0));
		Assert.Equal("cosmosdb", refilled[0]);
		Assert.Equal("mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-latest", refilled[1]);
		Assert.Equal("cosmosdb-emulator", refilled[2]);
		Assert.Equal("", refilled[6]);   // a preset also clears CPUs: it replaces the whole form
		Assert.Null(ContainerPresets.Refill(typed, 1));                                   // editing another field never reapplies the preset
		Assert.Null(ContainerPresets.Refill(new[] { "not-a-preset", "my/image" }, 0));    // an unknown name leaves the form alone
	}

	[Fact]
	public void EveryPresetHasAnImageAPortAndNotes()
	{
		Assert.All(ContainerPresets.All, p => {
			Assert.Contains("/", p.Image);
			Assert.NotEmpty(p.Ports);
			Assert.NotEmpty(p.Notes);
			Assert.All(p.Ports, port => Assert.Matches(@"^\d+:\d+$", port));
		});
		Assert.Equal(ContainerPresets.All.Count, ContainerPresets.All.Select(p => p.Name).Distinct().Count());
	}
}

public class AppleContainerRuntimeTests
{
	static (AppleContainerRuntime Runtime, FakeRunner Runner) Create(string? exe = "/usr/local/bin/container")
	{
		var runner = new FakeRunner();
		return (new AppleContainerRuntime(() => exe, runner), runner);
	}

	[Fact]
	public async Task StopMapsToOneCommand()
	{
		var (rt, runner) = Create();
		await rt.StopAsync("web");
		Assert.Equal(new[] { "stop", "web" }, runner.Calls.Single());
	}

	[Fact]
	public async Task ListUsesJsonFormat()
	{
		var (rt, runner) = Create();
		runner.Respond = _ => new CommandResult(0, "[]", "");
		await rt.ListContainersAsync();
		await rt.ListImagesAsync();
		Assert.Equal(new[] { "list", "--all", "--format", "json" }, runner.Calls[0]);
		Assert.Equal(new[] { "image", "list", "--format", "json" }, runner.Calls[1]);
	}

	[Fact]
	public async Task FailureCarriesStderr()
	{
		var (rt, runner) = Create();
		runner.Respond = _ => new CommandResult(1, "", "no such container");
		var ex = await Assert.ThrowsAsync<ContainerOperationException>(() => rt.DeleteAsync("x"));
		Assert.Contains("no such container", ex.Message);
	}

	[Fact]
	public async Task OperandStartingWithDashIsRejectedBeforeRunning()
	{
		var (rt, runner) = Create();
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.StopAsync("--all"));
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public async Task MissingToolReportsUnavailable()
	{
		var (rt, runner) = Create(null);
		var status = await rt.GetStatusAsync();
		Assert.False(status.Available);
		Assert.Empty(runner.Calls);
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.StopAsync("web"));
	}

	[Fact]
	public async Task StatusDetectsRunningService()
	{
		var (rt, runner) = Create();
		runner.Respond = a => a[0] == "--version" ? new CommandResult(0, "container 0.5.0\n", "")
			: new CommandResult(0, "apiserver is running", "");
		var status = await rt.GetStatusAsync();
		Assert.True(status.Available);
		Assert.True(status.ServiceRunning);
		Assert.Equal("container 0.5.0", status.Version);
	}

	[Fact]
	public async Task StatusDetectsStoppedService()
	{
		var (rt, runner) = Create();
		runner.Respond = a => a[0] == "--version" ? new CommandResult(0, "container 0.5.0", "")
			: new CommandResult(1, "", "apiserver is not running");
		Assert.False((await rt.GetStatusAsync()).ServiceRunning);
	}

	[Fact]
	public void ShellAndLogsCommandsForTerminal()
	{
		var (rt, _) = Create();
		Assert.Equal(new[] { "exec", "-it", "web", "sh" }, rt.ShellCommand("web").Arguments);
		Assert.Equal(new[] { "logs", "-f", "web" }, rt.LogsCommand("web").Arguments);
	}
}

public class LocatorTests
{
	[Fact]
	public void NotMacOSIsNull() =>
		Assert.Null(ContainerCliLocator.Locate(false, _ => null, _ => true));

	[Fact]
	public void OverrideWinsOverPath() =>
		Assert.Equal("/x/container", ContainerCliLocator.Locate(true,
			n => n == ContainerCliLocator.OverrideVariable ? "/x/container" : "/usr/bin", _ => true));

	[Fact]
	public void MissingOverrideDoesNotFallBack() =>
		Assert.Null(ContainerCliLocator.Locate(true,
			n => n == ContainerCliLocator.OverrideVariable ? "/gone" : "/usr/bin", p => p != "/gone"));

	[Fact]
	public void FallsBackToInstallerLocation() =>
		Assert.Equal("/usr/local/bin/container", ContainerCliLocator.Locate(true, _ => null, p => p == "/usr/local/bin/container"));
}

public class ServiceTests
{
	[Fact]
	public async Task FailedOperationIsRecordedAndSnapshotRefreshed()
	{
		var runner = new FakeRunner();
		runner.Respond = a => a[0] switch {
			"--version" => new CommandResult(0, "container 1", ""),
			"system" => new CommandResult(0, "running", ""),
			"stop" => new CommandResult(1, "", "boom"),
			_ => new CommandResult(0, "[]", ""),
		};
		var service = new ContainerService(new ContainerEngineClient(new AppleContainerRuntime(() => "/c", runner)));
		var changes = 0;
		service.Changed += (_, _) => changes++;
		Assert.False(await service.ExecuteAsync(r => r.StopAsync("web")));
		Assert.Contains("boom", service.LastError);
		Assert.True(service.ServiceRunning);
		Assert.Equal(1, changes);
	}
}

public class WslcTests
{
	// Shaped from wslc's ToContainerOutput / ToImageOutput in microsoft/WSL (not captured from a live Windows machine).
	const string ContainerLines =
		"{\"ID\":\"3f2a1b9c8d7e\",\"Image\":\"alpine:latest\",\"Names\":\"web\",\"State\":\"running\",\"Status\":\"Up 3 seconds\",\"Ports\":\"0.0.0.0:8080->80/tcp, 443->443/tcp\"}\n" +
		"{\"ID\":\"aaaa\",\"Image\":\"redis\",\"Names\":\"\",\"State\":\"exited\",\"Ports\":\"\"}\n";
	const string ImageLines =
		"{\"ID\":\"sha256:abc\",\"Repository\":\"docker.io/library/alpine\",\"Tag\":\"latest\",\"Digest\":\"sha256:ddd\",\"Size\":\"4.2MB\"}\n" +
		"{\"ID\":\"sha256:def\",\"Repository\":\"<none>\",\"Tag\":\"<none>\",\"Digest\":\"<none>\",\"Size\":\"1.5 GB\"}\n";

	static (WslcRuntime Runtime, FakeRunner Runner) Create(string? exe = @"C:\Windows\System32\wslc.exe")
	{
		var runner = new FakeRunner();
		return (new WslcRuntime(() => exe, runner), runner);
	}

	[Fact]
	public void ParsesJsonLineContainers()
	{
		var list = WslcJson.ParseContainers(ContainerLines);
		Assert.Equal(2, list.Count);
		Assert.Equal("web", list[0].Id);
		Assert.Equal(ContainerStatus.Running, list[0].Status);
		Assert.Equal(new[] { "0.0.0.0:8080->80/tcp", "0.0.0.0:443->443/tcp" }, list[0].Ports.Select(p => p.ToString()));
		Assert.Equal("aaaa", list[1].Id);
		Assert.Equal(ContainerStatus.Stopped, list[1].Status);
	}

	[Fact]
	public void ParsesImagesIncludingUntagged()
	{
		var list = WslcJson.ParseImages(ImageLines);
		Assert.Equal("docker.io/library/alpine:latest", list[0].Reference);
		Assert.Equal((long)(4.2 * 1024 * 1024), list[0].SizeBytes);
		Assert.Equal("sha256:def", list[1].Reference);
		Assert.Equal((long)(1.5 * 1024 * 1024 * 1024), list[1].SizeBytes);
	}

	[Fact]
	public async Task CommandsAreNestedUnderContainerAndImage()
	{
		var (rt, runner) = Create();
		runner.Respond = _ => new CommandResult(0, "", "");
		await rt.StopAsync("web");
		await rt.DeleteAsync("web");
		await rt.DeleteImageAsync("alpine");
		await rt.ListContainersAsync();
		Assert.Equal(new[] { "container", "stop", "web" }, runner.Calls[0]);
		Assert.Equal(new[] { "container", "remove", "web" }, runner.Calls[1]);
		Assert.Equal(new[] { "image", "remove", "alpine" }, runner.Calls[2]);
		Assert.Equal(new[] { "container", "list", "--all", "--format", "json" }, runner.Calls[3]);
	}

	[Fact]
	public void RunUsesCpusFlag() =>
		Assert.Equal(new[] { "container", "run", "-d", "--cpus", "2", "-m", "1G", "alpine" },
			Create().Runtime.RunArguments(new ContainerSpecification("alpine") { Cpus = 2, Memory = "1G" }));

	[Fact]
	public void BuildAndTerminalCommands()
	{
		var (rt, _) = Create();
		Assert.Equal(new[] { "container", "exec", "-it", "web", "sh" }, rt.ShellCommand("web").Arguments);
		Assert.Equal(new[] { "container", "logs", "--follow", "web" }, rt.LogsCommand("web").Arguments);
	}

	[Fact]
	public async Task StatusRunningWhenListSucceedsAndNotWhenItFails()
	{
		var (rt, runner) = Create();
		runner.Respond = a => a[0] == "version" ? new CommandResult(0, "wslc 3.0.5", "") : new CommandResult(0, "", "");
		var ok = await rt.GetStatusAsync();
		Assert.True(ok.Available && ok.ServiceRunning);
		runner.Respond = a => a[0] == "version" ? new CommandResult(0, "wslc 3.0.5", "") : new CommandResult(1, "", "components missing");
		var bad = await rt.GetStatusAsync();
		Assert.True(bad.Available);
		Assert.False(bad.ServiceRunning);
		Assert.Contains("components missing", bad.Detail);
	}

	[Fact]
	public async Task MissingToolIsUnavailable() =>
		Assert.False((await Create(null).Runtime.GetStatusAsync()).Available);

	[Fact]
	public void LocatorOnlyOnWindowsAndHonoursOverride()
	{
		Assert.Null(WslcCliLocator.Locate(false, _ => null, _ => true));
		Assert.Equal(@"D:\x\wslc.exe", WslcCliLocator.Locate(true, n => n == WslcCliLocator.OverrideVariable ? @"D:\x\wslc.exe" : null, _ => true));
		Assert.Equal(Path.Combine(@"C:\Windows", "System32", "wslc.exe"),
			WslcCliLocator.Locate(true, n => n == "SystemRoot" ? @"C:\Windows" : null, p => p.EndsWith("wslc.exe")));
	}
}

sealed class FakeSdk : IWslcSdk
{
	public List<string> Calls { get; } = new();
	public int SessionsOpened { get; private set; }
	public string? SessionFailure { get; set; }
	public bool Stopped { get; private set; }
	public string OpenSession()
	{
		if (SessionFailure != null)
			throw new ContainerOperationException(SessionFailure);
		SessionsOpened++;
		Stopped = false;
		return "opendevelop";
	}
	public Task TerminateSessionAsync(CancellationToken ct) { Calls.Add("terminate"); Stopped = true; return Task.CompletedTask; }
	public string? Version => "3.0.5";
	public IReadOnlyList<string> Missing { get; set; } = Array.Empty<string>();
	public IReadOnlyList<string> MissingComponents() => Missing;
	public Task StartAsync(string n, CancellationToken ct) { Calls.Add("start " + n); return Task.CompletedTask; }
	public Task StopAsync(string n, bool kill, CancellationToken ct) { Calls.Add((kill ? "kill " : "stop ") + n); return Task.CompletedTask; }
	public Task DeleteAsync(string n, CancellationToken ct) { Calls.Add("delete " + n); return Task.CompletedTask; }
	public Task<string> InspectAsync(string n, CancellationToken ct) => Task.FromResult("{}");
	public Task<string> RunAsync(ContainerSpecification o, CancellationToken ct) { Calls.Add("run " + o.Image); return Task.FromResult("id1"); }
	public Task PullImageAsync(string r, CancellationToken ct) { Calls.Add("pull " + r); return Task.CompletedTask; }
	public Task DeleteImageAsync(string r, CancellationToken ct) { Calls.Add("rmi " + r); return Task.CompletedTask; }
	public Task<IReadOnlyList<ImageResource>> ListImagesAsync(CancellationToken ct) =>
		Task.FromResult<IReadOnlyList<ImageResource>>(new[] { new ImageResource("alpine:latest") { SizeBytes = 1 } });
	public Func<Exception?>? Fail { get; set; }
}

public class WslcSdkHybridTests
{
	static (WslcRuntime Runtime, FakeRunner Runner, FakeSdk Sdk) Create()
	{
		var runner = new FakeRunner();
		var sdk = new FakeSdk();
		return (new WslcRuntime(() => "wslc.exe", runner, sdk), runner, sdk);
	}

	[Fact]
	public async Task LifecycleGoesThroughSdkNotCli()
	{
		var (rt, runner, sdk) = Create();
		await rt.StartAsync("web"); await rt.StopAsync("web"); await rt.KillAsync("web"); await rt.DeleteAsync("web");
		await rt.PullImageAsync("alpine"); await rt.DeleteImageAsync("alpine");
		Assert.Equal(new[] { "start web", "stop web", "kill web", "delete web", "pull alpine", "rmi alpine" }, sdk.Calls);
		Assert.Empty(runner.Calls);
		Assert.Equal("id1", await rt.RunAsync(new ContainerSpecification("alpine")));
		Assert.Single((await rt.ListImagesAsync()));
	}

	[Fact]
	public async Task ListingShellLogsAndBuildUseCliInTheSdkSession()
	{
		var (rt, runner, _) = Create();
		runner.Respond = _ => new CommandResult(0, "", "");
		await rt.ListContainersAsync();
		await rt.BuildAsync(new ImageBuild("/src", "app:1"));
		// --session is a global option of wslc: it must come before the first command word (microsoft/WSL Invocation.cpp,
		// ThrowIfMisplacedGlobalOption rejects it after a subcommand).
		Assert.Equal(new[] { "--session", "opendevelop", "container", "list", "--all", "--format", "json" }, runner.Calls[0]);
		Assert.Equal(new[] { "--session", "opendevelop", "image", "build", "-t", "app:1", "/src" }, runner.Calls[1]);
		Assert.Equal(new[] { "--session", "opendevelop", "container", "exec", "-it", "web", "sh" }, rt.ShellCommand("web").Arguments);
		Assert.Equal(new[] { "--session", "opendevelop", "container", "logs", "--follow", "web" }, rt.LogsCommand("web").Arguments);
		Assert.Equal(new[] { "--session", "opendevelop", "container", "run", "-d", "alpine" }, rt.RunArguments(new ContainerSpecification("alpine")));
	}

	[Fact]
	public async Task VolumeNetworkAndPruneCommandsAlsoStartWithTheSession()
	{
		var (rt, runner, _) = Create();
		runner.Respond = _ => new CommandResult(0, "", "");
		await rt.ListVolumesAsync();
		await rt.PruneAsync(ResourceKind.Containers);
		Assert.Equal(new[] { "--session", "opendevelop", "volume", "list", "--format", "json" }, runner.Calls[0]);
		// container prune takes no --all (only image and volume prune do).
		Assert.Equal(new[] { "--session", "opendevelop", "container", "prune", "--force" }, runner.Calls[1]);
	}

	[Fact]
	public async Task SessionIsOpenedBeforeTheCliNamesIt()
	{
		var (rt, runner, sdk) = Create();
		runner.Respond = _ => new CommandResult(0, "", "");
		Assert.Equal(0, sdk.SessionsOpened);
		await rt.ListContainersAsync();
		Assert.True(sdk.SessionsOpened > 0);
	}

	[Fact]
	public async Task StatusReportsASessionThatCannotStart()
	{
		var (rt, _, sdk) = Create();
		sdk.SessionFailure = "boom (HRESULT 0x80040607)";
		var s = await rt.GetStatusAsync();
		Assert.True(s.Available);
		Assert.False(s.ServiceRunning);
		Assert.Contains("boom", s.Detail);
	}

	[Fact]
	public async Task StopSystemTerminatesTheSdkSessionWithoutTheCli()
	{
		var (rt, runner, sdk) = Create();
		await rt.StopSystemAsync();
		Assert.Equal(new[] { "terminate" }, sdk.Calls);
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public async Task StopStaysStoppedThroughTheServiceRefreshUntilStart()
	{
		// The pad's Stop and Start go through ContainerService.ExecuteAsync, which refreshes the status (and, when running,
		// the listings) right after the operation; that refresh must not open a new session behind the user's back.
		var (rt, runner, sdk) = Create();
		var service = new ContainerService(new ContainerEngineClient(rt));
		await service.RefreshAsync();
		Assert.True(service.ServiceRunning);
		var opened = sdk.SessionsOpened;
		runner.Calls.Clear();

		Assert.True(await service.ExecuteAsync(r => r.StopSystemAsync()));
		Assert.False(service.ServiceRunning);
		Assert.Contains("stopped", service.State.Message);
		Assert.Equal(opened, sdk.SessionsOpened);
		Assert.Empty(runner.Calls);
		Assert.Empty(service.Containers);

		Assert.True(await service.ExecuteAsync(r => r.StartSystemAsync()));
		Assert.True(service.ServiceRunning);
		Assert.True(sdk.SessionsOpened > opened);
	}

	[Fact]
	public void AnUnusableStorageFolderIsAnOperationErrorNotACrash()
	{
		// A file where the storage folder should go: Directory.CreateDirectory fails before any native call.
		var file = Path.GetTempFileName();
		try {
			using var binding = new WslcSdkBinding("opendevelop", file);
			var ex = Assert.Throws<ContainerOperationException>(() => binding.OpenSession());
			Assert.Contains("storage folder", ex.Message);
			Assert.False(binding.Stopped);
		} finally {
			File.Delete(file);
		}
	}

	[Fact]
	public async Task PerContainerLimitsAreRejectedNotIgnored()
	{
		var (rt, _, sdk) = Create();
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.RunAsync(new ContainerSpecification("alpine") { Memory = "1G" }));
		Assert.Empty(sdk.Calls);
	}

	[Fact]
	public async Task StatusReportsMissingComponents()
	{
		var (rt, _, sdk) = Create();
		Assert.True((await rt.GetStatusAsync()).ServiceRunning);
		sdk.Missing = new[] { "VirtualMachinePlatform" };
		var s = await rt.GetStatusAsync();
		Assert.False(s.ServiceRunning);
		Assert.Contains("VirtualMachinePlatform", s.Detail);
	}

	[Fact]
	public async Task SdkOperandCannotBeAFlag()
	{
		var (rt, _, sdk) = Create();
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.StopAsync("--all"));
		Assert.Empty(sdk.Calls);
	}
}

public class WslcNativeLayoutTests
{
	// Sizes from wslcsdk.h (Microsoft.WSL.Containers 3.0.5 and 3.1.0) for x64 and ARM64, the only architectures the SDK ships.
	[Fact]
	public void StructsMatchTheHeader()
	{
		Assert.Equal(8, IntPtr.Size);
		Assert.Equal(80, Marshal.SizeOf<WslcNative.SessionSettings>());     // WSLC_SESSION_OPTIONS_SIZE
		Assert.Equal(152, Marshal.SizeOf<WslcNative.ContainerSettings>());  // WSLC_CONTAINER_OPTIONS_SIZE
		Assert.Equal(72, Marshal.SizeOf<WslcNative.ProcessSettings>());     // WSLC_CONTAINER_PROCESS_OPTIONS_SIZE
		// WslcContainerPortMapping: uint16 windowsPort, uint16 containerPort, enum protocol, sockaddr_storage* windowsAddress.
		Assert.Equal(16, Marshal.SizeOf<WslcNative.PortMapping>());
		Assert.Equal(8, (int)Marshal.OffsetOf<WslcNative.PortMapping>(nameof(WslcNative.PortMapping.WindowsAddress)));
		// WslcContainerVolume: PCWSTR, PCSTR, BOOL.
		Assert.Equal(24, Marshal.SizeOf<WslcNative.Volume>());
		// WslcPullImageOptions: PCSTR uri, callback, PVOID context, PCSTR registryAuth.
		Assert.Equal(32, Marshal.SizeOf<WslcNative.PullImageOptions>());
		Assert.Equal(12, Marshal.SizeOf<WslcNative.Version>());
		// WslcImageInfo: CHAR name[256]; uint8_t sha256[32]; int64_t sizeBytes; uint64_t createdUnixTime.
		Assert.Equal(256 + 32 + 8 + 8, WslcNative.ImageInfoSize);
		Assert.Equal(256 + 32, WslcNative.ImageInfoSizeOffset);
	}

	[Fact]
	public void NativeMemoryCopiesArraysAndStringsOutOfTheManagedHeap()
	{
		using var memory = new WslcSdkBinding.NativeMemory();
		var ports = new[] { new WslcNative.PortMapping { WindowsPort = 8080, ContainerPort = 80 }, new WslcNative.PortMapping { WindowsPort = 53, ContainerPort = 53, Protocol = 1 } };
		var p = memory.Array(ports);
		Assert.Equal(ports[1].WindowsPort, Marshal.PtrToStructure<WslcNative.PortMapping>(p + Marshal.SizeOf<WslcNative.PortMapping>()).WindowsPort);
		Assert.Equal(1, Marshal.PtrToStructure<WslcNative.PortMapping>(p + Marshal.SizeOf<WslcNative.PortMapping>()).Protocol);
		var argv = memory.Utf8Array(new[] { "sh", "-c", "echo ü" });
		Assert.Equal("echo ü", Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(argv, 2 * IntPtr.Size)));
	}

	[Fact]
	public void ASecondSessionGetsANameOfItsOwnProcess() =>
		Assert.Equal("opendevelop-4242", WslcSdkBinding.UniqueSessionName(WslcSdkBinding.DefaultSessionName, 4242));
}

public class WslcSdkParsingTests
{
	[Fact]
	public void PortSpecs()
	{
		Assert.Equal((8080, 80, 0), WslcSdkBinding.ParsePortSpec("8080:80"));
		Assert.Equal(1, WslcSdkBinding.ParsePortSpec("53:53/udp").Protocol);
		Assert.Throws<ContainerOperationException>(() => WslcSdkBinding.ParsePortSpec("80"));
		Assert.Throws<ContainerOperationException>(() => WslcSdkBinding.ParsePortSpec("a:b"));
	}

	[Fact]
	public void VolumeSpecsKeepDriveColonAndReadOnly()
	{
		Assert.Equal((@"C:\data", "/data", 0), WslcSdkBinding.ParseVolumeSpec(@"C:\data:/data"));
		Assert.Equal((@"C:\data", "/data", 1), WslcSdkBinding.ParseVolumeSpec(@"C:\data:/data:ro"));
		Assert.Throws<ContainerOperationException>(() => WslcSdkBinding.ParseVolumeSpec(@"C:\data"));
	}
}
