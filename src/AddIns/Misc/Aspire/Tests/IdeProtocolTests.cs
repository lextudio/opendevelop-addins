using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ICSharpCode.Aspire;
using Xunit;

namespace Aspire.Tests;

/// <summary>The endpoint over real HTTP and a real web socket, with a stand-in for the IDE.</summary>
public sealed class IdeEndpointTests : IServiceRunner, IDisposable
{
    const string Request = """
        {"launch_configurations":[{"type":"project","project_path":"/s/Api/Api.csproj","mode":"Debug","launch_profile":"https"}],
         "env":[{"name":"PORT","value":"5001"},{"name":"EMPTY"}],"args":["--a","b c"]}
        """;

    static CancellationToken Cancel => TestContext.Current.CancellationToken;
    readonly IdeEndpoint endpoint;
    readonly HttpClient http = new();
    ServiceRequest? started;
    IServiceEvents? events;
    int stops;
    Exception? failure;

    public IdeEndpointTests()
    {
        endpoint = new IdeEndpoint(this);
        http.BaseAddress = new Uri("http://" + endpoint.Environment["DEBUG_SESSION_PORT"]);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", endpoint.Environment["DEBUG_SESSION_TOKEN"]);
    }

    Task<Func<Task>> IServiceRunner.StartAsync(ServiceRequest request, IServiceEvents serviceEvents, CancellationToken cancellationToken)
    {
        if (failure != null)
            throw failure;
        (started, events) = (request, serviceEvents);
        return Task.FromResult<Func<Task>>(() => { stops++; return Task.CompletedTask; });
    }

    public void Dispose()
    {
        http.Dispose();
        endpoint.Dispose();
    }

    Task<HttpResponseMessage> PutAsync(string body) => http.PutAsync("/run_session", new StringContent(body, Encoding.UTF8, "application/json"), Cancel);

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task EveryRequestNeedsTheToken(string? token)
    {
        http.DefaultRequestHeaders.Authorization = token == null ? null : new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/info", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PutAsync(Request)).StatusCode);
        Assert.Null(started);
    }

    [Fact]
    public async Task Info_NamesTheProtocolVersionsAndProjects()
    {
        using var info = JsonDocument.Parse(await http.GetStringAsync("/info", Cancel));
        Assert.Contains("2025-10-01", info.RootElement.GetProperty("protocols_supported").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal("project", Assert.Single(info.RootElement.GetProperty("supported_launch_configurations").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Put_StartsTheService_AndDeleteStopsItOnce()
    {
        var response = await PutAsync(Request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(("/s/Api/Api.csproj", "https", true), (started!.ProjectPath, started.LaunchProfile, started.UseLaunchProfile));
        Assert.Equal(["--a", "b c"], started.Arguments!);
        Assert.Equal("5001", started.Environment["PORT"]);
        Assert.Equal("", started.Environment["EMPTY"]);

        Assert.Equal(HttpStatusCode.OK, (await http.DeleteAsync(response.Headers.Location, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(response.Headers.Location, Cancel)).StatusCode);
        Assert.Equal(1, stops);
    }

    [Fact]
    public async Task Put_AnswersAFailedStartWithItsMessage()
    {
        failure = new InvalidOperationException("It was not built.");
        var response = await PutAsync(Request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Contains("It was not built.", await response.Content.ReadAsStringAsync(Cancel));
    }

    [Theory]
    [InlineData("")]
    [InlineData("hunter2 {")]
    [InlineData("""{"launch_configurations":[{"type":"python","program_path":"/a.py"}],"env":[{"name":"KEY","value":"hunter2"}]}""")]
    public async Task Put_RefusesWhatIsNoProject_WithoutRepeatingIt(string body)
    {
        var response = await PutAsync(body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain("hunter2", await response.Content.ReadAsStringAsync(Cancel));
    }

    [Fact]
    public async Task Notifications_TellProcessOutputAndEnd_AlsoWhatCameBeforeTheSocket()
    {
        var id = (await PutAsync(Request)).Headers.Location!.Segments[^1];
        events!.Started(42);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", http.DefaultRequestHeaders.Authorization!.ToString());
        await socket.ConnectAsync(new Uri("ws://" + endpoint.Environment["DEBUG_SESSION_PORT"] + "/run_session/notify"), Cancel);
        events.Output("grüß", true);
        events.Ended(-1);

        var (process, log, end) = (await ReadAsync(), await ReadAsync(), await ReadAsync());
        Assert.Equal(("processRestarted", id, 42), (Text(process, "notification_type"), Text(process, "session_id"), process.GetProperty("pid").GetInt32()));
        Assert.Equal(("serviceLogs", "grüß\n", true), (Text(log, "notification_type"), Text(log, "log_message"), log.GetProperty("is_std_err").GetBoolean()));
        Assert.Equal(("sessionTerminated", uint.MaxValue), (Text(end, "notification_type"), end.GetProperty("exit_code").GetUInt32()));

        async Task<JsonElement> ReadAsync()
        {
            var buffer = new byte[4096];
            var read = await socket.ReceiveAsync(buffer, Cancel);
            Assert.True(read.EndOfMessage);
            Assert.Equal((byte)'\n', buffer[read.Count - 1]);
            return JsonDocument.Parse(buffer.AsMemory(0, read.Count)).RootElement.Clone();
        }
        static string? Text(JsonElement e, string name) => e.GetProperty(name).GetString();
    }

    [Fact]
    public async Task Closing_StopsTheServicesThatStillRun()
    {
        await PutAsync(Request);
        endpoint.Dispose();
        Assert.Equal(1, stops);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync("/info", Cancel));
    }

    [Fact]
    public void AbsentArguments_AreNotTheSameAsNone()
    {
        const string project = """{"launch_configurations":[{"type":"project","project_path":"/a.csproj","disable_launch_profile":true}]""";
        var absent = IdeEndpoint.ReadRequest(project + "}");
        Assert.Null(absent.Arguments);
        Assert.False(absent.UseLaunchProfile);
        Assert.Empty(IdeEndpoint.ReadRequest(project + ""","args":[]}""").Arguments!);
    }
}

public sealed class AspireRunTests
{
    static string P(string name) => Path.Combine(Path.GetTempPath(), "od-none", name + ".csproj");
    static readonly string Host = P("Host");

    static SolutionProject Project(string name, bool runnable, params string[] references) => new(P(name), runnable, references.Select(P).ToArray());

    static readonly SolutionProject[] Projects = [
        Project("Host", true, "Api", "Web"), Project("Api", true), Project("Web", true, "Middle"), Project("Middle", false, "Data"), Project("Data", false)];

    static string Debugged(string? chosen, params string[] withBreakpoints)
    {
        var choice = DebugChoice.For(Host, chosen == null ? null : P(chosen), withBreakpoints.Select(P).ToArray(), Projects);
        return string.Join(",", Projects.Where(p => choice.Includes(p.Path)).Select(p => Path.GetFileNameWithoutExtension(p.Path))) + (choice.DebugsAppHost ? "+Host" : "");
    }

    [Fact]
    public void TheDebuggerGets_TheChosenProject_OtherwiseAllWithBreakpoints()
    {
        Assert.Equal("Api", Debugged("Api", "Web"));
        Assert.Equal("Web", Debugged("OfAnotherSolution", "Web"));
        Assert.Equal("Web+Host", Debugged(null, "Web", "Host"));
        Assert.Equal("Api,Web", Debugged(null, "Api", "Web"));
        Assert.Equal("Web", Debugged(null, "Data"));
        Assert.Equal("Api,Web", Debugged(null, "Api", "Data"));
        Assert.Equal("+Host", Debugged(null, "Host"));
        Assert.Equal("", Debugged(null));
    }

    [Fact]
    public void TheDashboardsLoginToken_IsNotLogged()
        => Assert.Equal("Login to the dashboard at https://localhost:1/login?t=...", AspireRun.HideToken("Login to the dashboard at https://localhost:1/login?t=0a1b2c"));

    [Fact]
    public void AProjectOutsideTheSolution_RunsWithDotNet_AsBuilt()
    {
        var request = new ServiceRequest("/s/A.csproj", true, null, ["x"], new Dictionary<string, string>(), "Debug");
        Assert.Equal(["run", "--project", "/s/A.csproj", "--no-build", "--configuration", "Debug", "--no-launch-profile", "--", "x"], AspireRun.DotNetRunArguments(request));
        Assert.Equal(["run", "--file", "/s/a.cs", "--no-launch-profile"], AspireRun.DotNetRunArguments(request with { ProjectPath = "/s/a.cs", Arguments = null, Configuration = null }));
    }
}
