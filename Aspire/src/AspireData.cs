using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.Aspire
{
	/// <summary>The window's data context: the solution's AppHost, whether it runs, and its resources.</summary>
	public sealed class AspireData : NotifyPropertyChangedObject, ISolutionEventsListener, IDisposable
	{
		const string HelpUrl = "https://opendevelop.net/manual/aspire";

		readonly OpenDevelopExtensibility extensibility;
		readonly AspireActions actions;
		readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
		readonly object renderLock = new();
		readonly SemaphoreSlim watchGate = new(1, 1);
		readonly CancellationTokenSource closed = new();
		CancellationTokenSource? watch;
		Task following = Task.CompletedTask;
		IDisposable? subscription;
		string? appHost;
		ResourceRow? selectedResource;
		string statusText = "", infoText = "", footer = "";
		bool infoVisible, footerIsError;

		internal AspireData(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
			actions = new AspireActions(extensibility);
			Refresh = Command(RefreshAsync, () => true);
			NewApp = Command(async () => { Done(await actions.NewAppAsync(m => ShowMessage(m, false), closed.Token).ConfigureAwait(false)); await RefreshAsync().ConfigureAwait(false); }, () => Found);
			AddSupport = Command(async () => { Done(await actions.AddSupportAsync(null, m => ShowMessage(m, false), closed.Token).ConfigureAwait(false)); await RefreshAsync().ConfigureAwait(false); }, () => Found);
			AddIntegration = Command(AddIntegrationAsync, () => Found && appHost != null);
			Run = Command(RunAsync, () => Found && appHost != null && Service.Running == null);
			Stop = Command(() => Service.StopAsync(RequireAppHost(), closed.Token), () => Service.Running != null);
			Dashboard = Command(OpenDashboardAsync, () => Service.Running != null);
			Check = Command(CheckAsync, () => Found);
			Help = Command(() => Open(HelpUrl), () => true);
			StartResource = OnResource("start");
			StopResource = OnResource("stop");
			RestartResource = OnResource("restart");
			RebuildResource = OnResource("rebuild");
			Logs = Command(LogsAsync, () => selectedResource != null);
			OpenUrl = Command(() => Open(Selected().Resource.Urls[0]), () => selectedResource is { Resource.Urls.Count: > 0 });
			Attach = Command(AttachAsync, () => selectedResource is { Resource.CanAttach: true });
			DebugOnF5 = Command(ChooseForF5Async, () => selectedResource is { Resource.ProjectPath: not null });
			Service.Changed += OnServiceChanged;
			AspireRun.Started += OnRunStarted;
			AspireRun.Message += OnRunMessage;
			Render();
		}

		AspireService Service => actions.Service;
		bool Found => Service.Version != null;

		public string StatusText { get => statusText; private set => SetProperty(ref statusText, value); }
		public bool InfoVisible { get => infoVisible; private set => SetProperty(ref infoVisible, value); }
		public string InfoText { get => infoText; private set => SetProperty(ref infoText, value); }
		public string Footer { get => footer; private set => SetProperty(ref footer, value); }
		public bool FooterIsError { get => footerIsError; private set => SetProperty(ref footerIsError, value); }
		public ObservableList<ResourceRow> Resources { get; } = new();
		public ResourceRow? SelectedResource {
			get => selectedResource;
			set { if (SetProperty(ref selectedResource, value)) UpdateCommands(); }
		}

		public AsyncCommand Refresh { get; }
		public AsyncCommand NewApp { get; }
		public AsyncCommand AddSupport { get; }
		public AsyncCommand AddIntegration { get; }
		public AsyncCommand Run { get; }
		public AsyncCommand Stop { get; }
		public AsyncCommand Dashboard { get; }
		public AsyncCommand Check { get; }
		public AsyncCommand Help { get; }
		public AsyncCommand StartResource { get; }
		public AsyncCommand StopResource { get; }
		public AsyncCommand RestartResource { get; }
		public AsyncCommand RebuildResource { get; }
		public AsyncCommand Logs { get; }
		public AsyncCommand OpenUrl { get; }
		public AsyncCommand Attach { get; }
		public AsyncCommand DebugOnF5 { get; }

		AsyncCommand Command(Func<Task> execute, Func<bool> canExecute)
		{
			var command = new AsyncCommand((_, _) => execute());
			command.Faulted += ex => { if (ex is not OperationCanceledException) ShowMessage(ex.Message, true); };
			command.CanExecute = canExecute();
			commands.Add((command, canExecute));
			return command;
		}

		AsyncCommand OnResource(string action) => Command(async () => {
			var row = Selected();
			ShowMessage($"{char.ToUpperInvariant(action[0])}{action[1..]} {row.Name}...", false);
			await Service.OnResourceAsync(RequireAppHost(), row.Resource.Name, action, closed.Token).ConfigureAwait(false);
			ShowMessage("", false);
		}, () => selectedResource?.Resource.Has(action) == true);

		ResourceRow Selected() => selectedResource ?? throw new AspireException("Select a resource first.");
		string RequireAppHost() => appHost ?? throw new AspireException("The solution has no AppHost project.");

		void Done(string? message) => ShowMessage(message ?? "", false);

		void ShowMessage(string message, bool error)
		{
			Footer = message;
			FooterIsError = error;
		}

		void UpdateCommands()
		{
			foreach (var (command, canExecute) in commands)
				command.CanExecute = canExecute();
		}

		void OnServiceChanged(object? sender, EventArgs e) => Render();

		void Render()
		{
			lock (renderLock) {
				var resources = Service.Resources;
				foreach (var row in Resources.ToArray()) {
					if (resources.FirstOrDefault(r => r.Name == row.Resource.Name) is { } current)
						row.Update(current);
					else
						Resources.Remove(row);
				}
				for (int i = 0; i < resources.Count; i++)
					if (!Resources.Any(row => row.Resource.Name == resources[i].Name))
						Resources.Insert(Math.Min(i, Resources.Count), new ResourceRow(resources[i]));
				if (selectedResource != null && !Resources.Contains(selectedResource))
					SelectedResource = null;
				StatusText = $"Aspire CLI: {Service.Version ?? "not found"}   AppHost: {(appHost == null ? "none in this solution" : Path.GetFileNameWithoutExtension(appHost))}"
					+ (appHost == null ? "" : Service.Running != null ? "   Running" : "   Not running")
					+ (AspireRun.ChosenProject is { } chosen ? "   F5 debugs: " + Path.GetFileNameWithoutExtension(chosen) : "");
				UpdateCommands();
			}
		}

		/// <summary>Reads the CLI and the solution for the first time, and follows the solution from then on.</summary>
		internal async Task StartAsync()
		{
			try {
				var events = await extensibility.Workspaces().SubscribeAsync(this, closed.Token).ConfigureAwait(false);
				subscription = events;
				if (closed.IsCancellationRequested)
					events.Dispose();
				await RefreshAsync().ConfigureAwait(false);
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				ShowMessage(ex.Message, true);
			}
		}

		async Task RefreshAsync()
		{
			var ct = closed.Token;
			await actions.ConfigureAsync(ct).ConfigureAwait(false);
			try {
				await Service.ReadVersionAsync(ct).ConfigureAwait(false);
				InfoVisible = false;
			} catch (AspireException ex) {
				InfoText = ex.Message;
				InfoVisible = true;
			}
			await UpdateAppHostAsync(ct).ConfigureAwait(false);
		}

		Task ISolutionEventsListener.OpenedAsync(SolutionEventArgs e, CancellationToken ct) => OnSolutionChangedAsync(ct);
		Task ISolutionEventsListener.ClosedAsync(SolutionEventArgs e, CancellationToken ct) => OnSolutionChangedAsync(ct);
		Task ISolutionEventsListener.ProjectAddedAsync(SolutionEventArgs e, CancellationToken ct) => OnSolutionChangedAsync(ct);
		Task ISolutionEventsListener.ProjectRemovedAsync(SolutionEventArgs e, CancellationToken ct) => OnSolutionChangedAsync(ct);
		Task ISolutionEventsListener.ProjectChangedAsync(SolutionEventArgs e, CancellationToken ct) => OnSolutionChangedAsync(ct);
		Task ISolutionEventsListener.StartupProjectsChangedAsync(SolutionEventArgs e, CancellationToken ct) => OnSolutionChangedAsync(ct);

		async Task OnSolutionChangedAsync(CancellationToken ct)
		{
			try {
				await UpdateAppHostAsync(ct).ConfigureAwait(false);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				ShowMessage(ex.Message, true);
			}
		}

		/// <summary>Finds the solution's AppHost. When it is another one than before, its resources replace the old one's.</summary>
		async Task UpdateAppHostAsync(CancellationToken ct)
		{
			var found = AspireActions.ChooseAppHost(await extensibility.Workspaces().GetSolutionAsync(ct).ConfigureAwait(false), AppHostProject.IsAppHostFile);
			await watchGate.WaitAsync(ct).ConfigureAwait(false);
			bool changed;
			try {
				changed = found != appHost;
				if (changed) {
					await EndWatchAsync().ConfigureAwait(false);
					appHost = found;
				}
			} finally {
				watchGate.Release();
			}
			Render();
			if (found != null && Found && Service.Running == null)
				await TryWatchAsync(found, ct).ConfigureAwait(false);
		}

		/// <summary>Stops following and waits for it: the old follower clears the resources as it ends, which must not hit the next one's.</summary>
		async Task EndWatchAsync()
		{
			watch?.Cancel();
			await following.ConfigureAwait(false);
		}

		/// <summary>Follows the AppHost's resources if it runs. True when it does.</summary>
		async Task<bool> TryWatchAsync(string path, CancellationToken ct)
		{
			if (await Service.FindRunningAsync(path, ct).ConfigureAwait(false) is not { } host)
				return false;
			await watchGate.WaitAsync(ct).ConfigureAwait(false);
			try {
				if (path != appHost || Service.Running != null)
					return true;
				await EndWatchAsync().ConfigureAwait(false);
				watch?.Dispose();
				watch = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
				following = FollowAsync(host, path, watch.Token);
				return true;
			} finally {
				watchGate.Release();
			}
		}

		/// <summary>Never throws: what goes wrong is shown.</summary>
		async Task FollowAsync(RunningAppHost host, string path, CancellationToken ct)
		{
			try {
				await Service.FollowAsync(host, path, ct).ConfigureAwait(false);
				ShowMessage("The AppHost has stopped.", false);
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				ShowMessage(ex.Message, true);
			}
		}

		async Task RunAsync()
		{
			var path = RequireAppHost();
			var ct = closed.Token;
			await actions.ConfigureAsync(ct).ConfigureAwait(false);
			await actions.RequireTrustAsync(ct).ConfigureAwait(false);
			await OpenTerminalAsync(AspireCommands.Run(path), path, "aspire run", "aspire:run:" + path).ConfigureAwait(false);
			ShowMessage("Building and starting the AppHost; the Terminal shows the progress.", false);
			if (await WaitForStartAsync(path, ct).ConfigureAwait(false))
				ShowMessage("", false);
			else if (path == appHost)
				ShowMessage("The AppHost has not started yet; see the Terminal, then use Refresh.", false);
		}

		async Task<bool> WaitForStartAsync(string path, CancellationToken ct)
		{
			for (var waiting = Stopwatch.StartNew(); waiting.Elapsed < TimeSpan.FromMinutes(3) && path == appHost; await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false))
				if (await TryWatchAsync(path, ct).ConfigureAwait(false))
					return true;
			return false;
		}

		void OnRunMessage(string message) => ShowMessage(message, false);

		/// <summary>F5 started an AppHost: show its resources. Never throws.</summary>
		async void OnRunStarted(string path)
		{
			try {
				if (appHost is { } shown && DebugChoice.Same(shown, path) && Found)
					await WaitForStartAsync(shown, closed.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) {
			} catch (Exception ex) {
				ShowMessage(ex.Message, true);
			}
		}

		/// <summary>Makes the selected project the one F5 debugs, or takes that back.</summary>
		Task ChooseForF5Async()
		{
			var project = Selected().Resource.ProjectPath!;
			bool undo = AspireRun.ChosenProject is { } chosen && DebugChoice.Same(chosen, project);
			AspireRun.ChosenProject = undo ? null : project;
			Render();
			ShowMessage(undo ? "F5 debugs the projects that have breakpoints." : $"The next F5 debugs only {Path.GetFileNameWithoutExtension(project)}, with or without breakpoints.", false);
			return Task.CompletedTask;
		}

		async Task AddIntegrationAsync()
		{
			var path = appHost ?? throw new AspireException("The solution has no AppHost project.");
			await actions.ConfigureAsync(closed.Token).ConfigureAwait(false);
			await actions.RequireTrustAsync(closed.Token).ConfigureAwait(false);
			await OpenTerminalAsync(AspireCommands.AddIntegration(path), path, "aspire add", "aspire:add:" + path).ConfigureAwait(false);
			ShowMessage("Choose the integration in the Terminal, then use it in the AppHost's source.", false);
		}

		Task OpenTerminalAsync(string[] arguments, string path, string title, string key)
			=> extensibility.Shell().OpenTerminalAsync(new TerminalRequest(Service.RequirePath(), arguments, Path.GetDirectoryName(path)!, title, key) { Environment = Service.Environment }, closed.Token);

		async Task OpenDashboardAsync()
		{
			// The running AppHost may have reported no address while it was starting, so ask again.
			var host = await Service.FindRunningAsync(RequireAppHost(), closed.Token).ConfigureAwait(false);
			await Open(host?.DashboardUrl ?? throw new AspireException("The dashboard is not ready yet.")).ConfigureAwait(false);
		}

		/// <summary>Opens the browser. The address is not repeated in an error: the dashboard's carries a login token.</summary>
		static Task Open(string url)
		{
			if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
				throw new AspireException("This endpoint is not a web address.");
			try {
				Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) {
				throw new AspireException("Could not open the browser: " + ex.Message);
			}
			return Task.CompletedTask;
		}

		Task LogsAsync()
		{
			var resource = Selected().Resource;
			var path = RequireAppHost();
			return OpenTerminalAsync(AspireCommands.Logs(path, resource.Name), path, "logs " + resource.DisplayName, "aspire:logs:" + resource.Name);
		}

		async Task AttachAsync()
		{
			var row = Selected();
			await extensibility.Shell().AttachDebuggerAsync(row.Resource.ProcessId!.Value, closed.Token).ConfigureAwait(false);
			ShowMessage($"The debugger is attached to {row.Name}.", false);
		}

		async Task CheckAsync()
		{
			ShowMessage("Checking the environment...", false);
			var problems = await Service.DoctorAsync(closed.Token).ConfigureAwait(false);
			ShowMessage("", false);
			await extensibility.Shell().ShowPromptAsync(problems.Count == 0 ? "The environment is ready for Aspire." : string.Join("\n\n", problems), PromptOptions.OK, closed.Token).ConfigureAwait(false);
		}

		public void Dispose()
		{
			Service.Changed -= OnServiceChanged;
			AspireRun.Started -= OnRunStarted;
			AspireRun.Message -= OnRunMessage;
			closed.Cancel();
			subscription?.Dispose();
		}
	}

	/// <summary>One line of the resource list.</summary>
	public sealed class ResourceRow : NotifyPropertyChangedObject
	{
		string state = "", health = "", endpoints = "";

		internal ResourceRow(AspireResource resource)
		{
			Resource = resource;
			Update(resource);
		}

		internal AspireResource Resource { get; private set; }
		public string Name => Resource.DisplayName;
		public string Type => Resource.Type;
		public string State { get => state; private set => SetProperty(ref state, value); }
		public string Health { get => health; private set => SetProperty(ref health, value); }
		public string Endpoints { get => endpoints; private set => SetProperty(ref endpoints, value); }

		internal void Update(AspireResource resource)
		{
			Resource = resource;
			State = resource.ExitCode is { } code && !resource.IsRunning ? $"{resource.State} ({code})" : resource.State;
			Health = resource.IsRunning ? resource.Health : "";
			Endpoints = string.Join(", ", resource.Urls);
		}
	}
}
