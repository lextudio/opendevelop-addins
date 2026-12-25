using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using Xunit;

namespace ContainerManager.Tests;

/// <summary>
/// The whole contract against every Docker and Podman that runs on this computer. It downloads an image and creates, and removes, a
/// container, a volume and a network of its own, so it only runs when asked: OD_LIVE_CONTAINER_ENGINES=1.
/// </summary>
public class LiveEngineTests
{
	[Fact]
	public async Task EveryEngineHere_DoesWhatItSays()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("OD_LIVE_CONTAINER_ENGINES") == "1", "Set OD_LIVE_CONTAINER_ENGINES=1 to use the container engines of this computer.");
		var token = TestContext.Current.CancellationToken;
		var source = new CliEngineSource([], DockerEngineFinder.CreateDefault().FindAsync);
		int tested = 0;
		foreach (var found in await source.FindEnginesAsync(token)) {
			var engine = new ContainerEngineClient(source, found);
			var state = await engine.GetStateAsync(token);
			TestContext.Current.TestOutputHelper?.WriteLine($"{found}: {state.Status} {state.Version} {state.Platform} {state.Message}");
			if (state.Status == EngineStatus.Running && state.Platform?.StartsWith("linux", StringComparison.Ordinal) == true) {
				await UseAsync(engine, state, token);
				tested++;
			}
		}
		Assert.True(tested > 0, "No Docker or Podman with Linux containers answers here.");
	}

	static async Task UseAsync(ContainerEngineClient engine, EngineState state, CancellationToken token)
	{
		const string image = "docker.io/library/alpine:latest";
		string name = "od-live-" + Guid.NewGuid().ToString("N")[..8];
		string folder = Directory.CreateTempSubdirectory("od-live-").FullName;
		try {
			await File.WriteAllTextAsync(Path.Combine(folder, "hello.txt"), "hello", token);
			await engine.PullImageAsync("alpine", token);
			await engine.CreateVolumeAsync(name, null, token);
			await engine.CreateNetworkAsync(name, "10.123.45.0/24", token);
			await engine.RunAsync(new ContainerSpecification(image) {
				Name = name, Ports = ["127.0.0.1:38080:80"], Volumes = [name + ":/data"], Network = name, WorkingDirectory = "/data",
				Environment = new Dictionary<string, string?> { ["GREETING"] = "a b" }, Command = ["sleep", "300"],
			}, token);

			var all = await engine.ListAsync(state.Resources, token);
			Assert.Empty(all.Errors);
			var container = Assert.Single(all.Containers!, c => c.Id == name);
			Assert.Equal(ContainerStatus.Running, container.Status);
			Assert.Equal("127.0.0.1:38080->80/tcp", Assert.Single(container.Ports).ToString());
			Assert.Contains(all.Images!, i => ContainerFiles.Normalize(i.Reference) == image && i.SizeBytes > 0);
			Assert.Contains(all.Volumes!, v => v.Name == name);
			Assert.Contains(all.Networks!, n => n.Name == name && !n.BuiltIn);
			Assert.Contains(all.Statistics!, s => s.ContainerId == name && s.CpuPercent != null);
			Assert.Contains(all.DiskUsage!, d => d.Kind == ResourceKind.Containers && d.Total > 0);
			Assert.NotEmpty(all.Facts!);

			Assert.Equal("a b/data x y", (await engine.RunScriptAsync(name, "echo \"$GREETING$PWD $1\"", ["x y"], token)).Trim());
			await engine.CopyToAsync(name, folder, "/opt/copied", token);
			Assert.Equal("hello", (await engine.RunScriptAsync(name, "cat /opt/copied/hello.txt", [], token)).Trim());
			Assert.Contains(name, await engine.InspectAsync(name, token));
			var exec = await engine.GetCommandLineAsync(new(CommandKind.Exec, name) { User = "0" }, token);
			Assert.Equal("0", (await new ProcessCommandRunner().RunAsync(exec.Executable, [.. exec.Arguments, "id", "-u"], token)).StandardOutput.Trim());

			await engine.StopAsync(name, token);
			Assert.Equal(ContainerStatus.Stopped, (await engine.ListAsync(ResourceKind.Containers, r => r.Containers, token)).Single(c => c.Id == name).Status);
			await engine.StartAsync(name, token);
			await engine.KillAsync(name, token);
			await engine.DeleteAsync(name, token);
			Assert.DoesNotContain(await engine.ListAsync(ResourceKind.Containers, r => r.Containers, token), c => c.Id == name);
			Assert.Contains("nosuch", (await Assert.ThrowsAsync<ContainerOperationException>(() => engine.StartAsync("nosuch", token))).Message);

			var project = new ContainerSpecification(image) { Volumes = [folder + ":/src"], Entrypoint = "cat", Command = ["/src/hello.txt"] };
			var run = await engine.GetCommandLineAsync(new(CommandKind.RunAttached) { Specification = project }, token);
			Assert.Equal("hello", (await new ProcessCommandRunner().RunAsync(run.Executable, run.Arguments, token)).StandardOutput.Trim());
		} finally {
			foreach (var cleanUp in new Func<Task>[] { () => engine.DeleteVolumeAsync(name), () => engine.DeleteNetworkAsync(name) }) {
				await Record.ExceptionAsync(() => engine.KillAsync(name));
				await Record.ExceptionAsync(() => engine.DeleteAsync(name));
				await Record.ExceptionAsync(cleanUp);
			}
			Directory.Delete(folder, true);
		}
	}
}
