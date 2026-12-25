using System.Text.Json;
using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using Xunit;

namespace ContainerManager.Tests;

public class ContainerChatToolsTests
{
	const string ContainersJson = """
		[{"status":"running","configuration":{"id":"web","image":{"reference":"nginx:latest"},"resources":{"cpus":2,"memoryInBytes":1024}}}]
		""";

	static (ContainerChatTools Tools, FakeRunner Runner) Create()
	{
		var runner = new FakeRunner {
			Respond = a => a[0] switch {
				"list" or "ls" => new CommandResult(0, ContainersJson, ""),
				"inspect" => a.Contains("missing") ? new CommandResult(1, "", "not found: missing") : new CommandResult(0, "[{\"id\":\"web\"}]", ""),
				_ => new CommandResult(0, "[]", ""),
			},
		};
		return (new ContainerChatTools(new ContainerService(new ContainerEngineClient(new AppleContainerRuntime(() => "/c", runner)))), runner);
	}

	[Fact]
	public async Task ListsTheToolsWithObjectSchemas()
	{
		var tools = await Create().Tools.GetToolsAsync(CancellationToken.None);

		Assert.Equal(new[] { "list_containers", "list_images", "inspect_container", "container_stats" }, tools.Select(t => t.Name));
		Assert.All(tools, t => Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(t.InputSchema).RootElement.ValueKind));
	}

	[Fact]
	public async Task ListContainersAnswersWithTheRuntimesContainers()
	{
		var result = await Create().Tools.CallToolAsync("list_containers", "{}", CancellationToken.None);

		Assert.False(result.IsError);
		var container = Assert.Single(JsonDocument.Parse(result.Text).RootElement.EnumerateArray());
		Assert.Equal("web", container.GetProperty("Id").GetString());
		Assert.Equal("Running", container.GetProperty("Status").GetString());
	}

	[Fact]
	public async Task InspectNeedsAnIdAndReportsTheToolsError()
	{
		var (tools, runner) = Create();

		Assert.True((await tools.CallToolAsync("inspect_container", "{}", CancellationToken.None)).IsError);
		Assert.Empty(runner.Calls);

		var ok = await tools.CallToolAsync("inspect_container", """{"id":"web"}""", CancellationToken.None);
		Assert.False(ok.IsError);
		Assert.Contains("web", ok.Text);

		var failed = await tools.CallToolAsync("inspect_container", """{"id":"missing"}""", CancellationToken.None);
		Assert.True(failed.IsError);
		Assert.Contains("not found", failed.Text);

		Assert.True((await tools.CallToolAsync("nothing", "{}", CancellationToken.None)).IsError);
	}

	[Fact]
	public async Task InstructionsNameTheCli()
	{
		Assert.Contains("'container'", await Create().Tools.GetInstructionsAsync(CancellationToken.None));
	}
}
