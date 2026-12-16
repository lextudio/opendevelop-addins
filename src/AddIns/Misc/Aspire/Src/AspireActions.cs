using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.Aspire
{
	/// <summary>What the menus and the window share: creating an app, and adding Aspire to the open solution.</summary>
	public sealed class AspireActions
	{
		readonly OpenDevelopExtensibility extensibility;

		public AspireActions(OpenDevelopExtensibility extensibility)
		{
			this.extensibility = extensibility;
			Service = new AspireService(new AspireProcess(), AspireLocator.Locate);
		}

		public AspireService Service { get; }

		/// <summary>Reads the options and the chosen .NET SDK; every action starts with it, so a change there takes effect.</summary>
		public async Task ConfigureAsync(CancellationToken ct)
		{
			Service.ConfiguredPath = await extensibility.Settings().ReadEffectiveValueAsync(AspireOptionsPage.PathSetting, ct).ConfigureAwait(false);
			var sdk = await extensibility.Workspaces().GetDotNetSdkAsync(ct).ConfigureAwait(false);
			Service.Environment = SdkEnvironment.For(sdk?.DotNetPath, Environment.GetEnvironmentVariable("PATH"));
		}

		/// <summary>Runs a menu command's action and shows its failure in a message.</summary>
		public static async Task ReportAsync(OpenDevelopExtensibility extensibility, Func<Task> action, CancellationToken ct)
		{
			try {
				await action().ConfigureAwait(false);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				await extensibility.Shell().ShowPromptAsync(ex.Message, PromptOptions.ErrorConfirm, ct).ConfigureAwait(false);
			}
		}

		public async Task RequireTrustAsync(CancellationToken ct)
		{
			if (!await extensibility.Workspaces().IsTrustedForAsync(WorkspaceCapability.LaunchTerminal, ct).ConfigureAwait(false))
				throw new AspireException("Trust this folder before the IDE runs the Aspire CLI for it.");
		}

		async Task<bool> ShowFormAsync(NotifyPropertyChangedObject model, string view, string title, CancellationToken ct)
			=> await extensibility.Shell().ShowDialogAsync(new RemoteUserControl(model, AspireXaml.Load(view)), title, DialogOption.OKCancel, ct).ConfigureAwait(false) == DialogResult.OK;

		/// <summary>The starter solution in a new folder, opened when it is ready. Null when the user cancelled.</summary>
		public async Task<string?> NewAppAsync(Action<string>? progress, CancellationToken ct)
		{
			await ConfigureAsync(ct).ConfigureAwait(false);
			Service.RequirePath();
			var form = new NewAppForm(extensibility, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
			if (!await ShowFormAsync(form, "NewAppView.xaml", "New Aspire App", ct).ConfigureAwait(false))
				return null;
			var parent = form.Folder.Trim();
			var name = form.AppName.Trim();
			if (NewAppRequest.Validate(parent, name) is { } problem)
				throw new AspireException(problem);
			var folder = Path.Combine(parent, name);
			progress?.Invoke($"Creating {name}; the first time also downloads the templates...");
			using (await StartProgressAsync("Creating " + name, ct).ConfigureAwait(false))
				await Service.CreateAppAsync(name, folder, form.UseRedis, ct).ConfigureAwait(false);
			var solution = Directory.EnumerateFiles(folder).FirstOrDefault(f => Path.GetExtension(f).ToLowerInvariant() is ".sln" or ".slnx")
				?? throw new AspireException("aspire new finished but made no solution in " + folder + ".");
			if (!await extensibility.Workspaces().OpenSolutionAsync(solution, ct).ConfigureAwait(false))
				return $"Created {folder}.";
			await SetStartupAsync(ct).ConfigureAwait(false);
			return $"Created {folder}.";
		}

		Task<ProgressReporter> StartProgressAsync(string title, CancellationToken ct) => extensibility.Shell().StartProgressReportingAsync(title, ct);

		async Task SetStartupAsync(CancellationToken ct)
		{
			var solution = await extensibility.Workspaces().GetSolutionAsync(ct).ConfigureAwait(false);
			if (solution?.Projects.FirstOrDefault(p => AppHostProject.IsAppHostFile(p.Path)) is { } appHost)
				await extensibility.Workspaces().UpdateAsync(batch => batch.SetStartupProjects(appHost.Path), ct).ConfigureAwait(false);
		}

		/// <summary>The AppHost of the solution: the startup project when it is one, else the first; null when there is none.</summary>
		public static string? ChooseAppHost(SolutionSnapshot? solution, Func<string, bool> isAppHost)
		{
			if (solution == null)
				return null;
			return solution.StartupProjects.FirstOrDefault(isAppHost) ?? solution.Projects.Select(p => p.Path).FirstOrDefault(isAppHost);
		}

		/// <summary>The projects the form offers: those that run, are not tests or AppHosts, and are not in the AppHost yet.</summary>
		public static IReadOnlyList<ProjectSnapshot> Candidates(SolutionSnapshot solution, string? appHostSource, Func<string, bool> isAppHost)
			=> solution.Projects.Where(p => p.IsLoaded && p.IsRunnable && !p.Capabilities.Contains("TestContainer") && !isAppHost(p.Path)
				&& (appHostSource == null || !AppHostWiring.Mentions(appHostSource, p.Path))).ToArray();

		/// <summary>
		/// Adds projects to the solution's AppHost, creating it first when there is none. <paramref name="projectPath"/> is the project
		/// the command was used on and is the only one checked; null checks all. Null when the user cancelled.
		/// </summary>
		public async Task<string?> AddSupportAsync(string? projectPath, Action<string>? progress, CancellationToken ct)
		{
			await ConfigureAsync(ct).ConfigureAwait(false);
			var workspaces = extensibility.Workspaces();
			var solution = await workspaces.GetSolutionAsync(ct).ConfigureAwait(false) ?? throw new AspireException("Open a solution first.");
			await RequireTrustAsync(ct).ConfigureAwait(false);
			var appHost = ChooseAppHost(solution, AppHostProject.IsAppHostFile);
			var program = appHost == null ? null : AppHostProject.FindProgram(appHost)
				?? throw new AspireException($"{Path.GetFileName(appHost)} has no source file that creates a DistributedApplication builder.");
			if (program != null)
				await SaveIfOpenAsync(program, ct).ConfigureAwait(false);
			var candidates = Candidates(solution, program == null ? null : await File.ReadAllTextAsync(program, ct).ConfigureAwait(false), AppHostProject.IsAppHostFile);
			if (projectPath != null && !candidates.Any(p => p.Path == projectPath))
				throw new AspireException(program == null ? "This project does not run, so an AppHost cannot start it." : $"This project is already in {Path.GetFileName(program)}.");
			if (candidates.Count == 0)
				throw new AspireException(program == null ? "The solution has no project that runs." : "Every project that runs is already in the AppHost.");
			if (appHost == null)
				Service.RequirePath();

			var form = new AddSupportForm(candidates.Select(p => new ProjectChoice(p.Name, p.Path, projectPath == null || p.Path == projectPath)),
				appHost == null ? "A new AppHost project is added to the solution and becomes the startup project. Your projects are not changed."
					: $"The projects are added to {Path.GetFileName(appHost)}. Your projects are not changed.");
			if (!await ShowFormAsync(form, "AddSupportView.xaml", "Add Aspire Support", ct).ConfigureAwait(false))
				return null;
			var chosen = form.Projects.Where(p => p.IsChosen).Select(p => p.Path).ToArray();
			if (chosen.Length == 0)
				throw new AspireException("No project was chosen; nothing was changed.");

			var created = appHost == null;
			if (appHost == null) {
				progress?.Invoke("Creating the AppHost; the first time also downloads the templates...");
				using (await StartProgressAsync("Creating the Aspire AppHost", ct).ConfigureAwait(false))
					appHost = await Service.CreateAppHostAsync(Path.GetDirectoryName(solution.Path)!, ct).ConfigureAwait(false);
				program = AppHostProject.FindProgram(appHost) ?? throw new AspireException("The new AppHost has no source file that creates a DistributedApplication builder.");
			}
			var usePaths = AppHostProject.UsesProjectPaths(await File.ReadAllTextAsync(appHost, ct).ConfigureAwait(false));
			await WriteProgramAsync(program!, chosen, solution.Name, usePaths, ct).ConfigureAwait(false);
			if (created) {
				await workspaces.UpdateAsync(batch => batch.AddProject(appHost, null), ct).ConfigureAwait(false);
				await workspaces.UpdateAsync(batch => batch.SetStartupProjects(appHost), ct).ConfigureAwait(false);
			}
			if (!usePaths)
				await workspaces.UpdateAsync(batch => {
					foreach (var path in chosen)
						batch.AddProjectReference(appHost, path);
				}, ct).ConfigureAwait(false);
			await extensibility.Documents().OpenDocumentAsync(program!, ct).ConfigureAwait(false);
			return $"Added {chosen.Length} project{(chosen.Length == 1 ? "" : "s")} to {Path.GetFileName(appHost)}. Use WithReference in {Path.GetFileName(program)} to connect them.";
		}

		async Task SaveIfOpenAsync(string path, CancellationToken ct)
		{
			if (await extensibility.Documents().GetOpenDocumentAsync(path, ct).ConfigureAwait(false) != null)
				await extensibility.Documents().SaveDocumentAsync(path, ct).ConfigureAwait(false);
		}

		async Task WriteProgramAsync(string program, IReadOnlyList<string> projects, string solutionName, bool usePaths, CancellationToken ct)
		{
			await SaveIfOpenAsync(program, ct).ConfigureAwait(false);
			var bytes = await File.ReadAllBytesAsync(program, ct).ConfigureAwait(false);
			var hasBom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
			var source = Encoding.UTF8.GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
			var changed = AppHostWiring.AddProjects(source, program, projects, solutionName, usePaths);
			if (changed == source)
				return;
			await File.WriteAllTextAsync(program, changed, new UTF8Encoding(hasBom), ct).ConfigureAwait(false);
			if (await extensibility.Documents().GetOpenDocumentAsync(program, ct).ConfigureAwait(false) != null)
				await extensibility.Documents().ReloadDocumentAsync(program, ct).ConfigureAwait(false);
		}
	}

	public sealed class ProjectChoice : NotifyPropertyChangedObject
	{
		bool isChosen;
		public ProjectChoice(string name, string path, bool isChosen) { Name = name; Path = path; this.isChosen = isChosen; }
		public string Name { get; }
		public string Path { get; }
		public bool IsChosen { get => isChosen; set => SetProperty(ref isChosen, value); }
	}

	public sealed class AddSupportForm : NotifyPropertyChangedObject
	{
		public AddSupportForm(IEnumerable<ProjectChoice> projects, string note) { Projects = new ObservableList<ProjectChoice>(); Projects.AddRange(projects); Note = note; }
		public ObservableList<ProjectChoice> Projects { get; }
		public string Note { get; }
	}

	public sealed class NewAppForm : NotifyPropertyChangedObject
	{
		string folder, appName = "AspireApp";
		bool useRedis;

		internal NewAppForm(OpenDevelopExtensibility extensibility, string folder)
		{
			this.folder = folder;
			Browse = new AsyncCommand(async (_, ct) => {
				if (await extensibility.Shell().ShowOpenFolderDialogAsync(new FolderDialogOptions { Title = "Folder to create the app in" }, ct).ConfigureAwait(false) is { } chosen)
					Folder = chosen;
			}) { CanExecute = true };
		}

		public AsyncCommand Browse { get; }
		public string Folder { get => folder; set => SetProperty(ref folder, value ?? ""); }
		public string AppName { get => appName; set => SetProperty(ref appName, value ?? ""); }
		public bool UseRedis { get => useRedis; set => SetProperty(ref useRedis, value); }
	}
}
