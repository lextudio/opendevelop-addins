using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Views;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.Aspire
{
	/// <summary>F5 and Ctrl+F5 on an AppHost: the IDE runs it and its .NET services, one of them under the debugger.</summary>
	[Contribution]
	public sealed class AspireLauncher : ProjectLauncher
	{
		public override ProjectLauncherConfiguration ProjectLauncherConfiguration => new("Aspire.Hosting.AppHost", "Aspire.AppHost.Sdk");

		public override async Task<bool> LaunchAsync(ProjectLaunchContext context, CancellationToken cancellationToken)
		{
			await AspireRun.StartAsync(Extensibility, context, cancellationToken).ConfigureAwait(false);
			await Extensibility.Shell().ShowToolWindowAsync<AspireToolWindow>(activate: false, cancellationToken).ConfigureAwait(false);
			return true;
		}
	}

	/// <summary>What deciding about the debugger needs to know of a project.</summary>
	public sealed record SolutionProject(string Path, bool IsRunnable, IReadOnlyList<string> References);

	/// <summary>Which program of an app the debugger gets: the IDE debugs one at a time.</summary>
	public sealed class DebugChoice
	{
		readonly IReadOnlyList<string> services;

		/// <summary>True when the AppHost itself is debugged.</summary>
		public bool DebugsAppHost { get; }

		DebugChoice(IReadOnlyList<string> services, bool debugsAppHost)
		{
			this.services = services;
			DebugsAppHost = debugsAppHost;
		}

		public static DebugChoice None { get; } = new(Array.Empty<string>(), false);

		/// <summary>
		/// The project chosen in the window; otherwise the projects with breakpoints; otherwise those that use a library with
		/// breakpoints; otherwise the AppHost when its breakpoints are the only ones. Of several, the one Aspire starts first is debugged.
		/// </summary>
		public static DebugChoice For(string appHost, string? chosen, IReadOnlyList<string> withBreakpoints, IReadOnlyList<SolutionProject> projects)
		{
			// One chosen in another solution does not count here.
			if (chosen != null && projects.Any(p => Same(p.Path, chosen)))
				return new(new[] { chosen }, false);
			var runnable = projects.Where(p => p.IsRunnable && !Same(p.Path, appHost)).ToArray();
			var direct = runnable.Where(p => withBreakpoints.Any(b => Same(b, p.Path))).Select(p => p.Path).ToArray();
			if (direct.Length > 0)
				return new(direct, false);
			var libraries = withBreakpoints.Where(b => !Same(b, appHost)).ToArray();
			var users = runnable.Where(p => libraries.Any(l => Uses(p, l, projects, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))).Select(p => p.Path).ToArray();
			return users.Length > 0 ? new(users, false) : new(Array.Empty<string>(), withBreakpoints.Any(b => Same(b, appHost)));
		}

		static bool Uses(SolutionProject project, string library, IReadOnlyList<SolutionProject> projects, HashSet<string> seen)
			=> seen.Add(project.Path) && project.References.Any(r => Same(r, library)
				|| projects.FirstOrDefault(p => Same(p.Path, r)) is { } next && Uses(next, library, projects, seen));

		public bool Includes(string projectPath) => services.Any(s => Same(s, projectPath));

		public bool IsNone => services.Count == 0 && !DebugsAppHost;

		internal static bool Same(string a, string b) => string.Equals(RealPath.Of(a), RealPath.Of(b), RealPath.Comparison);
	}

	/// <summary>
	/// An AppHost the IDE runs, with the endpoint through which Aspire has the IDE run its services. It ends with the AppHost; the IDE's
	/// Stop ends the AppHost and every service at once.
	/// </summary>
	public sealed class AspireRun : IServiceRunner
	{
		static readonly Regex LoginToken = new(@"(?<=[?&]t=)[^&\s]+", RegexOptions.CultureInvariant);

		/// <summary>The project the user chose for F5 in the Aspire window; null lets the breakpoints decide.</summary>
		public static string? ChosenProject { get; set; }

		/// <summary>An AppHost (its path) was started with F5 or Ctrl+F5.</summary>
		public static event Action<string>? Started;
		/// <summary>Something to tell in the window, such as which service is debugged.</summary>
		public static event Action<string>? Message;

		readonly OpenDevelopExtensibility extensibility;
		readonly IReadOnlyDictionary<string, string> sdk;
		readonly DebugChoice choice;
		readonly object sync = new();
		bool debugging;

		AspireRun(OpenDevelopExtensibility extensibility, IReadOnlyDictionary<string, string> sdk, DebugChoice choice)
		{
			this.extensibility = extensibility;
			this.sdk = sdk;
			this.choice = choice;
		}

		/// <summary>Starts the AppHost. Returns when its process runs.</summary>
		public static async Task StartAsync(OpenDevelopExtensibility extensibility, ProjectLaunchContext context, CancellationToken ct)
		{
			var sdk = await extensibility.Workspaces().GetDotNetSdkAsync(ct).ConfigureAwait(false);
			var solution = await extensibility.Workspaces().GetSolutionAsync(ct).ConfigureAwait(false);
			var choice = context.Debug
				? DebugChoice.For(context.ProjectPath, ChosenProject, context.ProjectsWithBreakpoints, solution?.Projects.Select(p => new SolutionProject(p.Path, p.IsRunnable, p.ProjectReferences)).ToArray() ?? Array.Empty<SolutionProject>())
				: DebugChoice.None;
			var run = new AspireRun(extensibility, SdkEnvironment.For(sdk?.DotNetPath, Environment.GetEnvironmentVariable("PATH")), choice);
			var output = await extensibility.Views().Output.CreateOutputChannelAsync("Aspire", ct).ConfigureAwait(false);
			var endpoint = new IdeEndpoint(run);
			try {
				var appHost = await extensibility.Workspaces().StartProjectSessionAsync(new ProjectSessionRequest(context.ProjectPath) {
					Debug = choice.DebugsAppHost,
					Environment = run.sdk.Concat(endpoint.Environment).ToDictionary(e => e.Key, e => e.Value),
				}, new Lines((line, _) => output.Writer.WriteLine(HideToken(line))), ct).ConfigureAwait(false);
				_ = EndAsync(appHost, endpoint, output);
			} catch {
				endpoint.Dispose();
				output.Dispose();
				throw;
			}
			Started?.Invoke(context.ProjectPath);
			Message?.Invoke(!context.Debug ? "Started without the debugger."
				: choice.DebugsAppHost ? "The debugger runs the AppHost; its services run without it."
				: choice.IsNone ? "No service has a breakpoint, so the debugger is not used. Set a breakpoint before F5, or attach to a running service."
				: "Waiting for the service to debug.");
		}

		/// <summary>The AppHost prints the dashboard's address with a login token, which does not belong in a log.</summary>
		public static string HideToken(string line) => LoginToken.Replace(line, "...");

		static async Task EndAsync(ProjectSession appHost, IdeEndpoint endpoint, OutputChannel output)
		{
			var exitCode = await appHost.Completion.ConfigureAwait(false);
			endpoint.Dispose();
			output.Writer.WriteLine("The AppHost has ended" + (exitCode is { } code ? $" with exit code {code}." : "."));
			output.Dispose();
		}

		async Task<Func<Task>> IServiceRunner.StartAsync(ServiceRequest request, IServiceEvents events, CancellationToken ct)
		{
			var solution = await extensibility.Workspaces().GetSolutionAsync(ct).ConfigureAwait(false);
			var project = solution?.Projects.FirstOrDefault(p => DebugChoice.Same(p.Path, request.ProjectPath))?.Path;
			if (project == null)
				return StartWithDotNet(request, events);
			bool debug;
			lock (sync) {
				debug = !debugging && choice.Includes(project);
				debugging |= debug;
			}
			var name = Path.GetFileNameWithoutExtension(project);
			ProjectSession session;
			try {
				session = await StartAsync(project, request, events, debug, ct).ConfigureAwait(false);
				if (debug)
					Message?.Invoke($"The debugger runs {name}.");
			} catch (Exception ex) when (debug && ex is not OperationCanceledException) {
				// Most likely it debugs something else already. The app matters more than the debugger.
				Message?.Invoke($"The debugger does not run {name}: {ex.Message}");
				lock (sync)
					debugging = debug = false;
				session = await StartAsync(project, request, events, false, ct).ConfigureAwait(false);
			}
			events.Started(session.ProcessId);
			_ = ReportEndAsync();
			return () => session.StopAsync(CancellationToken.None);

			async Task ReportEndAsync()
			{
				var exitCode = await session.Completion.ConfigureAwait(false);
				if (debug)
					lock (sync)
						debugging = false;
				events.Ended(exitCode);
			}
		}

		Task<ProjectSession> StartAsync(string project, ServiceRequest request, IServiceEvents events, bool debug, CancellationToken ct)
			=> extensibility.Workspaces().StartProjectSessionAsync(new ProjectSessionRequest(project) {
				Debug = debug,
				// Aspire names the profile it chose; without a name there is none to apply, not the IDE's selected one.
				UseLaunchProfile = request.UseLaunchProfile && request.LaunchProfile != null,
				LaunchProfile = request.LaunchProfile,
				Arguments = request.Arguments,
				Environment = request.Environment,
			}, new Lines(events.Output), ct);

		/// <summary>
		/// A project outside the solution, or a single C# file, which the IDE cannot start: <c>dotnet run</c> does. Aspire has built the
		/// project. Its variables include what the launch profile sets.
		/// </summary>
		Func<Task> StartWithDotNet(ServiceRequest request, IServiceEvents events)
		{
			var info = new ProcessStartInfo(sdk.TryGetValue("DOTNET_ROOT", out var root) ? Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet") : "dotnet") {
				WorkingDirectory = Path.GetDirectoryName(request.ProjectPath)!, UseShellExecute = false, CreateNoWindow = true,
				RedirectStandardOutput = true, RedirectStandardError = true,
			};
			foreach (var argument in DotNetRunArguments(request))
				info.ArgumentList.Add(argument);
			AspireProcess.RemoveHostVariables(info);
			foreach (var (name, value) in sdk.Concat(request.Environment))
				info.Environment[name] = value;
			var process = new Process { StartInfo = info };
			process.OutputDataReceived += (_, e) => { if (e.Data != null) events.Output(e.Data, false); };
			process.ErrorDataReceived += (_, e) => { if (e.Data != null) events.Output(e.Data, true); };
			try {
				process.Start();
			} catch (System.ComponentModel.Win32Exception ex) {
				throw new AspireException("Cannot start dotnet: " + ex.Message);
			}
			process.BeginOutputReadLine();
			process.BeginErrorReadLine();
			_ = ReportEndAsync();
			return () => {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				return Task.CompletedTask;
			};

			async Task ReportEndAsync()
			{
				await process.WaitForExitAsync().ConfigureAwait(false);
				events.Ended(process.ExitCode);
			}
		}

		public static IReadOnlyList<string> DotNetRunArguments(ServiceRequest request)
		{
			bool file = request.ProjectPath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
			var arguments = file ? new List<string> { "run", "--file", request.ProjectPath } : new List<string> { "run", "--project", request.ProjectPath, "--no-build" };
			if (request.Configuration != null)
				arguments.AddRange(new[] { "--configuration", request.Configuration });
			arguments.Add("--no-launch-profile");
			if (request.Arguments is { Count: > 0 })
				arguments.AddRange(request.Arguments.Prepend("--"));
			return arguments;
		}

		sealed class Lines(Action<string, bool> write) : IProgress<ProjectSessionOutput>
		{
			public void Report(ProjectSessionOutput value) => write(value.Line, value.IsError);
		}
	}
}
