using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility.Remoting;
using Xunit;

namespace ContainerManager.Tests;

/// <summary>The contract the way an engine of another process has it: through the pipe of OpenDevelop's brokered services.</summary>
public class ContainerEngineContractTests
{
	static CancellationToken Token => TestContext.Current.CancellationToken;

	sealed class Source : IContainerEngineSource
	{
		public EngineOperation? Operation;
		public EngineCommand? Command;
		public EngineState State = new(EngineStatus.Running, "Ready", [OperationKind.StartContainer, (OperationKind)999], [CommandKind.Shell]) {
			Resources = [ResourceKind.Containers, (ResourceKind)999], RunFeatures = [RunFeature.HostFolders], Platform = "linux/arm64",
		};

		public Task<IReadOnlyList<ContainerEngine>> FindEnginesAsync(CancellationToken ct) =>
			Task.FromResult<IReadOnlyList<ContainerEngine>>([new("someone.engine", "Some engine", "tool") { Detail = "here", Priority = 7 }]);
		public Task<EngineState> GetStateAsync(string engineId, CancellationToken ct) => Task.FromResult(State);
		public Task<EngineResources> ListAsync(string engineId, IReadOnlyList<ResourceKind> kinds, CancellationToken ct) => Task.FromResult(new EngineResources {
			Containers = [new("web", "nginx", ContainerStatus.Running) { Ports = [new(8080, 80) { HostAddress = "127.0.0.1" }], MemoryBytes = 5L << 32 }, new("odd", "nginx", (ContainerStatus)999)],
			Errors = [new(ResourceKind.Images, "no images")],
		});
		public Task<OperationResult> ExecuteAsync(string engineId, EngineOperation operation, CancellationToken ct)
		{
			Operation = operation;
			return operation.Kind == OperationKind.KillContainer ? throw new InvalidOperationException("it will not die") : Task.FromResult(new OperationResult("done"));
		}
		public Task<EngineCommandLine> GetCommandLineAsync(string engineId, EngineCommand command, CancellationToken ct)
		{
			Command = command;
			return Task.FromResult(new EngineCommandLine("/bin/tool", ["exec", "a b"]) { Environment = new Dictionary<string, string> { ["TOOL_HOST"] = "x" } });
		}
	}

	static async Task<(ContainerEngineClient Client, Source Source)> ConnectAsync()
	{
		var source = new Source();
		var proxy = (IContainerEngineSource)await BrokeredServicePipe.ConnectAsync(typeof(IContainerEngineSource), BrokeredServicePipe.Serve(typeof(IContainerEngineSource), source), Token);
		return (new ContainerEngineClient(proxy, Assert.Single(await proxy.FindEnginesAsync(Token))), source);
	}

	[Fact]
	public async Task EverythingCrossesProcesses()
	{
		var (client, source) = await ConnectAsync();
		Assert.Equal(new ContainerEngine("someone.engine", "Some engine", "tool") { Detail = "here", Priority = 7 }, client.Engine);

		var state = await client.GetStateAsync(Token);
		Assert.Equal((EngineStatus.Running, "Ready", "linux/arm64"), (state.Status, state.Message, state.Platform));
		Assert.Equal([RunFeature.HostFolders], state.RunFeatures);

		var resources = await client.ListAsync([ResourceKind.Containers, ResourceKind.Images], Token);
		var web = resources.Containers![0];
		Assert.Equal(("web", "127.0.0.1:8080->80/tcp", 5L << 32), (web.Id, web.Ports.Single().ToString(), web.MemoryBytes!.Value));
		Assert.Null(resources.Images);
		Assert.Equal(new ResourceError(ResourceKind.Images, "no images"), Assert.Single(resources.Errors));

		var container = new ContainerSpecification("nginx") { Ports = ["8080:80"], Environment = new Dictionary<string, string?> { ["A"] = "1", ["FROM_HERE"] = null }, Command = ["sh", "-c", "a b"] };
		Assert.Equal("done", await client.RunAsync(container, Token));
		Assert.Equal(["A=1", "FROM_HERE"], source.Operation?.Container?.EnvironmentArguments() ?? []);
		Assert.Equal(container.Command, source.Operation?.Container?.Command);

		var line = await client.GetCommandLineAsync(new(CommandKind.Exec, "web") { User = "1654" }, Token);
		Assert.Equal(("web", "1654"), (source.Command?.Container, source.Command?.User));
		Assert.Equal(["exec", "a b"], line.Arguments);
		Assert.Equal("x", line.Environment["TOOL_HOST"]);
	}

	[Fact]
	public async Task AValueOfALaterVersion_IsNeitherAnErrorNorShown()
	{
		var (client, _) = await ConnectAsync();
		var service = new ContainerService(client);
		await service.RefreshAsync(Token);
		Assert.True(service.ServiceRunning);
		Assert.Equal(["web", "odd"], service.Containers.Select(c => c.Id));
		Assert.Equal("no images", service.LastError);
		var supports = new EngineSupport(service.State);
		Assert.True(supports.Start);
		Assert.False(supports.Stop);
		Assert.False(supports.Attach);
	}

	[Fact]
	public async Task AFailureOfTheOtherProcess_IsAnOperationsFailure()
	{
		var (client, _) = await ConnectAsync();
		Assert.Contains("it will not die", (await Assert.ThrowsAsync<ContainerOperationException>(() => client.KillAsync("web", Token))).Message);
	}

	[Theory]
	[InlineData("linux/arm64", RunFeature.HostFolders, null, null)]
	[InlineData("windows/amd64", RunFeature.HostFolders, null, "Linux containers")]
	[InlineData("linux/amd64", RunFeature.Network, null, "cannot mount")]
	[InlineData(null, RunFeature.HostFolders, "build.example", "build.example")]
	public void F5_SaysWhyAnEngineCannotRunAProject(string? platform, RunFeature feature, string? publishedHost, string? reason)
	{
		var state = new EngineState(EngineStatus.Running, "", [], [CommandKind.RunAttached]) { Platform = platform, RunFeatures = [feature], PublishedHost = publishedHost };
		var run = new ContainerProjectRun { HostPort = 5000 };
		var error = Record.Exception(() => run.ThrowIfNotPossible(new("x", "Engine X", "x"), state, debug: true));
		if (reason == null)
			Assert.Null(error);
		else
			Assert.Contains(reason, Assert.IsType<ContainerOperationException>(error).Message);
		Assert.Contains("cannot run a project", Assert.Throws<ContainerOperationException>(() =>
			new ContainerProjectRun().ThrowIfNotPossible(new("x", "Engine X", "x"), state with { Platform = null, RunFeatures = [RunFeature.HostFolders] }, debug: false)).Message);
	}

	[Fact]
	public async Task AFieldTheEngineTakesNothingFor_IsHidden()
	{
		var sdk = await new ContainerEngineClient(new WslcRuntime(() => "wslc.exe", new FakeRunner(), new FakeSdk())).GetStateAsync(Token);
		Assert.Equal([5, 6], ContainersData.HiddenRunFields(sdk));
		Assert.Empty(ContainersData.HiddenRunFields(await new ContainerEngineClient(new AppleContainerRuntime(() => "/c", new FakeRunner())).GetStateAsync(Token)));
		var form = new FormData([("A", "1"), ("B", "")], hidden: [1]);
		Assert.True(form.Visible0);
		Assert.False(form.Visible1);
		Assert.Equal(["1", ""], form.Values);
	}
}
