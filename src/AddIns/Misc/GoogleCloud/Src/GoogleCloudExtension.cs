using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Views;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.GoogleCloud
{
	[Contribution]
	public sealed class GoogleCloudExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.GoogleCloud", new Version(1, 0), "OpenDevelop", "Google Cloud",
				"Shows the state of the Google Cloud CLI, lists Cloud Run services and logs, and deploys a project to Cloud Run through the integrated terminal. Signing in is always done by the user with gcloud."),
		};

		/// <summary>A <c>dotnet new</c> template: an ASP.NET Core minimal API that listens on the port Cloud Run provides.</summary>
		[Contribution]
		public static Templates CloudRunTemplates { get; } = new("ICSharpCode.GoogleCloud", "Templates");
	}

	/// <summary>Tools &gt; Google Cloud: shows the Google Cloud tool window.</summary>
	[Contribution]
	public sealed class ShowGoogleCloudCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Google Cloud...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<GoogleCloudToolWindow>(activate: true, cancellationToken);
	}

	/// <summary>
	/// Deploys the active project to Cloud Run: checks the sign-in state and the workspace trust, shows the
	/// exact gcloud command, and runs it in the integrated terminal, where the user answers gcloud's questions. The IDE never
	/// sees a credential and does not learn the exit code; the services list shows the result after a refresh.
	/// </summary>
	[Contribution]
	public sealed class DeployToCloudRunCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Deploy to Cloud Run...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu, CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			var workspaces = Extensibility.Workspaces();
			var service = GcloudService.Default;

			var project = await workspaces.GetActiveProjectAsync(context, cancellationToken);
			if (project == null) {
				await shell.ShowPromptAsync("Select a project in the Solution Explorer first.", PromptOptions.InformationConfirm, cancellationToken);
				return;
			}
			await GoogleCloudOptionsPage.ApplyAsync(Extensibility, service, cancellationToken);
			await service.RefreshAsync(cancellationToken);
			var status = service.Status;
			var problem = GoogleCloudData.DescribeDeployProblem(status);
			if (problem != null) {
				await shell.ShowPromptAsync(problem, PromptOptions.WarningConfirm, cancellationToken);
				return;
			}
			if (!await workspaces.IsTrustedForAsync(WorkspaceCapability.LaunchTerminal, cancellationToken)) {
				await shell.ShowPromptAsync("Trust this folder before the IDE starts gcloud in a terminal for it.", PromptOptions.WarningConfirm, cancellationToken);
				return;
			}

			var name = await shell.ShowPromptAsync("Cloud Run service name:", new InputPromptOptions {
				DefaultText = DeployPlanner.SuggestServiceName(project.Name),
				Validation = new InputValidation(GcloudCommands.ServiceNameRegex, "Use lowercase letters, digits and hyphens, start with a letter, at most 49 characters."),
			}, cancellationToken);
			if (name == null)
				return;
			var region = await shell.ShowPromptAsync("Region:", new InputPromptOptions {
				DefaultText = status.Region ?? "us-central1",
				Validation = new InputValidation("[a-z]+-[a-z]+[0-9]+", "A region looks like us-central1."),
			}, cancellationToken);
			if (region == null)
				return;

			DeployPlan plan;
			try {
				plan = DeployPlanner.Create(status.ExecutablePath!, Path.GetDirectoryName(project.Path)!, project.TargetFrameworks, status.Project!, region, name);
			} catch (GcloudException ex) {
				await shell.ShowPromptAsync(ex.Message, PromptOptions.ErrorConfirm, cancellationToken);
				return;
			}
			var message = $"Deploy {project.Name} to Cloud Run project {status.Project} as {name} in {region}?\n\n{plan.CommandLine}"
				+ (plan.Warnings.Count > 0 ? "\n\n" + string.Join("\n", plan.Warnings) : "");
			if (!await shell.ShowPromptAsync(message, PromptOptions.OKCancel, cancellationToken))
				return;

			// No local build first: the source is built by Cloud Build, and WorkspacesExtensibility.BuildAsync is not in the
			// OpenDevelop this add-in is built against yet (docs/design.md, section 5).
			await shell.OpenTerminalAsync(new TerminalRequest(plan.Executable, plan.Arguments, plan.WorkingDirectory, "Deploy " + name, "gcloud:deploy:" + name), cancellationToken);
		}
	}

	/// <summary>The Google Cloud window: the gcloud state, sign-in buttons, the Cloud Run services and their logs.</summary>
	[Contribution]
	public sealed class GoogleCloudToolWindow : ToolWindow
	{
		GoogleCloudData? data;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Google Cloud") {
			Placement = ToolWindowPlacement.Bottom,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data?.Dispose();
			data = new GoogleCloudData(Extensibility, GcloudService.Default);
			_ = RefreshAsync(data);
			return Task.FromResult(new RemoteUserControl(data, GoogleCloudXaml.Load("GoogleCloudView.xaml")));
		}

		async Task RefreshAsync(GoogleCloudData d)
		{
			try {
				await GoogleCloudOptionsPage.ApplyAsync(Extensibility, d.Service, CancellationToken.None).ConfigureAwait(false);
			} catch (Exception) {
				// Settings unreadable: refresh with the automatic search instead of showing nothing.
			}
			await d.Service.RefreshAsync().ConfigureAwait(false);
		}

		public override void Dispose()
		{
			data?.Dispose();
			data = null;
			base.Dispose();
		}
	}

	static class GoogleCloudXaml
	{
		public static string Load(string name)
		{
			using var stream = typeof(GoogleCloudXaml).Assembly.GetManifestResourceStream("ICSharpCode.GoogleCloud." + name)
				?? throw new InvalidOperationException("Not embedded: " + name);
			using var reader = new StreamReader(stream);
			return reader.ReadToEnd();
		}
	}

	/// <summary>The window's data context.</summary>
	public sealed class GoogleCloudData : NotifyPropertyChangedObject, IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
		readonly object renderLock = new();
		OutputChannel? output;
		ServiceRow? selected;
		string statusText = "", infoText = "", details = "Select a service to see its details.", footer = "";
		bool infoVisible, footerIsError;

		internal GoogleCloudData(OpenDevelopExtensibility extensibility, GcloudService service)
		{
			this.extensibility = extensibility;
			Service = service;
			Refresh = Command(async () => {
				await GoogleCloudOptionsPage.ApplyAsync(extensibility, Service, CancellationToken.None).ConfigureAwait(false);
				await Service.RefreshAsync().ConfigureAwait(false);
			}, () => true);
			SignIn = Command(() => OpenTerminalAsync(GcloudCommands.SignIn(), "gcloud auth login"), () => Service.Status.Available);
			SignInApplicationDefault = Command(() => OpenTerminalAsync(GcloudCommands.SignInApplicationDefault(), "gcloud ADC login"), () => Service.Status.Available);
			Logs = Command(ShowLogsAsync, () => selected != null && Service.Status.Project != null);
			CopyUrl = Command(CopyUrlAsync, () => !string.IsNullOrEmpty(selected?.Url));
			Help = Command(() => { HelpLink.Open(); return Task.CompletedTask; }, () => true);
			Service.Changed += OnServiceChanged;
			Render();
		}

		internal GcloudService Service { get; }

		public ObservableCollection<ServiceRow> Services { get; } = new();

		public ServiceRow? SelectedService {
			get => selected;
			set { if (SetProperty(ref selected, value)) SelectionChanged(); }
		}

		public string StatusText { get => statusText; private set => SetProperty(ref statusText, value); }
		public bool InfoVisible { get => infoVisible; private set => SetProperty(ref infoVisible, value); }
		public string InfoText { get => infoText; private set => SetProperty(ref infoText, value); }
		public string Details { get => details; private set => SetProperty(ref details, value); }
		public string Footer { get => footer; private set => SetProperty(ref footer, value); }
		public bool FooterIsError { get => footerIsError; private set => SetProperty(ref footerIsError, value); }

		public AsyncCommand Refresh { get; }
		public AsyncCommand SignIn { get; }
		public AsyncCommand SignInApplicationDefault { get; }
		public AsyncCommand Logs { get; }
		public AsyncCommand CopyUrl { get; }
		public AsyncCommand Help { get; }

		AsyncCommand Command(Func<Task> execute, Func<bool> canExecute)
		{
			var command = new AsyncCommand((_, _) => execute());
			command.Faulted += ex => ShowError(ex.Message);
			command.CanExecute = canExecute();
			commands.Add((command, canExecute));
			return command;
		}

		void UpdateCommands()
		{
			foreach (var (command, canExecute) in commands)
				command.CanExecute = canExecute();
		}

		void ShowError(string message)
		{
			Footer = message;
			FooterIsError = true;
		}

		void SelectionChanged()
		{
			UpdateCommands();
			Details = DescribeService(selected);
		}

		/// <summary>Why a deploy cannot start, or null when gcloud, an account and a project are all there.</summary>
		internal static string? DescribeDeployProblem(GcloudStatus s)
		{
			if (!s.Available)
				return s.Detail;
			if (s.Account == null)
				return "gcloud has no signed-in account. Click Sign In in the Google Cloud window, or run: gcloud auth login";
			if (s.Project == null)
				return "gcloud has no project. Run: gcloud config set project PROJECT_ID";
			return null;
		}

		internal static string DescribeStatus(GcloudStatus s)
		{
			if (!s.Available)
				return "gcloud: not found";
			string Or(string? v) => string.IsNullOrEmpty(v) ? "-" : v!;
			var adc = s.Adc == null ? "-" : s.Adc.FilePresent ? "present" : s.Adc.EnvironmentVariableSet ? "GOOGLE_APPLICATION_CREDENTIALS is set" : "missing";
			return $"gcloud {Or(s.Version)}   Account: {Or(s.Account)}   Project: {Or(s.Project)}   Region: {Or(s.Region)}   Application Default Credentials: {adc}";
		}

		internal static string DescribeService(ServiceRow? s) => s == null ? "Select a service to see its details." :
			$"{s.Name}\n\nRegion: {Or(s.Region)}\nURL: {Or(s.Url)}\nReady: {Or(s.Ready)}\nLatest revision: {Or(s.Revision)}";

		static string Or(string? value) => string.IsNullOrEmpty(value) ? "-" : value!;

		void OnServiceChanged(object? sender, EventArgs e) => Render();

		void Render()
		{
			lock (renderLock) {
				var s = Service.Status;
				StatusText = DescribeStatus(s);
				var problem = DescribeDeployProblem(s);
				InfoText = problem ?? "";
				InfoVisible = problem != null && s.Detail != "Not loaded yet.";

				string? keep = selected?.Name, keepRegion = selected?.Region;
				Services.Clear();
				foreach (var c in Service.Services)
					Services.Add(new ServiceRow(c));
				SelectedService = Services.FirstOrDefault(r => r.Name == keep && r.Region == keepRegion);

				if (Service.LastError != null) {
					ShowError(Service.LastError);
				} else {
					Footer = s.Available ? $"{Service.Services.Count} Cloud Run services. Deploy with Tools > Deploy to Cloud Run." : "";
					FooterIsError = false;
				}
				SelectionChanged();
			}
		}

		Task OpenTerminalAsync(string[] arguments, string title)
		{
			var path = Service.Status.ExecutablePath ?? throw new GcloudException("The gcloud command was not found.");
			return extensibility.Shell().OpenTerminalAsync(
				new TerminalRequest(path, arguments, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), title, "gcloud:" + title),
				CancellationToken.None);
		}

		async Task ShowLogsAsync()
		{
			var row = selected ?? throw new GcloudException("Select a service first.");
			var text = await Service.ReadLogsAsync(row.Name, row.Region, 100).ConfigureAwait(false);
			output ??= await extensibility.Views().Output.CreateOutputChannelAsync("Google Cloud", CancellationToken.None).ConfigureAwait(false);
			await output.Writer.WriteLineAsync($"--- {row.Name} ({row.Region}) ---").ConfigureAwait(false);
			await output.Writer.WriteLineAsync(string.IsNullOrWhiteSpace(text) ? "(no log entries)" : text.TrimEnd()).ConfigureAwait(false);
			Footer = $"Logs of {row.Name} are in the Output window, channel Google Cloud.";
			FooterIsError = false;
		}

		Task CopyUrlAsync() => extensibility.Shell().SetClipboardTextAsync(selected?.Url ?? "", CancellationToken.None);

		public void Dispose() => Service.Changed -= OnServiceChanged;
	}

	public sealed class ServiceRow : NotifyPropertyChangedObject
	{
		internal ServiceRow(CloudRunService s)
		{
			Name = s.Name;
			Region = s.Region;
			Url = s.Url ?? "";
			Ready = s.Ready switch { true => "Yes", false => "No", null => "" };
			Revision = s.LatestRevision ?? "";
		}

		public string Name { get; }
		public string Region { get; }
		public string Url { get; }
		public string Ready { get; }
		public string Revision { get; }
	}
}
