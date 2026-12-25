using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility.Settings;
using Xunit;

namespace ContainerManager.Tests;

/// <summary>The engines a user adds by hand on the options page.</summary>
public class AddedEngineTests
{
	[Theory]
	[InlineData("", "")]
	[InlineData("DOCKER_HOST=ssh://me@build", "DOCKER_HOST=ssh://me@build")]
	[InlineData(" A=1 ; B = 2; ", "A=1|B=2")]
	[InlineData("A=;B=x=y", "A=|B=x=y")]
	[InlineData(@"PATH=C:\a;C:\b;B=1", @"PATH=C:\a;C:\b|B=1")] // not a variable's name follows the first semicolon
	[InlineData("no variable", "")]
	public void TheEnvironment_IsRead(string text, string expected) =>
		Assert.Equal(expected, string.Join('|', AddedEngine.ParseEnvironment(text).Select(v => v.Key + "=" + v.Value)));

	static ArraySettingItem Row(string name, string program, string environment = "") => new(new Dictionary<string, object> { ["name"] = name, ["program"] = program, ["environment"] = environment });

	[Fact]
	public void RowsWithoutANameOrAProgram_AreNoEngines() =>
		Assert.Equal(["opendevelop.added:build server"], ContainerSettings.Read([Row("Build Server", "docker"), Row("", "docker"), Row("x", " ")]).Select(e => e.Id));

	static async Task<(CliEngineSource Source, FakeRunner Runner, List<IReadOnlyDictionary<string, string>> Environments, ContainerEngine Engine)> FindAsync(AddedEngine engine, string version, string? program = "/tools/it")
	{
		var runner = new FakeRunner { Respond = a => new CommandResult(0, a[0] == "--version" ? version : "{}", "") };
		var environments = new List<IReadOnlyDictionary<string, string>>();
		var source = new CliEngineSource([], new AddedEngineFinder(_ => Task.FromResult<IReadOnlyList<AddedEngine>>([engine]), _ => program, e => { environments.Add(e); return runner; }).FindAsync);
		return (source, runner, environments, Assert.Single(await source.FindEnginesAsync(TestContext.Current.CancellationToken)));
	}

	static AddedEngine Remote(string program) => new("Build", program, new Dictionary<string, string> { ["DOCKER_HOST"] = "ssh://me@build" });

	[Theory]
	[InlineData("Docker version 28.1.0", "docker", "container ls")]
	[InlineData("nerdctl version 2.0.0", "nerdctl", "container ls")]
	[InlineData("podman version 4.9.3", "podman", "container ls")]
	public async Task TheProgram_GetsItsEnvironment_AndNoContext(string version, string program, string command)
	{
		var (source, runner, environments, engine) = await FindAsync(Remote("/opt/bin/" + program), version);
		Assert.Equal(("Build", program, "ssh://me@build", 0), (engine.Name, engine.ToolName, engine.Detail, engine.Priority));
		Assert.Equal("ssh://me@build", Assert.Single(environments)["DOCKER_HOST"]);
		await source.ListAsync(engine.Id, [ResourceKind.Containers], TestContext.Current.CancellationToken);
		Assert.StartsWith(command, string.Join(' ', runner.Calls[^1]));

		// What the IDE starts itself, in the Terminal and for the debugger, gets it too.
		var logs = await source.GetCommandLineAsync(engine.Id, new(CommandKind.Logs, "web"), TestContext.Current.CancellationToken);
		Assert.Equal("ssh://me@build", logs.Environment["DOCKER_HOST"]);
		// Its containers are on that computer.
		Assert.Equal("build", (await source.GetStateAsync(engine.Id, TestContext.Current.CancellationToken)).PublishedHost);
	}

	[Fact]
	public async Task AMissingProgram_IsListed_AndSaysWhereToCorrectIt()
	{
		var (source, runner, _, engine) = await FindAsync(Remote("dcoker"), "", program: null);
		Assert.Empty(runner.Calls);
		var state = await source.GetStateAsync(engine.Id, TestContext.Current.CancellationToken);
		Assert.Equal(EngineStatus.Unavailable, state.Status);
		Assert.Contains("'dcoker' was not found", state.Message);
	}

	[Fact]
	public async Task TheRunner_AddsTheEnvironment()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "It asks a shell.");
		var result = await new ProcessCommandRunner(new Dictionary<string, string> { ["OD_TEST_ADDED"] = "a b" })
			.RunAsync("/bin/sh", ["-c", "echo \"$OD_TEST_ADDED|${PATH:+path}\""], TestContext.Current.CancellationToken);
		Assert.Equal("a b|path", result.StandardOutput.Trim());
	}
}
