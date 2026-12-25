using System.Diagnostics;
using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility.Shell;
using Xunit;

namespace ContainerManager.Tests;

public sealed class ContainerAttachTests : IDisposable
{
	readonly string adapter = Directory.CreateTempSubdirectory("od-adapter-").FullName;

	public ContainerAttachTests()
	{
		Directory.CreateDirectory(Path.Combine(adapter, "runtimes"));
		File.WriteAllText(Path.Combine(adapter, "SharpDbg.Cli.dll"), "12345");
		File.WriteAllText(Path.Combine(adapter, "runtimes", "libdbgshim.so"), "123");
	}

	public void Dispose() => Directory.Delete(adapter, true);

	const string One = "arch=aarch64\nhost=/usr/bin/dotnet\nruntime=Microsoft.NETCore.App 10.0.16\nprocess=1 1654 yes dotnet\u001f/app/Shop.dll\u001f--x\u001f\n";

	sealed class FakeShell(string folder) : DebuggerShell(null)
	{
		public DotNetDebugAttach? Attached;
		public string? Architecture, Question, Answer;
		public override Task<DotNetDebugAdapter> PrepareAsync(string architecture, CancellationToken ct) { Architecture = architecture; return Task.FromResult(new DotNetDebugAdapter(folder, "abc")); }
		public override Task AttachAsync(DotNetDebugAttach attach, CancellationToken ct) { Attached = attach; return Task.CompletedTask; }
		public override Task<string?> AskAsync(string message, InputPromptOptions options, CancellationToken ct) { Question = message; return Task.FromResult(Answer); }
	}

	(ContainerDebugging Debugging, FakeShell Shell, FakeRunner Runner) Create(string programs, bool adapterThere = false)
	{
		var runner = new FakeRunner();
		string? there = adapterThere ? "/opt/opendevelop/debugger-abc-old" : null;
		runner.Respond = args => {
			if (args[0] == "copy")
				there = args[2].Split(':')[1];
			return new CommandResult(0, args.Contains(ContainerPrograms.Script) ? programs : args.Contains(ContainerDebugging.FindAdapterScript) ? there + "\n" : "", "");
		};
		var shell = new FakeShell(adapter);
		return (new ContainerDebugging(shell, new ContainerEngineClient(new AppleContainerRuntime(() => "/usr/local/bin/container", runner))), shell, runner);
	}

	static CancellationToken Token => TestContext.Current.CancellationToken;

	[Fact]
	public async Task TheAdapterIsCopied_AndRunsAsTheProgramsUser()
	{
		var (debugging, shell, runner) = Create(One);
		Assert.True(await debugging.AttachAsync("web", _ => { }, Token));

		var copy = Assert.Single(runner.Calls, c => c[0] == "copy");
		Assert.Equal(adapter, copy[1]);
		Assert.Matches("^web:/opt/opendevelop/debugger-abc-[0-9a-f]{6}$", copy[2]);
		Assert.Equal(new[] { "5", "SharpDbg.Cli.dll", "3", "runtimes/libdbgshim.so" }, runner.Calls.First(c => c.Contains(ContainerDebugging.FindAdapterScript))[^4..]);
		Assert.Equal("arm64", shell.Architecture);
		Assert.Equal(("Shop in web", "/usr/local/bin/container", copy[2][4..], 1, "/usr/bin/dotnet"),
			(shell.Attached!.Name, shell.Attached.Executable, shell.Attached.AdapterFolder, shell.Attached.ProcessId, shell.Attached.DotNetHost));
		Assert.Equal(new[] { "exec", "-i", "-u", "1654", "web" }, shell.Attached.Arguments);
	}

	[Fact]
	public async Task AnAdapterThatIsThere_IsNotCopiedAgain()
	{
		var (debugging, shell, runner) = Create(One, adapterThere: true);
		Assert.True(await debugging.AttachAsync("web", _ => { }, Token));
		Assert.DoesNotContain(runner.Calls, c => c[0] == "copy");
		Assert.Equal("/opt/opendevelop/debugger-abc-old", shell.Attached!.AdapterFolder);
	}

	[Theory]
	[InlineData("25", 25)]
	[InlineData(null, 0)]
	public async Task AmongSeveralPrograms_TheUserChooses(string? answer, int attached)
	{
		var (debugging, shell, _) = Create(One + "process=25 0 yes /srv/Worker\u001f\n");
		shell.Answer = answer;
		Assert.Equal(answer != null, await debugging.AttachAsync("web", _ => { }, Token));
		Assert.Contains("1: dotnet /app/Shop.dll --x", shell.Question);
		Assert.Contains("25: /srv/Worker", shell.Question);
		Assert.Equal(attached, shell.Attached?.ProcessId ?? 0);
	}

	[Theory]
	[InlineData("arch=aarch64\n", "No .NET program runs in web")]
	[InlineData("arch=aarch64\nhost=/usr/bin/dotnet\nruntime=Microsoft.NETCore.App 10.0.1\nprocess=1 0 no dotnet\u001f/app/App.dll\u001f", "DOTNET_EnableDiagnostics")]
	[InlineData("arch=aarch64\nhost=/usr/bin/dotnet\nruntime=Microsoft.NETCore.App 8.0.4\nruntime=Microsoft.AspNetCore.App 10.0.1\nprocess=1 0 yes dotnet\u001f/app/App.dll\u001f", "it has 8.0.4")]
	[InlineData("arch=aarch64\nprocess=1 0 yes /app/App\u001f", "runs on .NET 10 or later")]
	[InlineData("arch=riscv64\nhost=dotnet\nruntime=Microsoft.NETCore.App 10.0.1\nprocess=1 0 yes /app/App\u001f", "riscv64")]
	[InlineData("arch=aarch64\nprocess=9 0 no dotnet\u001f/opt/opendevelop/debugger-abc-1/SharpDbg.Cli.dll\u001f--interpreter=vscode\u001f", "No .NET program")]
	public async Task AContainerThatCannotBeDebugged_SaysWhy(string programs, string reason)
	{
		var (debugging, shell, runner) = Create(programs);
		Assert.Contains(reason, (await Assert.ThrowsAsync<ContainerOperationException>(() => debugging.AttachAsync("web", _ => { }, Token))).Message);
		Assert.Null(shell.Attached);
		Assert.DoesNotContain(runner.Calls, c => c[0] == "copy");
	}

	[Fact]
	public async Task AnImageWithoutAShell_SaysSo()
	{
		var (debugging, _, runner) = Create("");
		runner.Respond = _ => new CommandResult(1, "", "failed to find target executable sh");
		string message = (await Assert.ThrowsAsync<ContainerOperationException>(() => debugging.AttachAsync("web", _ => { }, Token))).Message;
		Assert.Contains("needs a shell", message);
		Assert.Contains("failed to find target executable sh", message);
	}

	[Fact]
	public async Task ARuntimeThatCannotCopy_IsRefusedFirst()
	{
		var runner = new FakeRunner();
		var debugging = new ContainerDebugging(new FakeShell(adapter), new ContainerEngineClient(new WslcRuntime(() => "wslc.exe", runner)));
		Assert.Contains("WSL containers", (await Assert.ThrowsAsync<ContainerOperationException>(() => debugging.AttachAsync("web", _ => { }, Token))).Message);
		Assert.DoesNotContain(runner.Calls, c => c.Contains("exec"));
	}

	[Fact]
	public void TheAdapterIsFound_OnlyWhereEveryFileIsWhole()
	{
		Assert.SkipWhen(OperatingSystem.IsWindows(), "The script is for a Linux container.");
		string root = Directory.CreateTempSubdirectory("od-find-").FullName, whole = Path.Combine(root, "debugger-abc-2");
		try {
			foreach (var (folder, text) in new[] { (Path.Combine(root, "debugger-abc-1"), "12"), (whole, "123") }) {
				Directory.CreateDirectory(folder);
				File.WriteAllText(Path.Combine(folder, "a.dll"), text);
			}
			string Find(params string[] files)
			{
				var start = new ProcessStartInfo("/bin/sh") { RedirectStandardOutput = true };
				foreach (string argument in new[] { "-c", ContainerDebugging.FindAdapterScript, "sh", Path.Combine(root, "debugger-abc") }.Concat(files))
					start.ArgumentList.Add(argument);
				using var process = Process.Start(start)!;
				string output = process.StandardOutput.ReadToEnd().Trim();
				process.WaitForExit();
				Assert.Equal(0, process.ExitCode);
				return output;
			}
			Assert.Equal(whole, Find("3", "a.dll"));
			Assert.Equal("", Find("3", "a.dll", "1", "missing.dll"));
		} finally {
			Directory.Delete(root, true);
		}
	}
}
