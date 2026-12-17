using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Views;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.AwsLambda
{
	[Contribution]
	public sealed class AwsLambdaExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AwsLambda", new Version(1, 0), "OpenDevelop", "AWS Lambda",
				"Shows the state of the AWS CLI, lists Lambda functions and their logs, and deploys a project to Lambda through the integrated terminal. Signing in is always done by the user with aws."),
		};
	}

	/// <summary>Tools &gt; AWS Lambda: shows the AWS Lambda tool window.</summary>
	[Contribution]
	public sealed class ShowAwsLambdaCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("AWS Lambda...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<AwsLambdaToolWindow>(activate: true, cancellationToken);
	}

	/// <summary>
	/// Deploys the active project to Lambda: checks the sign-in state and the workspace trust, shows the exact command, and runs it
	/// in the integrated terminal. The IDE never sees a credential and does not learn the exit code; the functions list shows the
	/// result after a refresh.
	/// </summary>
	[Contribution]
	public sealed class DeployToLambdaCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Deploy to Lambda...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu, CommandPlacement.KnownPlacements.SolutionExplorerProjectContextMenu],
			EnabledWhen = ActivationConstraint.SolutionState(SolutionState.Exists),
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			var workspaces = Extensibility.Workspaces();
			var service = AwsService.Default;

			var project = await workspaces.GetActiveProjectAsync(context, cancellationToken);
			if (project == null) {
				await shell.ShowPromptAsync("Select a project in the Solution Explorer first.", PromptOptions.InformationConfirm, cancellationToken);
				return;
			}
			await AwsLambdaOptionsPage.ApplyAsync(Extensibility, service, cancellationToken);
			await service.RefreshAsync(cancellationToken);
			var status = service.Status;
			var problem = AwsLambdaData.DescribeDeployProblem(status);
			if (problem != null) {
				await shell.ShowPromptAsync(problem, PromptOptions.WarningConfirm, cancellationToken);
				return;
			}
			if (!await workspaces.IsTrustedForAsync(WorkspaceCapability.LaunchTerminal, cancellationToken)) {
				await shell.ShowPromptAsync("Trust this folder before the IDE starts dotnet lambda in a terminal for it.", PromptOptions.WarningConfirm, cancellationToken);
				return;
			}

			var name = await shell.ShowPromptAsync("Lambda function name:", new InputPromptOptions {
				DefaultText = DeployPlanner.SuggestFunctionName(project.Name),
				Validation = new InputValidation(AwsCommands.FunctionNameRegex, "Use letters, digits, hyphens and underscores, at most 64 characters."),
			}, cancellationToken);
			if (name == null)
				return;
			var region = await shell.ShowPromptAsync("Region:", new InputPromptOptions {
				DefaultText = status.Region ?? "us-east-1",
				Validation = new InputValidation(AwsCommands.RegionRegex, "A region looks like us-east-1."),
			}, cancellationToken);
			if (region == null)
				return;
			var role = await shell.ShowPromptAsync("IAM role name for the function (a name, not an ARN; the role must exist):", new InputPromptOptions {
				Validation = new InputValidation(AwsCommands.RoleNameRegex, "Give the role's name, such as lambda-role."),
			}, cancellationToken);
			if (role == null)
				return;

			DeployPlan plan;
			try {
				plan = DeployPlanner.Create(DotnetLocator.Locate(), Path.GetDirectoryName(project.Path)!, project.TargetFrameworks, region, name, role);
			} catch (AwsException ex) {
				await shell.ShowPromptAsync(ex.Message, PromptOptions.ErrorConfirm, cancellationToken);
				return;
			}
			var message = $"Deploy {project.Name} to AWS account {status.Account} as {name} in {region}, with role {role}?\n\n{plan.CommandLine}"
				+ (plan.Warnings.Count > 0 ? "\n\n" + string.Join("\n", plan.Warnings) : "");
			if (!await shell.ShowPromptAsync(message, PromptOptions.OKCancel, cancellationToken))
				return;
			await shell.OpenTerminalAsync(new TerminalRequest(plan.Executable, plan.Arguments, plan.WorkingDirectory, "Deploy " + name, "aws:deploy:" + name), cancellationToken);
		}
	}

	/// <summary>The dotnet that runs <c>dotnet lambda</c>: the first one on PATH, else the plain name for the terminal to resolve.</summary>
	public static class DotnetLocator
	{
		public static string Locate()
		{
			var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
			foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				if (File.Exists(Path.Combine(dir, name)))
					return Path.Combine(dir, name);
			return "dotnet";
		}
	}

	/// <summary>The AWS Lambda window: the aws state, a sign-in button, the Lambda functions and their logs.</summary>
	[Contribution]
	public sealed class AwsLambdaToolWindow : ToolWindow
	{
		AwsLambdaData? data;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("AWS Lambda") {
			Placement = ToolWindowPlacement.Bottom,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data?.Dispose();
			data = new AwsLambdaData(Extensibility, AwsService.Default);
			_ = RefreshAsync(data);
			return Task.FromResult(new RemoteUserControl(data, AwsLambdaXaml.Load("AwsLambdaView.xaml")));
		}

		async Task RefreshAsync(AwsLambdaData d)
		{
			try {
				await AwsLambdaOptionsPage.ApplyAsync(Extensibility, d.Service, CancellationToken.None).ConfigureAwait(false);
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

	static class AwsLambdaXaml
	{
		public static string Load(string name)
		{
			using var stream = typeof(AwsLambdaXaml).Assembly.GetManifestResourceStream("ICSharpCode.AwsLambda." + name)
				?? throw new InvalidOperationException("Not embedded: " + name);
			using var reader = new StreamReader(stream);
			return reader.ReadToEnd();
		}
	}

	public sealed class AwsLambdaData : NotifyPropertyChangedObject, IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
		readonly object renderLock = new();
		OutputChannel? output;
		FunctionRow? selected;
		string statusText = "", infoText = "", details = "Select a function to see its details.", footer = "";
		bool infoVisible, footerIsError;

		internal AwsLambdaData(OpenDevelopExtensibility extensibility, AwsService service)
		{
			this.extensibility = extensibility;
			Service = service;
			Refresh = Command(async () => {
				await AwsLambdaOptionsPage.ApplyAsync(extensibility, Service, CancellationToken.None).ConfigureAwait(false);
				await Service.RefreshAsync().ConfigureAwait(false);
			}, () => true);
			SignIn = Command(OpenSignInAsync, () => Service.Status.Available);
			Logs = Command(ShowLogsAsync, () => selected != null && Service.Status.Region != null);
			CopyArn = Command(CopyArnAsync, () => !string.IsNullOrEmpty(selected?.Arn));
			Help = Command(() => { HelpLink.Open(); return Task.CompletedTask; }, () => true);
			Service.Changed += OnServiceChanged;
			Render();
		}

		internal AwsService Service { get; }

		public ObservableCollection<FunctionRow> Functions { get; } = new();

		public FunctionRow? SelectedFunction {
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
		public AsyncCommand Logs { get; }
		public AsyncCommand CopyArn { get; }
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
			Details = DescribeFunction(selected);
		}

		/// <summary>Why a deploy cannot start, or null when aws, an account and a region are all there.</summary>
		internal static string? DescribeDeployProblem(AwsStatus s)
		{
			if (!s.Available)
				return s.Detail;
			if (s.Account == null)
				return "aws has no signed-in identity. Click Sign In in the AWS Lambda window, or run: aws sso login";
			if (s.Region == null)
				return "aws has no default region. Run: aws configure set region us-east-1";
			return null;
		}

		internal static string DescribeStatus(AwsStatus s)
		{
			if (!s.Available)
				return "aws: not found";
			return $"aws {Or(s.Version)}   Account: {Or(s.Account)}   Region: {Or(s.Region)}   Identity: {Or(s.Arn)}";
		}

		internal static string DescribeFunction(FunctionRow? f) => f == null ? "Select a function to see its details." :
			$"{f.Name}\n\nRuntime: {Or(f.Runtime)}\nState: {Or(f.State)}\nMemory: {Or(f.Memory)}\nLast modified: {Or(f.LastModified)}\nARN: {Or(f.Arn)}";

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

				string? keep = selected?.Name;
				Functions.Clear();
				foreach (var f in Service.Functions)
					Functions.Add(new FunctionRow(f));
				SelectedFunction = Functions.FirstOrDefault(r => r.Name == keep);

				if (Service.LastError != null) {
					ShowError(Service.LastError);
				} else {
					Footer = s.Available ? $"{Service.Functions.Count} Lambda functions. Deploy with Tools > Deploy to Lambda." : "";
					FooterIsError = false;
				}
				SelectionChanged();
			}
		}

		Task OpenSignInAsync()
		{
			var path = Service.Status.ExecutablePath ?? throw new AwsException("The aws command was not found.");
			return extensibility.Shell().OpenTerminalAsync(
				new TerminalRequest(path, AwsCommands.SignIn(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "aws sso login", "aws:sso-login"),
				CancellationToken.None);
		}

		async Task ShowLogsAsync()
		{
			var row = selected ?? throw new AwsException("Select a function first.");
			var region = Service.Status.Region ?? throw new AwsException("aws has no default region.");
			var text = await Service.ReadLogsAsync(row.Name, region).ConfigureAwait(false);
			output ??= await extensibility.Views().Output.CreateOutputChannelAsync("AWS Lambda", CancellationToken.None).ConfigureAwait(false);
			await output.Writer.WriteLineAsync($"--- {row.Name} ({region}) ---").ConfigureAwait(false);
			await output.Writer.WriteLineAsync(string.IsNullOrWhiteSpace(text) ? "(no log entries in the last hour)" : text.TrimEnd()).ConfigureAwait(false);
			Footer = $"Logs of {row.Name} are in the Output window, channel AWS Lambda.";
			FooterIsError = false;
		}

		Task CopyArnAsync() => extensibility.Shell().SetClipboardTextAsync(selected?.Arn ?? "", CancellationToken.None);

		public void Dispose() => Service.Changed -= OnServiceChanged;
	}

	public sealed class FunctionRow : NotifyPropertyChangedObject
	{
		internal FunctionRow(LambdaFunction f)
		{
			Name = f.Name;
			Runtime = f.Runtime ?? "";
			Arn = f.Arn ?? "";
			LastModified = f.LastModified ?? "";
			State = f.State ?? "";
			Memory = f.MemorySize is { } m ? m + " MB" : "";
		}

		public string Name { get; }
		public string Runtime { get; }
		public string Arn { get; }
		public string LastModified { get; }
		public string State { get; }
		public string Memory { get; }
	}
}
