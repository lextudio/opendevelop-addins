using ICSharpCode.CloudTools;
using ICSharpCode.GoogleCloud;
using Xunit;

namespace GoogleCloud.Tests;

sealed class FakeRunner : ICommandRunner
{
	public List<string[]> Calls { get; } = new();
	public Func<string[], CommandResult> Respond { get; set; } = _ => new CommandResult(0, "", "");
	public Func<string[], CancellationToken, Task<CommandResult>>? RespondAsync { get; set; }

	public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
	{
		var args = arguments.ToArray();
		Calls.Add(args);
		return RespondAsync != null ? RespondAsync(args, cancellationToken) : Task.FromResult(Respond(args));
	}
}

// The JSON samples below are written from the documented shape of gcloud's output, not captured from a real run.
public class GcloudJsonTests
{
	[Fact]
	public void ParsesVersion() =>
		Assert.Equal("594.0.1", GcloudJson.ParseVersion("Google Cloud SDK 594.0.1\nbq 2.1.0\ncore 2026.11.21\n"));

	[Fact]
	public void ParsesConfig()
	{
		var config = GcloudJson.ParseConfig("""{"core":{"account":"me@example.com","project":"my-proj"},"compute":{"region":"europe-west1"}}""");
		Assert.Equal("me@example.com", config.Account);
		Assert.Equal("my-proj", config.Project);
		Assert.Equal("europe-west1", config.Region);
	}

	[Fact]
	public void RunRegionWinsOverComputeRegion()
	{
		var config = GcloudJson.ParseConfig("""{"run":{"region":"us-east1"},"compute":{"region":"europe-west1"}}""");
		Assert.Equal("us-east1", config.Region);
		Assert.Null(config.Account);
	}

	[Theory]
	[InlineData("")]
	[InlineData("{}")]
	public void EmptyConfigIsTolerated(string json) => Assert.Equal(new GcloudConfig(null, null, null), GcloudJson.ParseConfig(json));

	[Fact]
	public void ParsesAccounts()
	{
		var list = GcloudJson.ParseAccounts("""[{"account":"a@x.com","status":"ACTIVE"},{"account":"b@x.com","status":""}]""");
		Assert.Equal(2, list.Count);
		Assert.True(list[0].Active);
		Assert.False(list[1].Active);
	}

	[Fact]
	public void ParsesServicesSortedAndTolerant()
	{
		const string json = """
			[{"metadata":{"name":"web","labels":{"cloud.googleapis.com/location":"us-central1"}},
			  "status":{"url":"https://web-abc.a.run.app","latestReadyRevisionName":"web-00002",
			    "conditions":[{"type":"Ready","status":"True"}]}},
			 {"metadata":{"name":"api"}},
			 {"spec":{}}]
			""";
		var list = GcloudJson.ParseServices(json);
		Assert.Equal(new[] { "api", "web" }, list.Select(s => s.Name));
		Assert.Equal("", list[0].Region);
		Assert.Null(list[0].Ready);
		Assert.Equal("us-central1", list[1].Region);
		Assert.True(list[1].Ready);
		Assert.Equal("https://web-abc.a.run.app", list[1].Url);
		Assert.Equal("web-00002", list[1].LatestRevision);
	}

	[Fact]
	public void NotJsonIsReportedNotThrownRaw() =>
		Assert.Throws<GcloudException>(() => GcloudJson.ParseServices("ERROR: (gcloud) boom"));
}

// Captured from gcloud 596.0.0 (`gcloud run services list --format=json`) on 2026-12-15 for a service deployed from Google's hello
// sample; the project, project number, URL host and timestamps are replaced, and spec/metadata noise is dropped.
public class RealGcloudSampleTests
{
	const string ServicesJson = """
[
  {
    "apiVersion": "serving.knative.dev/v1",
    "kind": "Service",
    "metadata": {
      "labels": {
        "cloud.googleapis.com/location": "us-central1"
      },
      "name": "od-verify-hello",
      "namespace": "123456789012"
    },
    "status": {
      "address": {
        "url": "https://od-verify-hello-abcdefghij-uc.a.run.app"
      },
      "conditions": [
        {
          "lastTransitionTime": "2026-12-15T14:39:38.665976Z",
          "status": "True",
          "type": "Ready"
        },
        {
          "lastTransitionTime": "2026-12-15T14:39:33.752584Z",
          "status": "True",
          "type": "ConfigurationsReady"
        },
        {
          "lastTransitionTime": "2026-12-15T14:39:38.614786Z",
          "status": "True",
          "type": "RoutesReady"
        }
      ],
      "latestCreatedRevisionName": "od-verify-hello-00001-rvg",
      "latestReadyRevisionName": "od-verify-hello-00001-rvg",
      "observedGeneration": 1,
      "traffic": [
        {
          "latestRevision": true,
          "percent": 100,
          "revisionName": "od-verify-hello-00001-rvg"
        }
      ],
      "url": "https://od-verify-hello-abcdefghij-uc.a.run.app"
    }
  }
]
""";

	[Fact]
	public void ParseServicesReadsARealGcloudSample()
	{
		var service = Assert.Single(GcloudJson.ParseServices(ServicesJson));
		Assert.Equal("od-verify-hello", service.Name);
		Assert.Equal("us-central1", service.Region);
		Assert.Equal("https://od-verify-hello-abcdefghij-uc.a.run.app", service.Url);
		Assert.True(service.Ready);
		Assert.Equal("od-verify-hello-00001-rvg", service.LatestRevision);
	}
}

public class GcloudLocatorTests
{
	[Fact]
	public void OverrideWinsAndMustExist()
	{
		Func<string, string?> env = k => k == "OD_GCLOUD" ? "/x/gcloud" : null;
		Assert.Equal("/x/gcloud", GcloudLocator.Locate(false, "/h", env, p => p == "/x/gcloud"));
		Assert.Null(GcloudLocator.Locate(false, "/h", env, _ => false));
	}

	[Fact]
	public void PathIsSearchedBeforeKnownLocations()
	{
		Func<string, string?> env = k => k == "PATH" ? "/a:/b" : null;
		Assert.Equal("/b/gcloud", GcloudLocator.Locate(false, "/h", env, p => p is "/b/gcloud" or "/usr/local/bin/gcloud"));
	}

	[Fact]
	public void KnownLocationIsUsedWhenPathLacksIt()
	{
		Assert.Equal("/h/google-cloud-sdk/bin/gcloud", GcloudLocator.Locate(false, "/h", _ => null, p => p == "/h/google-cloud-sdk/bin/gcloud"));
		Assert.Null(GcloudLocator.Locate(false, "/h", _ => null, _ => false));
	}

	[Fact]
	public void WindowsUsesTheCmdScript()
	{
		Func<string, string?> env = k => k == "LOCALAPPDATA" ? @"C:\Users\u\AppData\Local" : null;
		var found = GcloudLocator.Locate(true, @"C:\Users\u", env, p => p.EndsWith("gcloud.cmd"));
		Assert.NotNull(found);
		Assert.EndsWith("gcloud.cmd", found);
	}

	[Fact]
	public void AdcFileIsOnlyTestedForExistence()
	{
		var state = GcloudLocator.DetectAdc(false, "/h", k => k == "GOOGLE_APPLICATION_CREDENTIALS" ? "/k.json" : null, p => p == "/h/.config/gcloud/application_default_credentials.json");
		Assert.True(state.FilePresent);
		Assert.True(state.EnvironmentVariableSet);
	}

	[Fact]
	public void AdcFollowsCloudSdkConfig()
	{
		var state = GcloudLocator.DetectAdc(false, "/h", k => k == "CLOUDSDK_CONFIG" ? "/cfg" : null, _ => false);
		Assert.False(state.FilePresent);
		Assert.Equal(Path.Combine("/cfg", "application_default_credentials.json"), state.FilePath);
	}
}

public class GcloudCommandsTests
{
	[Theory]
	[InlineData("my-service", true)]
	[InlineData("a", true)]
	[InlineData("My-Service", false)]
	[InlineData("1abc", false)]
	[InlineData("abc-", false)]
	[InlineData("a b", false)]
	public void ServiceNames(string name, bool valid) => Assert.Equal(valid, GcloudCommands.IsValidServiceName(name));

	[Fact]
	public void ServiceNameLimitIs49Characters()
	{
		Assert.True(GcloudCommands.IsValidServiceName("a" + new string('b', 48)));
		Assert.False(GcloudCommands.IsValidServiceName("a" + new string('b', 49)));
	}

	[Theory]
	[InlineData("us-central1", true)]
	[InlineData("europe-west4", true)]
	[InlineData("us central1", false)]
	[InlineData("", false)]
	public void Regions(string region, bool valid) => Assert.Equal(valid, GcloudCommands.IsValidRegion(region));

	[Theory]
	[InlineData("--impersonate-service-account=x")]
	[InlineData("a&calc")]
	[InlineData("a b")]
	[InlineData("p\"q")]
	public void UnsafeOperandsAreRefused(string value) => Assert.Throws<GcloudException>(() => GcloudCommands.ListServices(value));

	[Fact]
	public void DeployRunsFromSourceInTheProjectFolder() =>
		Assert.Equal(new[] { "run", "deploy", "web", "--source", ".", "--project", "p1", "--region", "us-central1" }, GcloudCommands.Deploy("p1", "us-central1", "web"));

	[Fact]
	public void NoCommandPrintsACredential()
	{
		var all = new[] {
			GcloudCommands.Version(), GcloudCommands.ConfigList(), GcloudCommands.AuthList(), GcloudCommands.ListServices("p"),
			GcloudCommands.ReadLogs("p", "us-central1", "s", 10), GcloudCommands.Deploy("p", "us-central1", "s"),
			GcloudCommands.SignIn(), GcloudCommands.SignInApplicationDefault(),
		};
		Assert.DoesNotContain(all, a => a.Contains("print-access-token") || a.Contains("print-identity-token") || a.Contains("--impersonate-service-account"));
	}

	[Fact]
	public void LogLimitIsClamped() => Assert.Contains("500", GcloudCommands.ReadLogs("p", "us-central1", "s", 100000));
}

public class DeployPlannerTests
{
	[Theory]
	[InlineData("My.Web_App", "my-web-app")]
	[InlineData("123", "app-123")]
	[InlineData("--x--", "x")]
	public void SuggestsAValidName(string project, string expected)
	{
		var name = DeployPlanner.SuggestServiceName(project);
		Assert.Equal(expected, name);
		Assert.True(GcloudCommands.IsValidServiceName(name));
	}

	[Fact]
	public void LongNamesAreCut() =>
		Assert.True(GcloudCommands.IsValidServiceName(DeployPlanner.SuggestServiceName(new string('a', 80))));

	[Fact]
	public void PlanForSupportedFrameworkHasNoWarning()
	{
		var plan = DeployPlanner.Create("/usr/bin/gcloud", "/src/web", new[] { "net10.0" }, "p1", "us-central1", "web");
		Assert.Empty(plan.Warnings);
		Assert.Equal("/src/web", plan.WorkingDirectory);
		Assert.Equal("gcloud run deploy web --source . --project p1 --region us-central1", plan.CommandLine);
	}

	[Fact]
	public void UnlistedFrameworkWarnsButDoesNotFail()
	{
		var plan = DeployPlanner.Create("g", "/d", new[] { "net9.0" }, "p1", "us-central1", "web");
		Assert.Single(plan.Warnings);
		Assert.Contains("net9.0", plan.Warnings[0]);
	}

	[Fact]
	public void InvalidInputIsRefused()
	{
		Assert.Throws<GcloudException>(() => DeployPlanner.Create("g", "/d", new[] { "net10.0" }, "p1", "us-central1", "Bad Name"));
		Assert.Throws<GcloudException>(() => DeployPlanner.Create("g", "/d", new[] { "net10.0" }, "p1", "nowhere", "web"));
	}
}

public class GcloudServiceTests
{
	const string ConfigJson = """{"core":{"account":"me@example.com","project":"p1"},"run":{"region":"us-central1"}}""";
	const string ServicesJson = """[{"metadata":{"name":"web","labels":{"cloud.googleapis.com/location":"us-central1"}}}]""";

	static GcloudService Create(FakeRunner runner, string? path = "/usr/bin/gcloud") =>
		new(runner, () => path, () => new AdcState(true, false, "/adc.json"));

	static CommandResult Answer(string[] args) => args switch {
		["--version"] => new CommandResult(0, "Google Cloud SDK 594.0.1\n", ""),
		["config", ..] => new CommandResult(0, ConfigJson, ""),
		["run", "services", "list", ..] => new CommandResult(0, ServicesJson, ""),
		["run", "services", "logs", ..] => new CommandResult(0, "line1\nline2\n", ""),
		_ => new CommandResult(1, "", "unexpected"),
	};

	[Fact]
	public async Task RefreshReadsStatusAndServices()
	{
		var runner = new FakeRunner { Respond = Answer };
		var service = Create(runner);
		var changed = 0;
		service.Changed += (_, _) => changed++;
		await service.RefreshAsync();
		Assert.True(service.Status.Available);
		Assert.Equal("594.0.1", service.Status.Version);
		Assert.Equal("me@example.com", service.Status.Account);
		Assert.Equal("p1", service.Status.Project);
		Assert.Equal("web", service.Services.Single().Name);
		Assert.Null(service.LastError);
		Assert.Equal(1, changed);
		Assert.All(runner.Calls, a => Assert.DoesNotContain("--impersonate-service-account", a));
	}

	[Fact]
	public async Task MissingGcloudIsAStatusNotAnError()
	{
		var runner = new FakeRunner();
		var service = Create(runner, null);
		await service.RefreshAsync();
		Assert.False(service.Status.Available);
		Assert.Contains("not found", service.Status.Detail);
		Assert.Empty(runner.Calls);
		Assert.Null(service.LastError);
	}

	[Fact]
	public async Task NoAccountFallsBackToAuthListAndSkipsServices()
	{
		var runner = new FakeRunner {
			Respond = a => a switch {
				["config", ..] => new CommandResult(0, "{}", ""),
				["auth", "list", ..] => new CommandResult(0, "[]", ""),
				_ => Answer(a),
			},
		};
		var service = Create(runner);
		await service.RefreshAsync();
		Assert.True(service.Status.Available);
		Assert.Null(service.Status.Account);
		Assert.Empty(service.Services);
		Assert.DoesNotContain(runner.Calls, a => a is ["run", ..]);
	}

	[Fact]
	public async Task FailureBecomesLastErrorWithGcloudsMessage()
	{
		var runner = new FakeRunner { Respond = a => a[0] == "--version" ? new CommandResult(1, "", "ERROR: broken install\nsecond line") : Answer(a) };
		var service = Create(runner);
		await service.RefreshAsync();
		Assert.Contains("broken install", service.LastError);
	}

	[Fact]
	public async Task AnUnexpectedFailureIsShownNotDropped()
	{
		var runner = new FakeRunner { Respond = a => throw new IOException("disk gone") };
		var service = Create(runner);
		var changed = 0;
		service.Changed += (_, _) => changed++;
		await service.RefreshAsync();
		Assert.Contains("disk gone", service.LastError);
		Assert.Empty(service.Services);
		Assert.Equal(1, changed);
	}

	[Fact]
	public async Task CallsNeverOverlap()
	{
		var running = 0;
		var maxRunning = 0;
		var runner = new FakeRunner {
			RespondAsync = async (a, _) => {
				var now = Interlocked.Increment(ref running);
				maxRunning = Math.Max(maxRunning, now);
				await Task.Delay(5);
				Interlocked.Decrement(ref running);
				return Answer(a);
			},
		};
		var service = Create(runner);
		await Task.WhenAll(service.RefreshAsync(), service.RefreshAsync(), service.RefreshAsync());
		Assert.Equal(1, maxRunning);
	}

	[Fact]
	public async Task SlowCallsTimeOut()
	{
		var runner = new FakeRunner { RespondAsync = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new CommandResult(0, "", ""); } };
		var service = Create(runner);
		service.Timeout = TimeSpan.FromMilliseconds(50);
		await service.RefreshAsync();
		Assert.Contains("did not finish", service.LastError);
	}

	[Fact]
	public async Task LogsNeedAProject()
	{
		var service = Create(new FakeRunner { Respond = Answer });
		await Assert.ThrowsAsync<GcloudException>(() => service.ReadLogsAsync("web", "us-central1", 10));
		await service.RefreshAsync();
		Assert.Equal("line1\nline2\n", await service.ReadLogsAsync("web", "us-central1", 10));
	}
}

/// <summary>
/// Runs the add-in's own code against a real gcloud, when OD_GCLOUD names one (use a scratch CLOUDSDK_CONFIG so the user's
/// configuration is untouched). It never signs in and never reads a credential, so it needs no Google account.
/// </summary>
public class RealGcloudTests
{
	[Fact]
	public async Task StatusIsReadFromARealGcloud()
	{
		var path = Environment.GetEnvironmentVariable(GcloudLocator.OverrideVariable);
		Assert.SkipWhen(string.IsNullOrEmpty(path) || !File.Exists(path), GcloudLocator.OverrideVariable + " does not name a gcloud.");
		var service = new GcloudService(new ProcessCommandRunner(GcloudCommands.IsSafeValue), GcloudLocator.Locate, GcloudLocator.DetectAdc);
		await service.RefreshAsync(TestContext.Current.CancellationToken);
		Assert.True(service.Status.Available, service.Status.Detail);
		Assert.Matches(@"^\d+\.\d+\.\d+$", service.Status.Version);
		if (service.Status.Account == null) {
			Assert.Null(service.LastError);
			Assert.Empty(service.Services);
		} else {
			// Signed in: the account came from the real `config list`/`auth list` output. The services list then either parses or
			// fails with gcloud's own message (for example, the Cloud Run API is not enabled in the project).
			Assert.Contains('@', service.Status.Account);
		}
	}
}

public class GcloudConfiguredPathTests
{
	[Fact]
	public async Task AChosenGcloudReplacesTheSearch()
	{
		var chosen = Path.GetTempFileName();
		try {
			var runner = new FakeRunner { Respond = _ => new CommandResult(1, "", "stop") };
			var service = new GcloudService(runner, () => "/auto/gcloud", () => new AdcState(false, false, "/adc.json")) { ConfiguredPath = chosen };
			await service.RefreshAsync(TestContext.Current.CancellationToken);
			Assert.Equal("stop", service.LastError);
			Assert.Single(runner.Calls);
		} finally { File.Delete(chosen); }
	}

	[Fact]
	public async Task AChosenGcloudThatIsMissingIsReportedNotReplaced()
	{
		var runner = new FakeRunner();
		var service = new GcloudService(runner, () => "/auto/gcloud", () => new AdcState(false, false, "/adc.json")) { ConfiguredPath = "/no/such/gcloud" };
		await service.RefreshAsync(TestContext.Current.CancellationToken);
		Assert.False(service.Status.Available);
		Assert.Contains("/no/such/gcloud", service.Status.Detail);
		Assert.Empty(runner.Calls);
	}

	[Fact]
	public void TheOptionsPageSaysWhatItFinds()
	{
		Assert.Equal("Found automatically: /x/gcloud", ToolPathHint.Describe("", "/x/gcloud"));
		Assert.Equal("Not found automatically.", ToolPathHint.Describe("", null));
		Assert.StartsWith("This file does not exist", ToolPathHint.Describe("/no/such", "/x/gcloud"));
	}
}

public class GcloudHelpLinkTests
{
	[Fact]
	public async Task TheMissingGcloudMessagePointsToTheManual()
	{
		Assert.Equal("https://opendevelop.net/manual/google-cloud", HelpLink.Url);
		var service = new GcloudService(new FakeRunner(), () => null, () => new AdcState(false, false, "/adc.json"));
		await service.RefreshAsync(TestContext.Current.CancellationToken);
		Assert.Contains(HelpLink.Url, service.Status.Detail);
	}
}
