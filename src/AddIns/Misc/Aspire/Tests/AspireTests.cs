using ICSharpCode.Aspire;
using ICSharpCode.CloudTools;
using Xunit;

namespace Aspire.Tests;

public sealed class AspireJsonTests
{
    const string Api = """{"name":"api-x1","displayName":"api","resourceType":"Project","state":"Running","healthStatus":"Healthy","urls":[{"name":"https","url":"https://localhost:7001"}],"environment":{"SECRET":"hunter2"},"properties":{"executable.pid":42,"project.path":"/s/Api.csproj"},"commands":{"stop":{"state":"Enabled"},"start":{"state":"Disabled"},"restart":{}}}""";

    [Fact]
    public void Resource_HasTheFieldsTheWindowShows_AndNoEnvironment()
    {
        var r = AspireJson.ReadResource(Api)!;
        Assert.Equal(("api-x1", "api", "Project", "Running", "Healthy"), (r.Name, r.DisplayName, r.Type, r.State, r.Health));
        Assert.Equal(["https://localhost:7001"], r.Urls);
        Assert.True(r.CanAttach);
        Assert.True(r.Has("stop"));
        Assert.True(r.Has("restart"));
        Assert.False(r.Has("start"));
        Assert.DoesNotContain("hunter2", r.ToString());
    }

    [Theory]
    [InlineData("""{"name":"c","state":"Running","properties":{"executable.pid":42}}""")]
    [InlineData("""{"name":"c","state":"Finished","properties":{"executable.pid":42,"project.path":"/a.csproj"}}""")]
    [InlineData("""{"name":"c","state":"Running","properties":{"executable.pid":0,"project.path":"/a.csproj"}}""")]
    public void Attach_NeedsARunningProjectWithItsProcess(string json) => Assert.False(AspireJson.ReadResource(json)!.CanAttach);

    [Fact]
    public void UnreadableOutput_IsNotRepeatedInTheMessage()
    {
        var ex = Assert.Throws<AspireException>(() => AspireJson.ReadResource("""{"name":"a","environment":{"KEY":"hunter2" """));
        Assert.DoesNotContain("hunter2", ex.ToString());
    }

    [Fact]
    public void EmptyOutput_MeansNothingRuns()
    {
        Assert.Null(AspireJson.ReadResource(""));
        Assert.Empty(AspireJson.ReadAppHosts(""));
    }

    [Fact]
    public void AppHost_TextLeavesOutTheDashboardToken()
    {
        var host = Assert.Single(AspireJson.ReadAppHosts("""[{"appHostPath":"/s/A.csproj","appHostPid":7,"dashboardUrl":"https://localhost:1/login?t=tok"}]"""));
        Assert.Equal("https://localhost:1/login?t=tok", host.DashboardUrl);
        Assert.DoesNotContain("tok", host.ToString());
    }

    [Fact]
    public void Doctor_ListsOnlyProblems_WithTheirFix()
    {
        var problems = AspireJson.ReadDoctorProblems("""{"checks":[{"name":"dotnet-sdk","status":"pass","message":"ok"},{"name":"container-runtime","status":"fail","message":"No runtime","fix":"Install Docker"}]}""");
        Assert.Equal("Error: No runtime\n  Install Docker", Assert.Single(problems));
    }
}

public sealed class AppHostWiringTests
{
    const string Program = "var builder = DistributedApplication.CreateBuilder(args);\n\nbuilder.Build().Run();\n";
    static readonly string Root = OperatingSystem.IsWindows() ? @"C:\s" : "/s";
    static string In(params string[] parts) => Path.Combine([Root, .. parts]);
    static readonly string File = In("Shop.AppHost", "AppHost.cs");

    [Fact]
    public void Projects_AreAddedBeforeBuild_ByPath()
        => Assert.Equal("""
            var builder = DistributedApplication.CreateBuilder(args);

            var api = builder.AddDotnetProject("api", "../Shop.Api/Shop.Api.csproj");
            var webFront = builder.AddDotnetProject("web-front", "../Shop.Web.Front/Shop.Web.Front.csproj");

            builder.Build().Run();

            """.ReplaceLineEndings("\n"),
            AppHostWiring.AddProjects(Program, File, [In("Shop.Api", "Shop.Api.csproj"), In("Shop.Web.Front", "Shop.Web.Front.csproj")], "Shop", usePaths: true));

    [Fact]
    public void OlderAppHost_UsesTheProjectsClass_AndItsOwnBuilderNameIndentAndLineEnds()
    {
        var source = "class P {\r\n\tstatic async Task Main(string[] args) {\r\n\t\tvar b = DistributedApplication.CreateBuilder(args);\r\n\t\tawait b.Build().RunAsync();\r\n\t}\r\n}\r\n";
        var changed = AppHostWiring.AddProjects(source, File, [In("Shop.Api", "Shop.Api.csproj")], "Shop", usePaths: false);
        Assert.Equal(source.Replace("\t\tawait", "\t\tvar api = b.AddProject<Projects.Shop_Api>(\"api\");\r\n\r\n\t\tawait"), changed);
    }

    [Fact]
    public void AddingTwice_ChangesNothing()
    {
        string[] projects = [In("Shop.Api", "Shop.Api.csproj")];
        foreach (var usePaths in new[] { true, false }) {
            var once = AppHostWiring.AddProjects(Program, File, projects, "Shop", usePaths);
            Assert.Same(once, AppHostWiring.AddProjects(once, File, projects, "Shop", usePaths));
        }
    }

    [Fact]
    public void AProjectWhoseNameEndsTheSame_IsNotTakenForTheOther()
    {
        var once = AppHostWiring.AddProjects(Program, File, [In("Shop.Api", "Shop.Api.csproj")], "Shop", true);
        Assert.False(AppHostWiring.Mentions(once, In("Api", "Api.csproj")));
    }

    [Fact]
    public void NamesInUse_AreNotUsedAgain()
    {
        var source = Program.Replace("\n\nb", "\nvar api = builder.AddRedis(\"api\");\nb");
        var changed = AppHostWiring.AddProjects(source, File, [In("Shop.Api", "Shop.Api.csproj")], "Shop", true);
        Assert.Contains("var api2 = builder.AddDotnetProject(\"api-2\"", changed);
    }

    [Fact]
    public void NoBuildCall_IsReported()
        => Assert.Throws<AspireException>(() => AppHostWiring.AddProjects("// builder.Build()\n", File, [In("A", "A.csproj")], "Shop", true));

    [Theory]
    [InlineData("Shop.Api", "api")]
    [InlineData("Shop", "shop")]
    [InlineData("Shopping", "shopping")]
    [InlineData("Shop.2Go", "app-2go")]
    [InlineData("My_Great  App", "my-great-app")]
    [InlineData("商店", "app")]
    public void ResourceNames_AreValid(string project, string expected) => Assert.Equal(expected, AppHostWiring.ResourceName(project, "Shop", []));

    [Fact]
    public void KeywordNames_BecomeValidVariables()
        => Assert.Contains("var defaultProject = builder.", AppHostWiring.AddProjects(Program, File, [In("Shop.Default", "Shop.Default.csproj")], "Shop", true));

    [Theory]
    [InlineData("""<PackageReference Include="Aspire.Hosting.AppHost" Version="17.0.2" />""", true)]
    [InlineData("""<Sdk Name="Aspire.AppHost.Sdk" Version="9.0.0" />""", true)]
    [InlineData("<IsAspireHost>true</IsAspireHost>", true)]
    [InlineData("""<PackageReference Include="Aspire.Hosting.Redis" Version="17.0.2" />""", false)]
    public void AppHosts_AreRecognized(string project, bool expected) => Assert.Equal(expected, AppHostProject.IsAppHost(project));
}

public sealed class AspireCommandsTests
{
    static readonly string Host = OperatingSystem.IsWindows() ? @"C:\s\A.csproj" : "/s/A.csproj";

    [Fact]
    public void Commands_MatchTheCheckedCommandLines()
    {
        Assert.Equal(["describe", "--apphost", Host, "--follow", "--format", "Json", "--non-interactive", "--nologo"], AspireCommands.Follow(Host));
        Assert.Equal(["resource", "api", "restart", "--apphost", Host, "--non-interactive", "--nologo"], AspireCommands.OnResource(Host, "api", "restart"));
        Assert.Equal(["run", "--apphost", Host, "--non-interactive", "--nologo"], AspireCommands.Run(Host));
    }

    [Fact]
    public void BadInput_IsRefused()
    {
        Assert.Throws<AspireException>(() => AspireCommands.OnResource(Host, "--all", "stop"));
        Assert.Throws<AspireException>(() => AspireCommands.OnResource(Host, "api", "delete"));
        Assert.Throws<AspireException>(() => AspireCommands.Stop("A.csproj"));
    }

    [Fact]
    public void ChosenSdk_ComesFirst()
    {
        var dotnet = Path.Combine(Path.GetDirectoryName(Host)!, "dotnet");
        var env = SdkEnvironment.For(dotnet, "/usr/bin");
        Assert.Equal(Path.GetDirectoryName(dotnet), env["DOTNET_ROOT"]);
        Assert.StartsWith(Path.GetDirectoryName(dotnet) + Path.PathSeparator, env["PATH"]);
        Assert.Empty(SdkEnvironment.For(null, "/usr/bin"));
    }

    [Theory]
    [InlineData("Shop", true)]
    [InlineData("1Shop", false)]
    [InlineData("../Shop", false)]
    [InlineData("", false)]
    public void NewAppNames_AreChecked(string name, bool ok) => Assert.Equal(ok, NewAppRequest.Validate(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), name) == null);
}

public sealed class AspireServiceTests
{
    sealed class FakeProcess : IAspireProcess
    {
        public Func<IReadOnlyList<string>, CommandResult> OnRun = _ => new CommandResult(0, "", "");
        public List<string> Lines = [];
        public Action? AfterLines;
        public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, string? workingDirectory, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
            => Task.FromResult(OnRun(arguments));
        public Task StreamAsync(string executable, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Action<string> onLine, CancellationToken cancellationToken)
        {
            Lines.ForEach(onLine);
            AfterLines?.Invoke();
            return Task.CompletedTask;
        }
    }

    static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Follow_KeepsTheLatestState_HidesHelpers_AndForgetsAllAtTheEnd()
    {
        var process = new FakeProcess { Lines = {
            """{"name":"api","state":"Starting"}""", """{"name":"__build-api","state":"Running"}""",
            """{"name":"api","state":"Running"}""", """{"name":"api","state":""}""" } };
        var service = new AspireService(process, () => "aspire");
        IReadOnlyList<AspireResource> seen = [];
        process.AfterLines = () => seen = service.Resources;
        await service.FollowAsync(new RunningAppHost("/s/A.csproj", 1, null), "/s/A.csproj", Ct);
        Assert.Equal("Running", Assert.Single(seen).State);
        Assert.Empty(service.Resources);
        Assert.Null(service.Running);
    }

    [Fact]
    public async Task Failure_ShowsTheToolsMessage()
    {
        var service = new AspireService(new FakeProcess { OnRun = _ => new CommandResult(3, "", "The AppHost is not running.\n") }, () => "aspire");
        var ex = await Assert.ThrowsAsync<AspireException>(() => service.StopAsync(Path.Combine(Path.GetTempPath(), "A.csproj"), Ct));
        Assert.Equal("The AppHost is not running.", ex.Message);
    }

    [Fact]
    public async Task MissingCli_SaysHowToGetIt()
    {
        var service = new AspireService(new FakeProcess(), () => null);
        Assert.Contains("not found", (await Assert.ThrowsAsync<AspireException>(() => service.ReadVersionAsync(Ct))).Message);
    }

    [Fact]
    public async Task SeveralSolutionFiles_AreRefusedBeforeInit()
    {
        var directory = Directory.CreateTempSubdirectory("od-aspire-").FullName;
        try {
            File.WriteAllText(Path.Combine(directory, "A.sln"), "");
            File.WriteAllText(Path.Combine(directory, "B.slnx"), "");
            var service = new AspireService(new FakeProcess { OnRun = _ => throw new InvalidOperationException("ran") }, () => "aspire");
            await Assert.ThrowsAsync<AspireException>(() => service.CreateAppHostAsync(directory, Ct));
        } finally {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task RunningAppHost_IsFoundThroughASymbolicLink()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Symbolic links need a privilege on Windows.");
        var directory = Directory.CreateTempSubdirectory("od-aspire-").FullName;
        try {
            var real = Directory.CreateDirectory(Path.Combine(directory, "real")).FullName;
            File.WriteAllText(Path.Combine(real, "A.csproj"), "");
            Directory.CreateSymbolicLink(Path.Combine(directory, "link"), real);
            var json = $$"""[{"appHostPath":"{{Path.Combine(real, "A.csproj")}}","appHostPid":7}]""";
            var service = new AspireService(new FakeProcess { OnRun = _ => new CommandResult(0, json, "") }, () => "aspire");
            Assert.Equal(7, (await service.FindRunningAsync(Path.Combine(directory, "link", "A.csproj"), Ct))?.ProcessId);
        } finally {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Cancelling_EndsTheFollowedProgram()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses a shell script.");
        var script = Path.GetTempFileName();
        try {
            File.WriteAllText(script, "#!/bin/sh\necho $$\nexec sleep 60\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            int pid = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new AspireProcess().StreamAsync(script, [], new Dictionary<string, string>(), line => { pid = int.Parse(line); cancel.Cancel(); }, cancel.Token));
            for (int i = 0; i < 50 && Alive(pid); i++) await Task.Delay(100, Ct);
            Assert.False(Alive(pid));
        } finally {
            File.Delete(script);
        }

        static bool Alive(int pid)
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; }
        }
    }
}
