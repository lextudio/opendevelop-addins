using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using Xunit;

namespace ContainerManager.Tests;

/// <summary>Usage, volumes, networks, disk report and clean-up. The Apple samples are captured from container 1.7.1.</summary>
public class AppleResourceTests
{
	static (AppleContainerRuntime Runtime, FakeRunner Runner) Create(string output = "[]")
	{
		var runner = new FakeRunner { Respond = _ => new CommandResult(0, output, "") };
		return (new AppleContainerRuntime(() => "/c", runner), runner);
	}

	[Fact]
	public async Task StatsCpuIsAPercentageOfOneCore()
	{
		var (rt, runner) = Create("""[{"blockReadBytes":17092608,"blockWriteBytes":0,"cpuUsageUsec":4215184,"cpuUtilization":0.9999888162557374,"id":"cm-dev","memoryLimitBytes":1073741824,"memoryUsageBytes":20725760,"networkRxBytes":2238,"networkTxBytes":602,"numProcesses":4},{"cpuUtilization":0,"id":"idle"}]""");
		var stats = await rt.GetStatsAsync();
		Assert.Equal(new[] { "stats", "--no-stream", "--format", "json" }, runner.Calls.Single());
		Assert.Equal("cm-dev", stats[0].ContainerId);
		Assert.Equal(100, stats[0].CpuPercent!.Value, 1);
		Assert.Equal((20725760L, 1073741824L, 2238L, 602L, 4), (stats[0].MemoryBytes!.Value, stats[0].MemoryLimitBytes!.Value, stats[0].NetworkReceivedBytes!.Value, stats[0].NetworkSentBytes!.Value, stats[0].Processes!.Value));
		Assert.Equal(0, stats[1].CpuPercent);
		Assert.Null(stats[1].MemoryBytes);
	}

	[Fact]
	public async Task VolumesAndNetworks()
	{
		var (rt, runner) = Create("""[{"configuration":{"creationDate":"2026-12-21T19:50:28Z","driver":"local","format":"ext4","labels":{},"name":"cm-vol","options":{},"sizeInBytes":549755813888,"source":"/volumes/cm-vol/volume.img"},"id":"cm-vol"}]""");
		Assert.Equal(new VolumeResource("cm-vol") { Driver = "local", CapacityBytes = 549755813888, Location = "/volumes/cm-vol/volume.img" }, (await rt.ListVolumesAsync()).Single());
		runner.Respond = _ => new CommandResult(0, """[{"configuration":{"labels":{"com.apple.container.resource.role":"builtin"},"mode":"nat","name":"default","options":{},"plugin":"container-network-vmnet"},"id":"default","status":{"ipv4Gateway":"192.168.64.1","ipv4Subnet":"192.168.64.0/24","ipv6Subnet":"fdce::/64"}},{"configuration":{"labels":{},"mode":"nat","name":"mine"},"id":"mine"}]""", "");
		var networks = await rt.ListNetworksAsync();
		Assert.Equal(new NetworkResource("default") { Driver = "nat", Subnet = "192.168.64.0/24", Gateway = "192.168.64.1", BuiltIn = true }, networks[0]);
		Assert.Equal(new NetworkResource("mine") { Driver = "nat" }, networks[1]);
	}

	[Fact]
	public async Task DiskUsageHasALinePerKind()
	{
		var (rt, _) = Create("""{"containers":{"active":2,"reclaimable":5975363584,"sizeInBytes":41620582400,"total":3},"images":{"active":2,"reclaimable":16015081472,"sizeInBytes":19472404480,"total":13},"volumes":{"active":0,"reclaimable":39882752,"sizeInBytes":39882752,"total":1}}""");
		Assert.Contains(ResourceKind.DiskUsage, (await rt.GetStateAsync(TestContext.Current.CancellationToken)).Resources);
		var usage = await rt.GetDiskUsageAsync();
		Assert.Equal(new[] { ResourceKind.Containers, ResourceKind.Images, ResourceKind.Volumes }, usage.Select(u => u.Kind));
		Assert.Equal(new DiskUsageLine(ResourceKind.Images, 13, 2, 19472404480, 16015081472), usage[1]);
	}

	[Fact]
	public async Task CreateDeleteAndPruneCommands()
	{
		var (rt, runner) = Create();
		await rt.CreateVolumeAsync("data"); await rt.CreateVolumeAsync("data", "10G"); await rt.DeleteVolumeAsync("data");
		await rt.CreateNetworkAsync("net", ""); await rt.CreateNetworkAsync("net", "192.168.100.0/24"); await rt.DeleteNetworkAsync("net");
		foreach (var target in new[] { ResourceKind.Containers, ResourceKind.Images, ResourceKind.Volumes, ResourceKind.Networks }) await rt.PruneAsync(target);
		Assert.Equal(new[] {
			"volume create data", "volume create -s 10G data", "volume delete data",
			"network create net", "network create --subnet 192.168.100.0/24 net", "network delete net",
			"prune", "image prune --all", "volume prune", "network prune",
		}, runner.Calls.Select(c => string.Join(' ', c)));
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.DeleteVolumeAsync("--all"));
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.CreateNetworkAsync(""));
		Assert.Equal(10, runner.Calls.Count);
	}

	[Fact]
	public void TheNetworkComesBeforeTheImage() =>
		Assert.Equal(new[] { "run", "-d", "--network", "net", "alpine", "sh" }, new ContainerSpecification("alpine") { Network = "net", Command = new[] { "sh" } }.ToArguments());
}

/// <summary>The WSL shapes follow microsoft/WSL's sources (ComputeContainerStatsJson, VolumeOutputInformation, NetworkOutputInformation).</summary>
public class WslcResourceTests
{
	static (WslcRuntime Runtime, FakeRunner Runner, FakeSdk Sdk) Create(string output = "")
	{
		var runner = new FakeRunner { Respond = _ => new CommandResult(0, output, "") };
		var sdk = new FakeSdk();
		return (new WslcRuntime(() => "wslc.exe", runner, sdk), runner, sdk);
	}

	[Fact]
	public async Task StatsAreMatchedByName()
	{
		var (rt, runner, _) = Create("""{"ID":"abc","Name":"web","CPUPerc":"12.50%","MemUsage":"18.5MiB / 2GiB","MemPerc":"0.90%","NetIO":"1.5kB / 0B","BlockIO":"0B / 0B","PIDs":3}""");
		var s = (await rt.GetStatsAsync()).Single();
		Assert.Equal(new[] { "--session", "opendevelop", "container", "stats", "--format", "json" }, runner.Calls.Single());
		Assert.Equal(("web", 12.5, 19398656L, 2147483648L, 1536L, 0L, 3), (s.ContainerId, s.CpuPercent!.Value, s.MemoryBytes!.Value, s.MemoryLimitBytes!.Value, s.NetworkReceivedBytes!.Value, s.NetworkSentBytes!.Value, s.Processes!.Value));
	}

	[Fact]
	public async Task VolumesNetworksAndCommands()
	{
		var (rt, runner, sdk) = Create("""{"Driver":"local","Mountpoint":"/var/lib/v","Name":"data","Size":"N/A"}""");
		Assert.Equal(new VolumeResource("data") { Driver = "local", Location = "/var/lib/v" }, (await rt.ListVolumesAsync()).Single());
		runner.Respond = _ => new CommandResult(0, """[{"Driver":"bridge","IPv4":"true","Name":"bridge"},{"Driver":"bridge","IPv4":"true","Name":"mine"}]""", "");
		Assert.Equal(new[] { true, false }, (await rt.ListNetworksAsync()).Select(n => n.BuiltIn));
		runner.Calls.Clear();
		await rt.DeleteVolumeAsync("data"); await rt.DeleteNetworkAsync("mine");
		foreach (var target in new[] { ResourceKind.Containers, ResourceKind.Images, ResourceKind.Volumes, ResourceKind.Networks }) await rt.PruneAsync(target);
		await rt.RunAsync(new ContainerSpecification("alpine") { Network = "mine" });
		Assert.Equal(new[] {
			"--session opendevelop volume remove data", "--session opendevelop network remove mine",
			"--session opendevelop container prune --force", "--session opendevelop image prune --all --force",
			"--session opendevelop volume prune --all --force", "--session opendevelop network prune --force",
			"--session opendevelop container run -d --network mine alpine",
		}, runner.Calls.Select(c => string.Join(' ', c)));
		Assert.Empty(sdk.Calls);
		await Assert.ThrowsAsync<ContainerOperationException>(() => rt.CreateVolumeAsync("data", "10G"));
		Assert.DoesNotContain(ResourceKind.DiskUsage, (await rt.GetStateAsync(TestContext.Current.CancellationToken)).Resources);
	}
}

/// <summary>The window's data without its view: selection, usage, batches and questions.</summary>
public class ContainersDataTests
{
	const string Three = """
		[{"configuration":{"id":"web","publishedPorts":[{"hostAddress":"0.0.0.0","hostPort":8080,"containerPort":80,"proto":"tcp"}]},"status":{"state":"running"}},
		 {"configuration":{"id":"db"},"status":{"state":"running"}},
		 {"configuration":{"id":"old"},"status":{"state":"stopped"}}]
		""";

	static async Task<(ContainersData Data, FakeRunner Runner)> CreateAsync(Func<string[], CommandResult?>? respond = null)
	{
		var runner = new FakeRunner();
		runner.Respond = a => respond?.Invoke(a) ?? a[0] switch {
			"--version" => new CommandResult(0, "container 1", ""),
			"system" when a[1] == "status" => new CommandResult(0, "running", ""),
			"list" => new CommandResult(0, Three, ""),
			_ => new CommandResult(0, "[]", ""),
		};
		var service = new ContainerService(new ContainerEngineClient(new AppleContainerRuntime(() => "/c", runner)));
		var data = new ContainersData(null!, service);
		await service.RefreshAsync();
		runner.Calls.Clear();
		return (data, runner);
	}

	[Fact]
	public async Task ABatchTakesTheContainersItAppliesTo()
	{
		var (data, runner) = await CreateAsync();
		Assert.False(data.Stop.CanExecute);
		foreach (var row in data.Containers) row.IsSelected = true;
		Assert.True(data.Stop.CanExecute);
		Assert.True(data.Start.CanExecute);
		Assert.StartsWith("3 containers selected", data.Details);
		await data.Stop.ExecuteAsync(null, default);
		Assert.Equal(new[] { "stop web", "stop db" }, runner.Calls.Where(c => c[0] == "stop").Select(c => string.Join(' ', c)));
		Assert.Equal(3, data.Containers.Count(r => r.IsSelected));   // a refresh keeps the selection
	}

	[Fact]
	public async Task OneFailureDoesNotStopTheOthers()
	{
		var (data, runner) = await CreateAsync(a => a is ["stop", "web"] ? new CommandResult(1, "", "boom") : null);
		foreach (var row in data.Containers) row.IsSelected = true;
		await data.Stop.ExecuteAsync(null, default);
		Assert.Contains(runner.Calls, c => c is ["stop", "db"]);
		Assert.True(data.FooterIsError);
		Assert.StartsWith("1 of 2 containers failed: ", data.Footer);
		Assert.Contains("boom", data.Footer);
	}

	[Fact]
	public async Task UsageShowsForRunningContainersOnly()
	{
		var (data, _) = await CreateAsync();
		data.SelectedContainer = data.Containers[0];
		data.ApplyStats(new[] { new StatisticsSample("web") { CpuPercent = 12.34, MemoryBytes = 19L << 20, MemoryLimitBytes = 1L << 30, NetworkReceivedBytes = 2048, NetworkSentBytes = 1024, Processes = 4 },
			new StatisticsSample("old") { CpuPercent = 1 } });
		Assert.Equal(("12.3%", "19 MB / 1 GB"), (data.Containers[0].CpuUse, data.Containers[0].MemoryUse));
		Assert.Contains("Network: 2 KB received, 1 KB sent", data.Details);
		Assert.Equal("", data.Containers[2].CpuUse);
		data.ApplyStats(Array.Empty<StatisticsSample>());
		Assert.Equal("", data.Containers[0].CpuUse);
	}

	[Fact]
	public async Task OnlyARunningContainerWithAPortOpensInTheBrowser()
	{
		var (data, _) = await CreateAsync();
		data.SelectedContainer = data.Containers[0];
		Assert.True(data.OpenInBrowser.CanExecute);
		data.SelectedContainer = data.Containers[1];
		Assert.False(data.OpenInBrowser.CanExecute);
	}

	[Theory]
	[InlineData("0.0.0.0", 8080, 80, "http://localhost:8080/")]
	[InlineData("127.0.0.1", 9443, 443, "https://localhost:9443/")]
	[InlineData("::", 1, 2, "http://localhost:1/")]
	[InlineData("192.168.1.5", 81, 80, "http://192.168.1.5:81/")]
	[InlineData("fd00::1", 81, 80, "http://[fd00::1]:81/")]
	public void WebAddresses(string host, int hostPort, int containerPort, string expected) =>
		Assert.Equal(expected, ContainersData.WebAddress(new PortMapping(hostPort, containerPort) { HostAddress = host }));

	[Fact]
	public async Task TheEngineIsOnlyReadWhileItsWindowShows()
	{
		var (data, runner) = await CreateAsync(a => a switch {
			["system", "df", ..] => new CommandResult(0, """{"images":{"total":1,"active":0,"sizeInBytes":2147483648,"reclaimable":1073741824}}""", ""),
			["system", "status", "--format", "json"] => new CommandResult(0, """{"host":{"architecture":"arm64","cpus":10,"operatingSystem":"Version 27.3"},"paths":{"appRoot":"/data/"},"server":{"version":"1.7.1"}}""", ""),
			_ => null,
		});
		await data.Refresh.ExecuteAsync(null, default);
		Assert.DoesNotContain(runner.Calls, c => c is ["system", "df", ..]);
		Assert.Equal(new[] { "Engine", "Service", "Containers", "Images", "Volumes", "Networks" }, data.EngineFacts.Select(f => f.Name));
		Assert.False(data.CleanUpDisk.CanExecute);
		data.SetVisible(ContainerWindow.Engine, true);
		for (int i = 0; i < 100 && (data.DiskUsage.Count == 0 || data.EngineFacts.Count < 11); i++) await Task.Delay(20, TestContext.Current.CancellationToken);
		Assert.Contains(("Processors", "10"), data.EngineFacts.Select(f => (f.Name, f.Value)));
		Assert.Contains(("Containers", "3 (2 running)"), data.EngineFacts.Select(f => (f.Name, f.Value)));
		data.SelectedDisk = data.DiskUsage.Single();
		Assert.Equal(("2 GB", "1 GB"), (data.SelectedDisk.SizeText, data.SelectedDisk.ReclaimableText));
		Assert.True(data.CleanUpDisk.CanExecute);
		data.SetVisible(ContainerWindow.Engine, false);
		runner.Calls.Clear();
		await data.Refresh.ExecuteAsync(null, default);
		Assert.DoesNotContain(runner.Calls, c => c is ["system", "df", ..]);
	}

	[Theory]
	[InlineData("")]
	[InlineData("status running")]
	[InlineData("[]")]
	[InlineData("{\"host\":\"none\"}")]
	public void AnEngineReportWithoutFactsIsEmpty(string text) => Assert.Empty(ContainerJson.ParseEngineFacts(text));

	[Fact]
	public async Task OneListHasTheSelectionAndDetailsFollowsIt()
	{
		var (data, _) = await CreateAsync(a => a is ["image", "list", ..] ? new CommandResult(0, """[{"reference":"alpine:3"}]""", "") : null);
		Assert.Equal(ContainersData.NothingSelected, data.Details);
		data.Containers[0].IsSelected = true;
		data.SelectedContainer = data.Containers[0];
		Assert.StartsWith("web", data.Details);
		data.SelectedImage = data.Images.Single();
		Assert.StartsWith("alpine:3", data.Details);
		Assert.Null(data.SelectedContainerId);
		Assert.False(data.Containers[0].IsSelected);
		Assert.False(data.Stop.CanExecute);
		Assert.True(data.DeleteImage.CanExecute);
		data.SelectedContainer = data.Containers[0];
		Assert.StartsWith("web", data.Details);
		Assert.False(data.DeleteImage.CanExecute);
		data.SelectedContainer = null;
		Assert.Equal(ContainersData.NothingSelected, data.Details);
	}

	[Fact]
	public async Task AToolWithoutVolumesStillListsContainers()
	{
		var (data, _) = await CreateAsync(a => a[0] == "volume" ? new CommandResult(1, "", "unknown command") : null);
		Assert.Equal(3, data.Containers.Count);
		Assert.False(data.FooterIsError);
		Assert.True(data.HasResourceError);
		Assert.Contains("unknown command", data.ResourceErrorText);
	}

	[Fact]
	public async Task TheCleanUpQuestionAlsoNamesContainersThatNeverStarted()
	{
		var (data, _) = await CreateAsync(a => a[0] == "list" ? new CommandResult(0, """[{"id":"new","status":"created"},{"id":"old","status":"stopped"},{"id":"web","status":"running"}]""", "") : null);
		Assert.Equal("Delete all containers that are not running: 2 containers (new, old)? Their files are lost.", data.CleanUpQuestion(ResourceKind.Containers));
	}

	[Fact]
	public async Task AStoppedServiceClearsTheResourceError()
	{
		var running = true;
		var (data, _) = await CreateAsync(a => a[0] == "volume" ? new CommandResult(1, "", "unknown command")
			: a is ["system", "status"] && !running ? new CommandResult(1, "", "not running") : null);
		Assert.True(data.HasResourceError);
		running = false;
		await data.Refresh.ExecuteAsync(null, default);
		Assert.False(data.HasResourceError);
	}

	[Fact]
	public void EveryWindowHasAView()
	{
		foreach (var type in typeof(ContainerToolWindow).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(ContainerToolWindow)))) {
			var window = (ContainerToolWindow)Activator.CreateInstance(type)!;
			System.Xml.Linq.XDocument.Parse(ContainerXaml.Load(window.Window + "View.xaml"));
		}
		System.Xml.Linq.XDocument.Parse(ContainerXaml.Load("SharedStyles.xaml"));
	}
}
