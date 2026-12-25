using OpenDevelop.IntegrationTests;
using Xunit;

namespace Stride.OpenDevelop.AddIn.Tests;

[Collection(OpenDevelopInstalledAppCollection.Name)]
public sealed class StrideAddInDebuggingTests(OpenDevelopAppFixture app)
{
	const int AddinDevFlowPort = 9300;
	readonly string addinProjectPath = StrideAddInPaths.AddInProject;

	/// <summary>
	/// The Addin SDK's develop/run loop, exercised against the real Stride addin project: opening the ADDIN project (not the game) must produce a
	/// startable project, and starting it must bring up a second OpenDevelop that loads the addin.
	///
	/// This is the loop that makes an out-of-repo addin developable at all - without it the
	/// relocated addin would have no way to be run from the IDE that hosts it.
	///
	/// Runs under the real debugger and breaks inside the addin's own source. That is the strongest
	/// available evidence: the breakpoint is set before launch, in a module the debuggee has not
	/// loaded yet and which lives outside the debuggee's own directory, so hitting it proves the
	/// SDK-emitted start configuration launched the right host, the host loaded the addin from
	/// -addindir:, and the debugger rebound a pending breakpoint when that module arrived.
	/// </summary>
	[Fact]
	public async Task StrideAddInProject_IsStartable_AndDebuggingBreaksInsideTheAddIn()
	{
		var opened = await app.ReopenSolutionAsync(addinProjectPath);
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

		// ── Addin SDK: the start configuration it emits ──────────────────────────────────────
		// StartAction=Program is what makes IsStartable ignore OutputType, so an addin (a class
		// library) becomes startable at all; the rest is what the child instance is told to do.
		var props = await app.InvokeAsync("od.project.properties", "ICSharpCode.StrideGameStudio",
			"StartAction,StartProgram,StartArguments,OpenDevelopAddin,OpenDevelopAddinKind");
		Assert.True(props.GetProperty("success").GetBoolean(), props.ToString());
		var values = props.GetProperty("properties");
		Assert.Equal("true", values.GetProperty("OpenDevelopAddin").GetString());
		Assert.Equal("InProcess", values.GetProperty("OpenDevelopAddinKind").GetString());
		Assert.Equal("Program", values.GetProperty("StartAction").GetString());

		var startProgram = values.GetProperty("StartProgram").GetString();
		Assert.False(string.IsNullOrEmpty(startProgram), "The Addin SDK emitted no StartProgram, so F5 would do nothing.");
		Assert.True(File.Exists(startProgram), $"StartProgram does not exist: {startProgram}");

		var startArguments = values.GetProperty("StartArguments").GetString() ?? string.Empty;
		Assert.Contains("-addindir:", startArguments);
		// Instance isolation: the child must not write into the developer's own settings/layout,
		// and must use either the SDK's normal DevFlow-off setting or this suite's dedicated child port.
		Assert.Contains("-configdir:", startArguments);
		var expectedDevFlowArgument = Environment.GetEnvironmentVariable("OPENDEVELOP_ADDIN_TEST_DEVFLOW_PORT") is { Length: > 0 } port
			? "-devflow:" + port
			: "-devflow:" + AddinDevFlowPort;
		Assert.Contains(expectedDevFlowArgument, startArguments);
		var configDir = ExtractQuotedArgument(startArguments, "-configdir:");
		Assert.False(string.IsNullOrEmpty(configDir), "No -configdir: value: the child would share the developer's profile.");

		// ── Debug the second instance, breaking inside the addin ────────────────────────────
		// The addin's startup command runs once the child workbench is up, so the
		// breakpoint is reached without driving the child's UI (which would be impossible anyway:
		// it uses a dedicated DevFlow endpoint in the suite, avoiding a collision with the parent).
		var addinSource = Path.Combine(Path.GetDirectoryName(addinProjectPath)!,
			"RegisterStrideProjectTreeContributorCommand.cs");
		Assert.True(File.Exists(addinSource), $"Missing addin source {addinSource}");
		var breakpointLine = FindLine(addinSource, "ProjectTreeContributorRegistry.Register(");

		await app.InvokeAsync("od.open-file", addinSource);
		await app.InvokeAsync("od.debug.clear-breakpoints");
		var breakpoint = await app.InvokeAsync("od.debug.set-breakpoint", addinSource, breakpointLine);
		Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

		try
		{
			// A second full IDE start under a suspended-attach debug session is slow.
			var start = await app.InvokeAsync("od.debug.start", addinProjectPath, true, 180);
			Assert.True(start.GetProperty("stopped").GetBoolean(),
				"Debugging the addin project never stopped at the breakpoint: " + start);
			Assert.EndsWith("RegisterStrideProjectTreeContributorCommand.cs",
				(start.GetProperty("currentFile").GetString() ?? string.Empty).Replace('\\', '/'));
			Assert.Equal(breakpointLine, start.GetProperty("currentLine").GetInt32());

			// The frame really is the addin's autostart command, not a same-named file elsewhere.
			var stack = await app.InvokeAsync("od.debug.call-stack");
			Assert.Contains(stack.EnumerateArray(),
				f => (f.GetProperty("Name").GetString() ?? string.Empty).Contains("ExecuteCommandAsync"));

			// Instance isolation actually took effect on disk.
			Assert.True(Directory.Exists(configDir),
				$"The child did not use its isolated config directory {configDir}.");
		}
		finally
		{
			await app.InvokeAsync("od.debug.stop");
			await app.InvokeAsync("od.debug.clear-breakpoints");
		}
	}

	/// <summary>1-based line number of the first line containing <paramref name="marker"/>.</summary>
	static int FindLine(string file, string marker)
	{
		var lines = File.ReadAllLines(file);
		for (var i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"No line containing '{marker}' in {file}");
	}

	/// <summary>Value of a <c>-name:"value"</c> style start argument.</summary>
	static string ExtractQuotedArgument(string arguments, string name)
	{
		var index = arguments.IndexOf(name, StringComparison.Ordinal);
		if (index < 0)
			return string.Empty;
		var rest = arguments.Substring(index + name.Length);
		if (rest.StartsWith("\"", StringComparison.Ordinal))
		{
			var end = rest.IndexOf('"', 1);
			return end > 0 ? rest.Substring(1, end - 1) : string.Empty;
		}
		var space = rest.IndexOf(' ');
		return space > 0 ? rest.Substring(0, space) : rest;
	}
}
