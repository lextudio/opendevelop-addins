using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using Xunit;

namespace ContainerManager.Tests;

public class EngineSelectionTests
{
	static CancellationToken Token => TestContext.Current.CancellationToken;

	/// <summary>Engines that each have one container, named like the engine.</summary>
	sealed class Source(params (string Id, int Priority)[] engines) : IContainerEngineSource
	{
		public List<(string Id, int Priority)> Engines { get; } = [.. engines];
		public TaskCompletionSource? Answer;
		public List<string> Executed { get; } = [];

		public async Task<IReadOnlyList<ContainerEngine>> FindEnginesAsync(CancellationToken ct) => Engines.Select(e => new ContainerEngine(e.Id, e.Id.ToUpperInvariant(), e.Id) { Priority = e.Priority }).ToArray();
		public async Task<EngineState> GetStateAsync(string engineId, CancellationToken ct)
		{
			if (Answer != null && engineId == "slow")
				await Answer.Task;
			return new(EngineStatus.Running, "", Enum.GetValues<OperationKind>(), Enum.GetValues<CommandKind>()) { Resources = [ResourceKind.Containers] };
		}
		public Task<EngineResources> ListAsync(string engineId, IReadOnlyList<ResourceKind> kinds, CancellationToken ct) =>
			Task.FromResult(new EngineResources { Containers = [new("in-" + engineId, "alpine", ContainerStatus.Running)] });
		public Task<OperationResult> ExecuteAsync(string engineId, EngineOperation operation, CancellationToken ct)
		{
			Executed.Add(engineId);
			return Task.FromResult(new OperationResult());
		}
		public Task<EngineCommandLine> GetCommandLineAsync(string engineId, EngineCommand command, CancellationToken ct) =>
			Task.FromResult(new EngineCommandLine("/bin/" + engineId, ["--host", "x", "exec", command.Container!]) { Environment = new Dictionary<string, string> { ["TOKEN"] = "secret" } });
	}

	sealed class Fixture
	{
		public string Stored = "";
		public List<string> Log { get; } = [];
		public ContainerService Service { get; } = new(ContainerEngineClient.CreateDefault());
		public EngineSelection Selection(TimeSpan? timeout, params IContainerEngineSource[] sources) =>
			new(Service, sources, _ => Task.FromResult(Stored), (text, _) => { Stored = text; return Task.CompletedTask; }, Log.Add, timeout);
		public EngineSelection Selection(params IContainerEngineSource[] sources) => Selection(null, sources);
		public string Used => Service.Engine.Engine.Id;
	}

	[Fact]
	public async Task WithoutAChoice_TheFirstInRankIsUsed()
	{
		var fixture = new Fixture();
		var selection = fixture.Selection(new Source(("docker", 50)), new Source(("apple", 100), ("podman", 20)));
		await selection.UseForAsync(null, Token);
		Assert.Equal("apple", fixture.Used);
		Assert.Equal(["apple", "docker", "podman"], selection.Engines.Select(e => e.Id));
		Assert.Equal("", fixture.Stored);
	}

	[Fact]
	public async Task AChoice_IsKeptForItsSolution_AndTheLastOneCountsForOthers()
	{
		var fixture = new Fixture();
		var source = new Source(("apple", 100), ("docker", 50), ("podman", 20));
		var selection = fixture.Selection(source);
		await selection.UseForAsync("/a.slnx", Token);
		await selection.ChooseAsync(selection.Engines[1], Token);
		Assert.Equal("docker", fixture.Used);
		await selection.UseForAsync("/b.slnx", Token);
		Assert.Equal("docker", fixture.Used);
		await selection.ChooseAsync(selection.Engines[2], Token);

		// The next start of the IDE.
		var next = new Fixture { Stored = fixture.Stored };
		selection = next.Selection(source);
		await selection.UseForAsync(null, Token);
		Assert.Equal("podman", next.Used);
		await selection.UseForAsync("/a.slnx", Token);
		Assert.Equal("docker", next.Used);
		await selection.UseForAsync("/new.slnx", Token);
		Assert.Equal("podman", next.Used);
	}

	[Fact]
	public async Task AChosenEngineThatIsGone_IsNotReplaced()
	{
		var fixture = new Fixture();
		var source = new Source(("apple", 100), ("docker", 50));
		await fixture.Selection(source).UseForAsync("/a.slnx", Token);
		var first = fixture.Selection(source);
		await first.UseForAsync("/a.slnx", Token);
		await first.ChooseAsync(first.Engines[1], Token);

		source.Engines.RemoveAt(1);
		var next = new Fixture { Stored = fixture.Stored };
		var selection = next.Selection(source);
		await selection.UseForAsync("/a.slnx", Token);
		await next.Service.RefreshAsync(Token);
		Assert.Equal("docker", next.Used);
		Assert.False(next.Service.Available);
		Assert.Contains("DOCKER is not on this computer", next.Service.State.Message);

		source.Engines.Add(("docker", 50));
		await selection.FindAsync(Token);
		await next.Service.RefreshAsync(Token);
		Assert.True(next.Service.ServiceRunning);
	}

	[Fact]
	public async Task TwoEnginesWithOneId_TheFirstHasIt_AndTheLogSaysSo()
	{
		var fixture = new Fixture();
		var second = new Source(("docker", 90));
		var selection = fixture.Selection(new Source(("docker", 50)), second);
		await selection.UseForAsync(null, Token);
		Assert.Equal(50, Assert.Single(selection.Engines).Priority);
		Assert.Contains("'docker'", Assert.Single(fixture.Log));
	}

	sealed class SilentSource : IContainerEngineSource
	{
		public Task<IReadOnlyList<ContainerEngine>> FindEnginesAsync(CancellationToken ct) => new TaskCompletionSource<IReadOnlyList<ContainerEngine>>().Task;
		public Task<EngineState> GetStateAsync(string engineId, CancellationToken ct) => new TaskCompletionSource<EngineState>().Task;
		public Task<EngineResources> ListAsync(string engineId, IReadOnlyList<ResourceKind> kinds, CancellationToken ct) => throw new NotSupportedException();
		public Task<OperationResult> ExecuteAsync(string engineId, EngineOperation operation, CancellationToken ct) => throw new NotSupportedException();
		public Task<EngineCommandLine> GetCommandLineAsync(string engineId, EngineCommand command, CancellationToken ct) => throw new NotSupportedException();
	}

	[Fact]
	public async Task ASourceThatDoesNotAnswer_DoesNotKeepTheOthersWaiting()
	{
		var fixture = new Fixture();
		var selection = fixture.Selection(TimeSpan.FromMilliseconds(50), new SilentSource(), new Source(("docker", 50)));
		await selection.UseForAsync(null, Token);
		Assert.Equal("docker", fixture.Used);
		Assert.Contains("no answer", Assert.Single(fixture.Log));
		var error = await Assert.ThrowsAsync<ContainerOperationException>(() => new ContainerEngineClient(new SilentSource(), new("x", "X", "x"), TimeSpan.FromMilliseconds(50)).GetStateAsync(Token));
		Assert.Contains("X did not answer", error.Message);
	}

	[Fact]
	public async Task AnAnswerOfTheEngineBefore_IsNotShownForTheNewOne()
	{
		var source = new Source(("slow", 1), ("fast", 1)) { Answer = new() };
		var service = new ContainerService(new ContainerEngineClient(source, new("slow", "Slow", "slow")));
		var refresh = service.RefreshAsync(Token);
		service.Use(new ContainerEngineClient(source, new("fast", "Fast", "fast")));
		Assert.Equal("Asking Fast...", service.State.Message);
		source.Answer.SetResult();
		await refresh;
		await service.RefreshAsync(Token);
		Assert.Equal("in-fast", Assert.Single(service.Containers).Id);
	}

	[Fact]
	public async Task AnOperation_RunsOnTheEngineTheUserSaw()
	{
		var source = new Source(("slow", 1), ("fast", 1)) { Answer = new() };
		var service = new ContainerService(new ContainerEngineClient(source, new("slow", "Slow", "slow")));
		var refresh = service.RefreshAsync(Token);
		var stop = service.ExecuteAsync(e => e.StopAsync("web", Token), Token);
		service.Use(new ContainerEngineClient(source, new("fast", "Fast", "fast")));
		source.Answer.SetResult();
		await Task.WhenAll(refresh, stop);
		Assert.Equal(["slow"], source.Executed);
	}

	[Fact]
	public async Task NothingIsAsked_BeforeTheEngineIsKnown()
	{
		var ready = new TaskCompletionSource();
		var source = new Source(("docker", 1));
		var service = new ContainerService(ContainerEngineClient.CreateDefault(), ready.Task);
		var refresh = service.RefreshAsync(Token);
		service.Use(new ContainerEngineClient(source, new("docker", "Docker", "docker")));
		Assert.False(refresh.IsCompleted);
		ready.SetResult();
		await refresh;
		Assert.Equal("in-docker", Assert.Single(service.Containers).Id);
	}

	[Fact]
	public async Task TheWindows_ShowTheChoice_OnlyWhenThereIsOne()
	{
		var fixture = new Fixture();
		var selection = fixture.Selection(new Source(("apple", 100)));
		await selection.UseForAsync(null, Token);
		using (var one = new ContainersData(null!, fixture.Service, Task.FromResult<EngineSelection?>(selection)))
			Assert.False(one.HasEngineChoice);

		selection = fixture.Selection(new Source(("apple", 100), ("docker", 50)));
		await selection.UseForAsync(null, Token);
		using var data = new ContainersData(null!, fixture.Service, Task.FromResult<EngineSelection?>(selection));
		Assert.True(data.HasEngineChoice);
		Assert.Equal("APPLE", data.SelectedEngine!.Name);
		data.SelectedEngine = data.Engines[1];
		Assert.Equal("docker", fixture.Used);
		await fixture.Service.RefreshAsync(Token);
		Assert.Equal("in-docker", Assert.Single(data.Containers).Id);
		Assert.Equal("DOCKER", data.SelectedEngine!.Name);
		Assert.Contains("docker", fixture.Stored);
	}

	[Fact]
	public async Task Chat_IsToldHowToReachTheEngine_ButNoValues()
	{
		var service = new ContainerService(new ContainerEngineClient(new Source(("docker", 1)), new("docker", "Docker (x)", "docker")));
		string text = (await new ContainerChatTools(service).GetInstructionsAsync(Token))!;
		Assert.Contains("docker --host x exec NAME", text);
		Assert.Contains("TOKEN", text);
		Assert.DoesNotContain("secret", text);
	}
}
