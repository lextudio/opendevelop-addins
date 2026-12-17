using ICSharpCode.AzureFunctions;
using Xunit;

namespace AzureFunctions.Tests;

sealed class FakeRunner : ICommandRunner
{
	public List<(string Exe, string[] Args, string? Cwd)> Calls { get; } = new();
	public Func<string, string[], CommandResult> Respond { get; set; } = (_, _) => new CommandResult(0, "", "");
	public Func<CancellationToken, Task<CommandResult>>? Hang { get; set; }

	public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, CancellationToken cancellationToken = default)
	{
		var args = arguments.ToArray();
		Calls.Add((executable, args, workingDirectory));
		return Hang != null ? Hang(cancellationToken) : Task.FromResult(Respond(executable, args));
	}
}

public class FuncCommandsTests
{
	[Fact]
	public void InitUsesTheIsolatedWorker() =>
		Assert.Equal(new[] { "init", "/work/App", "--worker-runtime", "dotnet-isolated", "--target-framework", "net8.0" }, FuncCommands.Init("/work/App", "net8.0"));

	[Theory]
	[InlineData("net6.0")]
	[InlineData("net8.0 --evil")]
	public void InitRejectsUnknownFrameworks(string tfm) => Assert.Throws<FuncException>(() => FuncCommands.Init("/work/App", tfm));

	[Theory]
	[InlineData("-rf")]
	[InlineData("a;b")]
	[InlineData("a&b")]
	[InlineData("$(x)")]
	[InlineData("")]
	public void InitRejectsUnsafeFolders(string folder) => Assert.Throws<FuncException>(() => FuncCommands.Init(folder, "net8.0"));

	[Fact]
	public void InitAcceptsAFolderWithSpaces() => Assert.Equal("/my work/App", FuncCommands.Init("/my work/App", "net9.0")[1]);

	[Fact]
	public void NewNamesTheTemplateAndFunction() =>
		Assert.Equal(new[] { "new", "--template", "Http Trigger", "--name", "Hello_1" }, FuncCommands.New("Http Trigger", "Hello_1"));

	[Theory]
	[InlineData("Evil Trigger", "Hello")]
	[InlineData("Http Trigger", "1Hello")]
	[InlineData("Http Trigger", "He llo")]
	[InlineData("Http Trigger", "--x")]
	public void NewRejectsBadInput(string template, string name) => Assert.Throws<FuncException>(() => FuncCommands.New(template, name));

	[Fact]
	public void AzuriteWritesToTheGivenLocation() =>
		Assert.Equal(new[] { "--silent", "--location", "/data/az" }, FuncCommands.AzuriteStart("/data/az"));
}

public class ToolLocatorTests
{
	[Fact]
	public void OverrideWinsAndMustExist()
	{
		Func<string, string?> env = k => k == "OD_FUNC" ? "/x/func" : "/bin";
		Assert.Equal("/x/func", ToolLocator.Locate("func", "OD_FUNC", false, env, p => p == "/x/func"));
		Assert.Null(ToolLocator.Locate("func", "OD_FUNC", false, env, p => p == "/bin/func"));
	}

	[Fact]
	public void PathThenKnownLocations()
	{
		Func<string, string?> env = k => k == "PATH" ? "/a:/b" : null;
		Assert.Equal("/b/func", ToolLocator.Locate("func", "OD_FUNC", false, env, p => p == "/b/func"));
		Assert.Equal("/opt/func", ToolLocator.Locate("func", "OD_FUNC", false, env, p => p == "/opt/func", _ => new[] { "/opt/func" }));
		Assert.Null(ToolLocator.Locate("func", "OD_FUNC", false, env, _ => false));
	}

	[Fact]
	public void WindowsAlsoLooksForCmd()
	{
		Func<string, string?> env = k => k == "PATH" ? @"C:\npm" : null;
		Assert.Equal(Path.Combine(@"C:\npm", "func.cmd"), ToolLocator.Locate("func", "OD_FUNC", true, env, p => p.EndsWith("func.cmd")));
	}
}

public class LocalSettingsTests
{
	[Fact]
	public void SetsTheStorageKeyAndKeepsTheRest()
	{
		var updated = LocalSettings.WithEmulatorStorage("""{"IsEncrypted":false,"Values":{"FUNCTIONS_WORKER_RUNTIME":"dotnet-isolated"}}""")!;
		Assert.True(LocalSettings.HasStorage(updated));
		Assert.Contains("dotnet-isolated", updated);
		Assert.Contains("UseDevelopmentStorage=true", updated);
		Assert.Contains("\"IsEncrypted\": false", updated);
	}

	[Fact]
	public void CreatesTheValuesObject() => Assert.True(LocalSettings.HasStorage(LocalSettings.WithEmulatorStorage("{}")!));

	[Theory]
	[InlineData("not json")]
	[InlineData("[]")]
	[InlineData("""{"Values":3}""")]
	public void LeavesUnexpectedShapesAlone(string json) => Assert.Null(LocalSettings.WithEmulatorStorage(json));

	[Fact]
	public void HasStorageIsFalseForEmptyOrMalformed()
	{
		Assert.False(LocalSettings.HasStorage("""{"Values":{"AzureWebJobsStorage":""}}"""));
		Assert.False(LocalSettings.HasStorage("nope"));
	}
}

public class FuncServiceTests
{
	[Fact]
	public async Task RefreshReadsFuncAndDotnetVersions()
	{
		var runner = new FakeRunner { Respond = (exe, _) => new CommandResult(0, exe == "dotnet" ? "10.0.100\n" : "4.2.1\n", "") };
		var service = new FuncService(runner, () => "/bin/func", () => "/bin/azurite");
		await service.RefreshAsync();
		Assert.Equal(new FuncStatus("/bin/func", "4.2.1", "10.0.100", "/bin/azurite", ""), service.Status);
		Assert.Null(service.LastError);
	}

	[Fact]
	public async Task MissingFuncExplainsHowToInstall()
	{
		var service = new FuncService(new FakeRunner(), () => null, () => null);
		await service.RefreshAsync();
		Assert.False(service.Status.FuncAvailable);
		Assert.Contains("OD_FUNC", service.Status.Detail);
	}

	[Fact]
	public async Task FailingFuncShowsItsOwnMessage()
	{
		var runner = new FakeRunner { Respond = (exe, _) => exe == "dotnet" ? new CommandResult(0, "10", "") : new CommandResult(1, "", "boom\nsecond") };
		var service = new FuncService(runner, () => "/bin/func", () => null);
		await service.RefreshAsync();
		Assert.Equal("boom second", service.LastError);
	}

	[Fact]
	public async Task CreateProjectRunsInitThenNewInTheFolder()
	{
		var folder = Path.Combine(Path.GetTempPath(), "azf-" + Guid.NewGuid().ToString("N"));
		try {
			var runner = new FakeRunner();
			var service = new FuncService(runner, () => "/bin/func", () => null);
			await service.CreateProjectAsync(folder, "net8.0", "Http Trigger", "Function1");
			Assert.Equal(2, runner.Calls.Count);
			Assert.Equal("init", runner.Calls[0].Args[0]);
			Assert.Null(runner.Calls[0].Cwd);
			Assert.Equal("new", runner.Calls[1].Args[0]);
			Assert.Equal(folder, runner.Calls[1].Cwd);
		} finally {
			if (Directory.Exists(folder)) Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task CreateProjectStopsWhenInitFails()
	{
		var folder = Path.Combine(Path.GetTempPath(), "azf-" + Guid.NewGuid().ToString("N"));
		try {
			var runner = new FakeRunner { Respond = (_, _) => new CommandResult(2, "", "no worker") };
			var service = new FuncService(runner, () => "/bin/func", () => null);
			var ex = await Assert.ThrowsAsync<FuncException>(() => service.CreateProjectAsync(folder, "net8.0", "Http Trigger", "Function1"));
			Assert.Equal("no worker", ex.Message);
			Assert.Single(runner.Calls);
		} finally {
			if (Directory.Exists(folder)) Directory.Delete(folder, true);
		}
	}

	[Fact]
	public async Task CreateProjectValidatesBeforeRunningAnything()
	{
		var runner = new FakeRunner();
		var service = new FuncService(runner, () => "/bin/func", () => null);
		await Assert.ThrowsAsync<FuncException>(() => service.CreateProjectAsync("/tmp/x", "net8.0", "Http Trigger", "bad name"));
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public async Task ATimeoutNamesTheCommand()
	{
		var runner = new FakeRunner { Hang = async ct => { await Task.Delay(Timeout.Infinite, ct); return new CommandResult(0, "", ""); } };
		var service = new FuncService(runner, () => "/bin/func", () => null) { CreateTimeout = TimeSpan.FromMilliseconds(100) };
		var ex = await Assert.ThrowsAsync<FuncException>(() => service.AddFunctionAsync("/tmp", "Http Trigger", "F2"));
		Assert.Contains("did not finish", ex.Message);
	}
}

/// <summary>
/// Runs the add-in's own code against a real Core Tools, when OD_FUNC names one. It needs no Azure account and starts no host.
/// </summary>
public class RealFuncTests
{
	[Fact]
	public async Task CreatesAProjectWithARealFunc()
	{
		var path = Environment.GetEnvironmentVariable(ToolLocator.FuncOverride);
		Assert.SkipWhen(string.IsNullOrEmpty(path) || !File.Exists(path), ToolLocator.FuncOverride + " does not name func.");
		var folder = Path.Combine(Path.GetTempPath(), "azf-real-" + Guid.NewGuid().ToString("N"));
		try {
			var service = new FuncService(new ProcessCommandRunner(), ToolLocator.Func, () => null);
			await service.RefreshAsync(TestContext.Current.CancellationToken);
			Assert.True(service.Status.FuncAvailable, service.Status.Detail);
			Assert.Matches(@"^\d+\.\d+\.\d+", service.Status.FuncVersion);
			await service.CreateProjectAsync(folder, "net10.0", "Http Trigger", "Function1", TestContext.Current.CancellationToken);
			Assert.True(File.Exists(Path.Combine(folder, "host.json")));
			Assert.True(File.Exists(Path.Combine(folder, "Function1.cs")));
			Assert.Single(Directory.GetFiles(folder, "*.csproj"));
			await service.AddFunctionAsync(folder, "Timer Trigger", "Tick", TestContext.Current.CancellationToken);
			Assert.True(File.Exists(Path.Combine(folder, "Tick.cs")));
		} finally {
			if (Directory.Exists(folder)) Directory.Delete(folder, true);
		}
	}
}

public class ConfiguredPathTests
{
	[Fact]
	public async Task AChosenFuncReplacesTheSearch()
	{
		var chosen = Path.GetTempFileName();
		try {
			var runner = new FakeRunner { Respond = (_, _) => new CommandResult(0, "4.1.0\n", "") };
			var service = new FuncService(runner, () => "/auto/func", () => "/auto/azurite") { ConfiguredFuncPath = chosen };
			await service.RefreshAsync(TestContext.Current.CancellationToken);
			Assert.Equal(chosen, service.Status.FuncPath);
			Assert.Contains(runner.Calls, c => c.Exe == chosen);
			Assert.DoesNotContain(runner.Calls, c => c.Exe == "/auto/func");
		} finally { File.Delete(chosen); }
	}

	[Fact]
	public async Task AChosenFuncThatIsMissingIsReportedNotReplaced()
	{
		var service = new FuncService(new FakeRunner(), () => "/auto/func", () => null) { ConfiguredFuncPath = "/no/such/func" };
		await service.RefreshAsync(TestContext.Current.CancellationToken);
		Assert.False(service.Status.FuncAvailable);
		Assert.Contains("/no/such/func", service.Status.Detail);
		Assert.Contains("Tools > Options", service.Status.Detail);
	}

	[Fact]
	public async Task AChosenAzuriteIsUsed()
	{
		var chosen = Path.GetTempFileName();
		try {
			var service = new FuncService(new FakeRunner(), () => null, () => null) { ConfiguredAzuritePath = chosen };
			await service.RefreshAsync(TestContext.Current.CancellationToken);
			Assert.Equal(chosen, service.Status.AzuritePath);
		} finally { File.Delete(chosen); }
	}

	[Fact]
	public void TheOptionsPageSaysWhatItFinds()
	{
		Assert.Equal("Found automatically: /x/func", ICSharpCode.CloudTools.ToolPathHint.Describe("", "/x/func"));
		Assert.Equal("Not found automatically.", ICSharpCode.CloudTools.ToolPathHint.Describe("  ", null));
		Assert.StartsWith("This file does not exist", ICSharpCode.CloudTools.ToolPathHint.Describe("/no/such", "/x/func"));
	}
}

public class HelpLinkTests
{
	[Fact]
	public async Task TheMissingFuncMessagePointsToTheManual()
	{
		Assert.Equal("https://opendevelop.net/manual/azure-functions", HelpLink.Url);
		var service = new FuncService(new FakeRunner(), () => null, () => null);
		await service.RefreshAsync(TestContext.Current.CancellationToken);
		Assert.Contains(HelpLink.Url, service.Status.Detail);
	}
}

public class FuncRequestsTests
{
	static string Root => Path.IsPathRooted("/x") ? "/work" : @"C:\work";

	[Fact]
	public void AGoodProjectRequestPasses() =>
		Assert.Null(FuncRequests.ValidateNewProject(Root, "App", "net10.0", "Http Trigger", _ => false, _ => false));

	[Theory]
	[InlineData("", "App", "net10.0", "Http Trigger")]
	[InlineData("relative", "App", "net10.0", "Http Trigger")]
	[InlineData("/work", "1App", "net10.0", "Http Trigger")]
	[InlineData("/work", "App name", "net10.0", "Http Trigger")]
	[InlineData("/work", "App", "net6.0", "Http Trigger")]
	[InlineData("/work", "App", "net10.0", "Evil Trigger")]
	public void ABadProjectRequestIsExplained(string parent, string name, string tfm, string template) =>
		Assert.NotNull(FuncRequests.ValidateNewProject(parent, name, tfm, template, _ => false, _ => false));

	[Fact]
	public void ANonEmptyTargetFolderIsRefused() =>
		Assert.Contains("not empty", FuncRequests.ValidateNewProject(Root, "App", "net10.0", "Http Trigger", _ => true, _ => true));

	[Fact]
	public void AnEmptyExistingFolderIsFine() =>
		Assert.Null(FuncRequests.ValidateNewProject(Root, "App", "net10.0", "Http Trigger", _ => true, _ => false));

	[Fact]
	public void FunctionRequestsAreChecked()
	{
		Assert.Null(FuncRequests.ValidateNewFunction(" Timer Trigger ", " Tick "));
		Assert.NotNull(FuncRequests.ValidateNewFunction("Timer Trigger", "bad name"));
		Assert.NotNull(FuncRequests.ValidateNewFunction("Nope", "Tick"));
	}
}
