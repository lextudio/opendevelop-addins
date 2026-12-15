using ICSharpCode.AwsLambda;
using ICSharpCode.CloudTools;
using Xunit;

namespace AwsLambda.Tests;

sealed class FakeRunner : ICommandRunner
{
	public List<string[]> Calls { get; } = new();
	public Func<string[], CommandResult> Respond { get; set; } = _ => new CommandResult(0, "", "");

	public Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
	{
		var args = arguments.ToArray();
		Calls.Add(args);
		return Task.FromResult(Respond(args));
	}
}

// The JSON samples are written from the documented shape of aws output, not captured from a real run.
public class AwsJsonTests
{
	[Fact]
	public void ParsesVersion() => Assert.Equal("2.17.0", AwsJson.ParseVersion("aws-cli/2.17.0 Python/3.12.3 Darwin/27.3.0 exe/arm64"));

	[Fact]
	public void ParsesIdentity()
	{
		var id = AwsJson.ParseIdentity("""{"UserId":"AIDA","Account":"123456789012","Arn":"arn:aws:iam::123456789012:user/me"}""");
		Assert.Equal("123456789012", id.Account);
		Assert.Equal("arn:aws:iam::123456789012:user/me", id.Arn);
	}

	[Theory]
	[InlineData("")]
	[InlineData("{}")]
	public void EmptyIdentityIsTolerated(string json) => Assert.Equal(new AwsIdentity(null, null), AwsJson.ParseIdentity(json));

	[Fact]
	public void ParsesFunctionsSortedAndTolerant()
	{
		var list = AwsJson.ParseFunctions("""{"Functions":[{"FunctionName":"zeta","Runtime":"dotnet10","MemorySize":512},{"functionname":"alpha","FunctionArn":"arn:x"},{"Runtime":"x"}]}""");
		Assert.Equal(new[] { "alpha", "zeta" }, list.Select(f => f.Name));
		Assert.Equal(512, list[1].MemorySize);
		Assert.Equal("arn:x", list[0].Arn);
	}

	[Fact]
	public void NotJsonIsAnError() => Assert.Throws<AwsException>(() => AwsJson.ParseFunctions("<html>"));
}

public class AwsCommandsTests
{
	[Fact]
	public void DeployBuildsTheCommand() =>
		Assert.Equal(new[] { "lambda", "deploy-function", "my-fn", "--region", "us-east-1", "--function-role", "lambda-role" }, AwsCommands.Deploy("my-fn", "us-east-1", "lambda-role"));

	[Theory]
	[InlineData("", "us-east-1", "r")]
	[InlineData("-x", "us-east-1", "r")]
	[InlineData("a b", "us-east-1", "r")]
	[InlineData("fn", "nowhere", "r")]
	[InlineData("fn", "us-east-1", "arn:aws:iam::1:role/x")]
	[InlineData("fn", "us-east-1", "-r")]
	[InlineData("fn", "us-east-1", "r;rm")]
	[InlineData("fn\n", "us-east-1", "r")]
	[InlineData("fn", "us-east-1\n", "r")]
	[InlineData("fn", "us-east-1", "r\n")]
	public void DeployRejectsBadOperands(string fn, string region, string role) =>
		Assert.Throws<AwsException>(() => AwsCommands.Deploy(fn, region, role));

	[Fact]
	public void LogsAndListValidate()
	{
		Assert.Throws<AwsException>(() => AwsCommands.ReadLogs("us-east-1", "-bad"));
		Assert.Throws<AwsException>(() => AwsCommands.ListFunctions("us east"));
		Assert.Equal("/aws/lambda/fn", AwsCommands.ReadLogs("us-east-1", "fn")[2]);
	}

	[Fact]
	public void NoCommandReadsACredential()
	{
		var all = new[] { AwsCommands.Version(), AwsCommands.Identity(), AwsCommands.Region(), AwsCommands.SignIn(), AwsCommands.ListFunctions("us-east-1"),
			AwsCommands.ReadLogs("us-east-1", "f"), AwsCommands.Deploy("f", "us-east-1", "r") };
		foreach (var args in all)
			Assert.DoesNotContain(args, a => a.Contains("secret", StringComparison.OrdinalIgnoreCase) || a.Contains("session-token", StringComparison.OrdinalIgnoreCase));
	}
}

public class DeployPlannerTests
{
	[Theory]
	[InlineData("My.App", "My-App")]
	[InlineData("..x..", "x")]
	[InlineData("", "function")]
	public void SuggestsAName(string project, string expected) => Assert.Equal(expected, DeployPlanner.SuggestFunctionName(project));

	[Fact]
	public void WarnsForAnUnlistedFramework()
	{
		var plan = DeployPlanner.Create("/usr/bin/dotnet", "/p", new[] { "net6.0" }, "us-east-1", "fn", "role");
		Assert.Contains(plan.Warnings, w => w.Contains("net6.0"));
		Assert.Equal("dotnet lambda deploy-function fn --region us-east-1 --function-role role", plan.CommandLine);
	}
}

public class AwsServiceTests
{
	static AwsService Create(FakeRunner runner, string? path = "/bin/aws") => new(runner, () => path);

	[Fact]
	public async Task NotFoundSaysHowToFixIt()
	{
		var s = Create(new FakeRunner(), null);
		await s.RefreshAsync();
		Assert.False(s.Status.Available);
		Assert.Contains("OD_AWS", s.Status.Detail);
	}

	[Fact]
	public async Task LoadsStatusAndFunctions()
	{
		var runner = new FakeRunner {
			Respond = a => a switch {
				["--version"] => new CommandResult(0, "aws-cli/2.17.0 Python/3", ""),
				["configure", ..] => new CommandResult(0, "eu-west-1\n", ""),
				["sts", ..] => new CommandResult(0, """{"Account":"1","Arn":"arn:a"}""", ""),
				["lambda", ..] => new CommandResult(0, """{"Functions":[{"FunctionName":"f"}]}""", ""),
				_ => new CommandResult(1, "", "unexpected"),
			},
		};
		var s = Create(runner);
		await s.RefreshAsync();
		Assert.Equal("eu-west-1", s.Status.Region);
		Assert.Equal("1", s.Status.Account);
		Assert.Single(s.Functions);
		Assert.Contains(runner.Calls, c => c.Contains("eu-west-1"));
	}

	[Fact]
	public async Task NotSignedInIsNotAnError()
	{
		var runner = new FakeRunner {
			Respond = a => a switch {
				["--version"] => new CommandResult(0, "aws-cli/2.17.0", ""),
				["configure", ..] => new CommandResult(0, "us-east-1", ""),
				_ => new CommandResult(255, "", "Unable to locate credentials."),
			},
		};
		var s = Create(runner);
		await s.RefreshAsync();
		Assert.True(s.Status.Available);
		Assert.Null(s.Status.Account);
		Assert.Null(s.LastError);
		Assert.Empty(s.Functions);
	}

	[Fact]
	public async Task AFailedListShowsAwsMessage()
	{
		var runner = new FakeRunner {
			Respond = a => a switch {
				["--version"] => new CommandResult(0, "aws-cli/2.17.0", ""),
				["configure", ..] => new CommandResult(0, "us-east-1", ""),
				["sts", ..] => new CommandResult(0, """{"Account":"1"}""", ""),
				_ => new CommandResult(254, "", "An error occurred (AccessDeniedException)"),
			},
		};
		var s = Create(runner);
		await s.RefreshAsync();
		Assert.Contains("AccessDenied", s.LastError);
	}

	[Fact]
	public async Task AChosenPathIsUsedAlone()
	{
		var s = new AwsService(new FakeRunner(), () => "/bin/aws") { ConfiguredPath = "/does/not/exist" };
		await s.RefreshAsync();
		Assert.False(s.Status.Available);
		Assert.Contains("/does/not/exist", s.Status.Detail);
	}
}

public class AwsLocatorTests
{
	[Fact]
	public void OverrideWinsAndIsNotReplaced()
	{
		Func<string, string?> env = n => n == "OD_AWS" ? "/x/aws" : null;
		Assert.Equal("/x/aws", AwsLocator.Locate(false, "/h", env, _ => true));
		Assert.Null(AwsLocator.Locate(false, "/h", env, _ => false));
	}

	[Fact]
	public void FindsOnPathThenKnownLocations()
	{
		Func<string, string?> env = n => n == "PATH" ? "/a:/b" : null;
		Assert.Equal("/b/aws", AwsLocator.Locate(false, "/h", env, p => p == "/b/aws"));
		Assert.Equal("/opt/homebrew/bin/aws", AwsLocator.Locate(false, "/h", env, p => p == "/opt/homebrew/bin/aws"));
	}
}
