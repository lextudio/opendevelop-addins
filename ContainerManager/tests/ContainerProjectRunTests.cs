using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Workspaces;
using Xunit;

namespace ContainerManager.Tests;

public sealed class ContainerProjectRunTests : IDisposable
{
	readonly string root = Directory.CreateTempSubdirectory("container-run").FullName;
	string Project => Path.Combine(root, "Web", "Web.csproj");
	string Assembly => Path.Combine(root, "Web", "bin", "Debug", "net11.0", "Web.dll");

	public void Dispose() => Directory.Delete(root, recursive: true);

	void Build(string frameworks, string? staticAssets = null)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(Assembly)!);
		File.WriteAllText(Assembly, "");
		File.WriteAllText(Path.ChangeExtension(Assembly, ".runtimeconfig.json"), "{\"runtimeOptions\":{" + frameworks + "}}");
		if (staticAssets != null)
			File.WriteAllText(Path.ChangeExtension(Assembly, ".staticwebassets.runtime.json"), staticAssets);
	}

	const string Console11 = """ "framework":{"name":"Microsoft.NETCore.App","version":"11.0.0"} """;
	const string Web11 = """ "frameworks":[{"name":"Microsoft.NETCore.App","version":"11.0.0"},{"name":"Microsoft.AspNetCore.App","version":"11.0.0"}] """;

	ContainerProjectRun Create(LaunchProfileSnapshot? profile = null) => ContainerProjectRun.Create(Project, Assembly, profile ?? new("Container", "Docker"), windowsPaths: false, () => 50123);

	static LaunchProfileSnapshot Profile(params (string Key, string Value)[] properties) =>
		new("Container", "Docker") { Properties = properties.ToDictionary(p => p.Key, p => p.Value) };

	[Fact]
	public void AConsoleProgram_RunsInTheRuntimeImage_WithItsFilesAtTheirOwnPaths()
	{
		Build(Console11);
		var run = Create(new("Container", "Docker") { CommandLineArguments = "--name \"two words\" x", EnvironmentVariables = new Dictionary<string, string> { ["GREETING"] = "hi there" } });
		Assert.Equal("mcr.microsoft.com/dotnet/runtime:11.0", run.Image);
		Assert.Equal(Assembly, run.Program);
		Assert.Equal(new[] { "--name", "two words", "x" }, run.Arguments);
		string directory = Path.GetDirectoryName(Project)!;
		Assert.Equal(new[] { directory + ":" + directory }, run.Volumes);
		Assert.Empty(run.Ports);
		Assert.Null(run.HostPort);
		run.ThrowIfNotDebuggable();

		var runtime = new AppleContainerRuntime(() => "/usr/local/bin/container", new FakeRunner());
		var command = runtime.ForegroundRunCommand(run.RunSpecification(), terminal: true);
		Assert.Equal("/usr/local/bin/container", command.Executable);
		Assert.Equal(new[] { "run", "-it", "--rm", "--name", run.ContainerName, "-e", "GREETING=hi there", "-v", directory + ":" + directory, "-w", directory,
			"mcr.microsoft.com/dotnet/runtime:11.0", "dotnet", Assembly, "--name", "two words", "x" }, command.Arguments);
		Assert.StartsWith("web-", run.ContainerName);
		Assert.NotEqual(run.ContainerName, Create().ContainerName);
	}

	[Fact]
	public void TheDebuggersContainer_KeepsItsInputOpen_MountsTheAdapterReadOnly_AndNamesNoCommand()
	{
		Build(Console11);
		var run = Create();
		var command = new AppleContainerRuntime(() => "/bin/container", new FakeRunner()).ForegroundRunCommand(run.DebugSpecification(), terminal: false);
		Assert.Equal(new[] { "run", "-i", "--rm", "--progress", "none" }, command.Arguments.Take(5));
		Assert.Contains(DotNetDebugLaunch.AdapterFolderVariable + ":/opt/opendevelop/debugger:ro", command.Arguments);
		Assert.Equal(run.Image, command.Arguments[^1]);
	}

	[Fact]
	public void AWebProgram_IsPublishedToThisComputerOnly()
	{
		Build(Web11);
		var run = Create();
		Assert.Equal("mcr.microsoft.com/dotnet/aspnet:11.0", run.Image);
		Assert.Equal(new[] { "127.0.0.1:50123:8080" }, run.Ports);
		Assert.Equal("8080", run.Environment["ASPNETCORE_HTTP_PORTS"]);
		Assert.Equal("Web in a container, http://localhost:50123", run.DisplayName);
		Assert.Null(run.BrowserAddress);

		run = Create(Profile(("httpPort", "32000"), ("launchBrowser", "true"), ("launchUrl", "{Scheme}://{ServiceHost}:{ServicePort}/swagger")));
		Assert.Equal(new[] { "127.0.0.1:32000:8080" }, run.Ports);
		Assert.Equal("http://localhost:32000/swagger", run.BrowserAddress);

		run = Create(Profile(("ports", "5000:8080, 9000:9000"), ("launchBrowser", "true")));
		Assert.Equal(new[] { "5000:8080", "9000:9000" }, run.Ports);
		Assert.Equal("http://localhost:5000/", run.BrowserAddress);
		Assert.Throws<ContainerOperationException>(() => Create(Profile(("httpPort", "many"))));
	}

	[Theory]
	[InlineData("8080", "127.0.0.1:50123:8080")]
	[InlineData("8080/tcp;9000:9000", "9000:9000,127.0.0.1:50123:8080")]
	public void AWebPortWithoutOneOfThisComputer_GetsOne(string ports, string published)
	{
		Build(Web11);
		var run = Create(Profile(("ports", ports)));
		Assert.Equal(published.Split(','), run.Ports);
		Assert.Equal(50123, run.HostPort);
	}

	[Theory]
	[InlineData("ASPNETCORE_HTTP_PORTS", "5005;5006", "127.0.0.1:50123:5005")]
	[InlineData("ASPNETCORE_URLS", "https://+:443;http://+:81", "127.0.0.1:50123:81")]
	[InlineData("ASPNETCORE_URLS", "http://[::]:82", "127.0.0.1:50123:82")]
	[InlineData("ASPNETCORE_URLS", "http://+", "127.0.0.1:50123:80")]
	public void TheProfilesVariables_SayWhereAServerListens(string name, string value, string port)
	{
		Build(Web11);
		var run = Create(new("Container", "Docker") { EnvironmentVariables = new Dictionary<string, string> { [name] = value } });
		Assert.Equal(new[] { port }, run.Ports);
		Assert.Equal(new[] { name }, run.Environment.Keys);
	}

	[Fact]
	public void StaticWebAssetsOfOtherProjectsAndPackages_AreMountedToo()
	{
		string library = Directory.CreateDirectory(Path.Combine(root, "Library", "wwwroot")).FullName;
		string own = Directory.CreateDirectory(Path.Combine(root, "Web", "wwwroot")).FullName;
		Build(Web11, "{\"ContentRoots\":" + System.Text.Json.JsonSerializer.Serialize(new[] { own + "/", library + "/", Path.Combine(root, "missing") }) + "}");
		string project = Path.GetDirectoryName(Project)!;
		Assert.Equal(new[] { project + ":" + project, library + ":" + library }, Create().Volumes);
	}

	[Fact]
	public void AnImageOfTheProfile_IsUsed_WithItsEntryPointReplaced()
	{
		Build(Console11.Replace("11.0.0", "10.0.0"));
		Create().ThrowIfNotDebuggable();
		Build(Console11.Replace("11.0.0", "9.0.0"));
		Assert.Contains(".NET 10", Assert.Throws<ContainerOperationException>(() => Create().ThrowIfNotDebuggable()).Message);
		var run = Create(Profile(("image", "my-tools:1")));
		run.ThrowIfNotDebuggable();
		Assert.Equal("my-tools:1", run.Image);
		var arguments = run.RunSpecification().ToArguments();
		int entry = arguments.ToList().IndexOf("--entrypoint");
		Assert.Equal(new[] { "--entrypoint", "env", "my-tools:1", "dotnet", Assembly }, arguments.Skip(entry));
		var runtime = new AppleContainerRuntime(() => "/bin/container", new FakeRunner());
		Assert.Throws<ContainerOperationException>(() => runtime.ForegroundRunCommand(Create(Profile(("image", "--privileged"))).RunSpecification(), false));
	}

	[Theory]
	[InlineData(""" "includedFrameworks":[{"name":"Microsoft.NETCore.App","version":"11.0.0"}] """, "self-contained")]
	[InlineData(""" "frameworks":[{"name":"Microsoft.NETCore.App","version":"11.0.0"},{"name":"Microsoft.WindowsDesktop.App","version":"11.0.0"}] """, "Microsoft.WindowsDesktop.App")]
	[InlineData(""" "tfm":"net11.0" """, "could not be read")]
	public void AProgramThatCannotRunInOne_SaysWhy(string options, string expected)
	{
		Build(options);
		Assert.Contains(expected, Assert.Throws<ContainerOperationException>(() => Create()).Message);
	}

	[Fact]
	public void AProjectThatIsNotBuilt_SaysSo()
		=> Assert.Contains("Build it", Assert.Throws<ContainerOperationException>(() => Create()).Message);

	[Fact]
	public void PathsAndArguments_AreTranslated()
	{
		Assert.Equal("/c/src/App/App.dll", ContainerProjectRun.ContainerPath(@"C:\src\App\App.dll", windowsPaths: true));
		Assert.Equal("/src/App", ContainerProjectRun.ContainerPath("/src/App", windowsPaths: false));
		Assert.Equal(new[] { "a", "", "b\"c", "d e" }, ContainerProjectRun.SplitArguments(" a \"\"  b\\\"c d\" \"e "));
		Assert.Empty(ContainerProjectRun.SplitArguments("  "));
	}
}
