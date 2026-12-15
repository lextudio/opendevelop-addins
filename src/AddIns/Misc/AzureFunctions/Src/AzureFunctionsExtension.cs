using System;
using System.Collections.Generic;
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

namespace ICSharpCode.AzureFunctions
{
	[Contribution]
	public sealed class AzureFunctionsExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AzureFunctions", new Version(1, 0), "OpenDevelop", "Azure Functions",
				"Creates Azure Functions projects and functions with the Azure Functions Core Tools, runs them locally in the integrated terminal, and starts the Azurite storage emulator."),
		};
	}

	/// <summary>Tools &gt; Azure Functions: shows the Azure Functions tool window.</summary>
	[Contribution]
	public sealed class ShowAzureFunctionsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Azure Functions...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<AzureFunctionsToolWindow>(activate: true, cancellationToken);
	}

	[Contribution]
	public sealed class AzureFunctionsToolWindow : ToolWindow
	{
		AzureFunctionsData? data;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Azure Functions") {
			Placement = ToolWindowPlacement.Bottom,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data?.Dispose();
			data = new AzureFunctionsData(Extensibility, FuncService.Default);
			_ = RefreshAsync(data);
			return Task.FromResult(new RemoteUserControl(data, AzureFunctionsXaml.Load("AzureFunctionsView.xaml")));
		}

		async Task RefreshAsync(AzureFunctionsData d)
		{
			try {
				await AzureFunctionsOptionsPage.ApplyAsync(Extensibility, d.Service, CancellationToken.None).ConfigureAwait(false);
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

	static class AzureFunctionsXaml
	{
		public static string Load(string name)
		{
			using var stream = typeof(AzureFunctionsXaml).Assembly.GetManifestResourceStream("ICSharpCode.AzureFunctions." + name)
				?? throw new InvalidOperationException("Not embedded: " + name);
			using var reader = new StreamReader(stream);
			return reader.ReadToEnd();
		}
	}

	/// <summary>The window's data context.</summary>
	public sealed class AzureFunctionsData : NotifyPropertyChangedObject, IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
		readonly object renderLock = new();
		string statusText = "", infoText = "", footer = "";
		bool infoVisible, footerIsError;

		internal AzureFunctionsData(OpenDevelopExtensibility extensibility, FuncService service)
		{
			this.extensibility = extensibility;
			Service = service;
			Refresh = Command(async () => {
				await AzureFunctionsOptionsPage.ApplyAsync(extensibility, Service, CancellationToken.None).ConfigureAwait(false);
				await Service.RefreshAsync().ConfigureAwait(false);
			}, () => true);
			NewProject = Command(NewProjectAsync, () => Service.Status.FuncAvailable);
			NewFunction = Command(NewFunctionAsync, () => Service.Status.FuncAvailable);
			Run = Command(RunAsync, () => Service.Status.FuncAvailable);
			StartAzurite = Command(StartAzuriteAsync, () => Service.Status.AzuritePath != null);
			UseEmulatorStorage = Command(UseEmulatorStorageAsync, () => true);
			Help = Command(() => { HelpLink.Open(); return Task.CompletedTask; }, () => true);
			Service.Changed += OnServiceChanged;
			Render();
		}

		internal FuncService Service { get; }

		public string StatusText { get => statusText; private set => SetProperty(ref statusText, value); }
		public bool InfoVisible { get => infoVisible; private set => SetProperty(ref infoVisible, value); }
		public string InfoText { get => infoText; private set => SetProperty(ref infoText, value); }
		public string Footer { get => footer; private set => SetProperty(ref footer, value); }
		public bool FooterIsError { get => footerIsError; private set => SetProperty(ref footerIsError, value); }

		public AsyncCommand Refresh { get; }
		public AsyncCommand NewProject { get; }
		public AsyncCommand NewFunction { get; }
		public AsyncCommand Run { get; }
		public AsyncCommand StartAzurite { get; }
		public AsyncCommand UseEmulatorStorage { get; }
		public AsyncCommand Help { get; }

		AsyncCommand Command(Func<Task> execute, Func<bool> canExecute)
		{
			var command = new AsyncCommand((_, _) => execute());
			command.Faulted += ex => ShowMessage(ex.Message, true);
			command.CanExecute = canExecute();
			commands.Add((command, canExecute));
			return command;
		}

		void ShowMessage(string message, bool error)
		{
			Footer = message;
			FooterIsError = error;
		}

		internal static string DescribeStatus(FuncStatus s)
		{
			static string Or(string? v) => string.IsNullOrEmpty(v) ? "not found" : v!;
			return $"func: {Or(s.FuncVersion ?? (s.FuncPath != null ? "found" : null))}   .NET SDK: {Or(s.DotnetVersion)}   Azurite: {(s.AzuritePath != null ? "found" : "not found")}";
		}

		void OnServiceChanged(object? sender, EventArgs e) => Render();

		void Render()
		{
			lock (renderLock) {
				var s = Service.Status;
				StatusText = DescribeStatus(s);
				InfoText = s.FuncAvailable ? "" : s.Detail;
				InfoVisible = !s.FuncAvailable && s.Detail != "Not loaded yet.";
				if (Service.LastError != null)
					ShowMessage(Service.LastError, true);
				else
					ShowMessage(s.FuncAvailable ? "Create a project, or open one and use Run." : "", false);
				foreach (var (command, canExecute) in commands)
					command.CanExecute = canExecute();
			}
		}

		async Task<string?> AskAsync(string prompt, string defaultText, string regex, string hint)
			=> await extensibility.Shell().ShowPromptAsync(prompt, new InputPromptOptions { DefaultText = defaultText, Validation = new InputValidation(regex, hint) }, CancellationToken.None).ConfigureAwait(false);

		async Task NewProjectAsync()
		{
			var shell = extensibility.Shell();
			var parent = await shell.ShowOpenFolderDialogAsync(new FolderDialogOptions { Title = "Folder to create the Functions project in" }, CancellationToken.None).ConfigureAwait(false);
			if (parent == null)
				return;
			var name = await AskAsync("Project name:", "FunctionApp", "[A-Za-z][A-Za-z0-9_.-]{0,63}", "Start with a letter; letters, digits, '_', '.' and '-'.").ConfigureAwait(false);
			if (name == null)
				return;
			var framework = await AskAsync("Target framework (" + string.Join(", ", FuncCommands.TargetFrameworks) + "):", FuncCommands.TargetFrameworks[0], string.Join("|", FuncCommands.TargetFrameworks.Select(System.Text.RegularExpressions.Regex.Escape)), "Pick one of the listed frameworks.").ConfigureAwait(false);
			if (framework == null)
				return;
			var template = await AskTemplateAsync().ConfigureAwait(false);
			if (template == null)
				return;
			var folder = Path.Combine(parent, name);
			if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()) {
				ShowMessage($"The folder {folder} is not empty.", true);
				return;
			}
			ShowMessage($"Creating {name}; func needs about a minute...", false);
			await Service.CreateProjectAsync(folder, framework, template, "Function1").ConfigureAwait(false);
			ShowMessage($"Created {folder}. Open its .csproj with File > Open > Solution, then use Run.", false);
			await shell.ExecuteCommandAsync(IdeCommand.OpenSolution, CancellationToken.None).ConfigureAwait(false);
		}

		async Task<string?> AskTemplateAsync() => await AskAsync("Trigger template (" + string.Join(", ", FuncCommands.Templates) + "):", FuncCommands.Templates[0],
			string.Join("|", FuncCommands.Templates.Select(System.Text.RegularExpressions.Regex.Escape)), "Pick one of the listed templates.").ConfigureAwait(false);

		/// <summary>The folder of the solution's Functions project: the one that holds a host.json (the first when several do).</summary>
		async Task<string> ActiveProjectFolderAsync()
		{
			var solution = await extensibility.Workspaces().GetSolutionAsync(CancellationToken.None).ConfigureAwait(false)
				?? throw new FuncException("Open a solution with a Functions project first.");
			return FunctionsProjectFolder(solution.Projects.Select(p => p.Path), File.Exists)
				?? throw new FuncException("No project of the solution has a host.json, so none is an Azure Functions project.");
		}

		internal static string? FunctionsProjectFolder(IEnumerable<string> projectPaths, Func<string, bool> fileExists)
			=> projectPaths.Select(p => Path.GetDirectoryName(p)!).FirstOrDefault(d => fileExists(Path.Combine(d, "host.json")));

		async Task NewFunctionAsync()
		{
			var folder = await ActiveProjectFolderAsync().ConfigureAwait(false);
			var template = await AskTemplateAsync().ConfigureAwait(false);
			if (template == null)
				return;
			var name = await AskAsync("Function name:", "Function2", FuncCommands.FunctionNameRegex, "Start with a letter; letters, digits and underscores.").ConfigureAwait(false);
			if (name == null)
				return;
			await Service.AddFunctionAsync(folder, template, name).ConfigureAwait(false);
			ShowMessage($"Added {name} to {Path.GetFileName(folder)}.", false);
		}

		async Task RunAsync()
		{
			var folder = await ActiveProjectFolderAsync().ConfigureAwait(false);
			var path = Service.Status.FuncPath ?? throw new FuncException(FuncService.NotFoundMessage);
			if (!await extensibility.Workspaces().IsTrustedForAsync(WorkspaceCapability.LaunchTerminal, CancellationToken.None).ConfigureAwait(false))
				throw new FuncException("Trust this folder before the IDE starts func in a terminal for it.");
			await extensibility.Shell().OpenTerminalAsync(new TerminalRequest(path, FuncCommands.Start(), folder, "func start", "func:start:" + folder), CancellationToken.None).ConfigureAwait(false);
		}

		async Task StartAzuriteAsync()
		{
			var path = Service.Status.AzuritePath ?? throw new FuncException("Azurite was not found. Install it with: npm install -g azurite (or set " + ToolLocator.AzuriteOverride + ").");
			var location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDevelop", "azurite");
			Directory.CreateDirectory(location);
			await extensibility.Shell().OpenTerminalAsync(new TerminalRequest(path, FuncCommands.AzuriteStart(location), location, "Azurite", "azurite"), CancellationToken.None).ConfigureAwait(false);
		}

		async Task UseEmulatorStorageAsync()
		{
			var file = Path.Combine(await ActiveProjectFolderAsync().ConfigureAwait(false), "local.settings.json");
			if (!File.Exists(file))
				throw new FuncException("local.settings.json was not found in the active project.");
			var updated = LocalSettings.WithEmulatorStorage(await File.ReadAllTextAsync(file).ConfigureAwait(false))
				?? throw new FuncException("local.settings.json is not in the expected shape; it was left unchanged.");
			await File.WriteAllTextAsync(file, updated).ConfigureAwait(false);
			ShowMessage($"{LocalSettings.StorageKey} now points at the Azurite emulator.", false);
		}

		public void Dispose() => Service.Changed -= OnServiceChanged;
	}
}
