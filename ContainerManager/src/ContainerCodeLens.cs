using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.ContainerManager
{
	/// <summary>Tells the editor where Dockerfiles and Compose files name images and services, for <see cref="ContainerCodeLensProvider"/>.</summary>
	[Contribution]
	public sealed class ContainerReferenceTaggerProvider : TextViewTaggerProvider
	{
		// OpenDevelop hands CodeLens providers a kind it does not know as Other, so the properties say what an element is.
		internal const string KindProperty = "containerElement", Image = "image", Service = "service";

		/// <summary>Files these patterns take but <see cref="ContainerFiles"/> does not know get no tags.</summary>
		internal static IReadOnlyList<DocumentFilter> Files => new[] {
			"Dockerfile", "Dockerfile.*", "*.dockerfile", "Containerfile", "Containerfile.*", "*.containerfile",
			"compose*.yml", "compose*.yaml", "docker-compose*.yml", "docker-compose*.yaml",
		}.Select(DocumentFilter.FromGlobPattern).ToArray();

		public override TextViewTaggerProviderConfiguration TextViewTaggerProviderConfiguration => new() { AppliesTo = Files };

		public override Task<IReadOnlyList<TextMarkerTag>> GetTagsAsync(TextViewTaggerTarget textView, CancellationToken cancellationToken)
		{
			var environment = ContainerFiles.IsCompose(textView.FilePath) ? ContainerFiles.DotEnv(Path.GetDirectoryName(textView.FilePath) ?? "") : null;
			return Task.FromResult<IReadOnlyList<TextMarkerTag>>(ContainerFiles.Find(textView.FilePath, textView.Text, environment)
				.Select(r => new TextMarkerTag(new TextRange(r.Start, r.Length), new CodeLensTag(CodeElementKind.KnownValues.Other) {
					Description = r.IsService ? r.Service! : r.Image!,
					UniqueIdentifier = (r.IsService ? "service:" : "image:") + r.Service + ":" + r.Image + "@" + r.Start.ToString(CultureInfo.InvariantCulture),
					Properties = Pack(r),
				})).ToArray());
		}

		internal static Dictionary<string, string> Pack(ContainerReference r) => new() {
			[KindProperty] = r.IsService ? Service : Image,
			["image"] = r.Image ?? "", ["name"] = r.ContainerName ?? "", ["names"] = r.ContainerNames ?? "",
			["ports"] = FormData.Join(r.Ports), ["environment"] = FormData.Join(r.Environment), ["volumes"] = FormData.Join(r.Volumes),
		};
	}

	/// <summary>
	/// On an image: whether it is pulled, its size and the containers that use it. On a Compose service: the state of its
	/// containers. A click opens a menu to pull, run, start, stop, and open a shell or the logs.
	/// </summary>
	[Contribution]
	public sealed class ContainerCodeLensProvider : ExtensionPart, ICodeLensProvider, ITextViewExtensionConfigurationProvider
	{
		static readonly TimeSpan fresh = TimeSpan.FromSeconds(5);
		static long refreshed;

		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("Containers and images") { Priority = 1 };

		public TextViewExtensionConfiguration TextViewExtensionConfiguration => new() { AppliesTo = ContainerReferenceTaggerProvider.Files };

		public Task<CodeLens?> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			if (!codeElementContext.Properties.TryGetValue(ContainerReferenceTaggerProvider.KindProperty, out string? kind))
				return Task.FromResult<CodeLens?>(null);
			bool isService = kind == ContainerReferenceTaggerProvider.Service;
			// The lists may be old, or never read when the Containers window is closed. The lens follows the refresh.
			long now = Environment.TickCount64, last = Interlocked.Read(ref refreshed);
			if ((last == 0 || now - last > fresh.TotalMilliseconds) && Interlocked.CompareExchange(ref refreshed, now, last) == last)
				_ = ContainerService.Default.RefreshAsync();
			return Task.FromResult<CodeLens?>(new ContainerCodeLens(new ContainerActions(Extensibility, ContainerService.Default), isService, codeElementContext.Properties));
		}
	}

	sealed class ContainerCodeLens : MenuCodeLens
	{
		readonly ContainerActions actions;
		readonly bool isService;
		readonly IReadOnlyDictionary<string, string> properties;
		string shown = "";

		public ContainerCodeLens(ContainerActions actions, bool isService, IReadOnlyDictionary<string, string> properties)
		{
			this.actions = actions;
			this.isService = isService;
			this.properties = properties;
			actions.Service.Changed += ServiceChanged;
		}

		ContainerService Service => actions.Service;
		string Property(string name) => properties.TryGetValue(name, out string? value) ? value : "";

		protected override void Dispose(bool disposing)
		{
			Service.Changed -= ServiceChanged;
			base.Dispose(disposing);
		}

		// The Containers window refreshes on every operation: only what this lens shows matters here.
		void ServiceChanged(object? sender, EventArgs e)
		{
			if (Snapshot() != shown)
				Invalidate();
		}

		string Snapshot() => Label() + "|" + string.Join("|", Containers().Select(c => c.Id + c.Status));

		public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			shown = Snapshot();
			return Task.FromResult(new CodeLensLabel { Text = Label(), Image = LabelIcon(), Tooltip = isService ? Property("name") : Property("image") });
		}

		string Label() => isService ? ContainerLensText.ForService(Service, Containers()) : ContainerLensText.ForImage(Service, Property("image"));

		string LabelIcon() => isService ? ContainerLensText.IconForService(Service, Containers()) : ContainerLensText.IconForImage(Service, Property("image"));

		IReadOnlyList<ContainerResource> Containers() => isService
			? ContainerLensText.ContainersNamed(Service, Property("names")) : ContainerLensText.ContainersOf(Service, Property("image"));

		public override Task<IReadOnlyList<DynamicMenuItem>> GetMenuItemsAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			var items = new List<DynamicMenuItem>();
			if (!Service.Available) {
				items.Add(Item("Open Container Manager", "Container", () => actions.ShowWindowAsync()));
				return Task.FromResult<IReadOnlyList<DynamicMenuItem>>(items);
			}
			if (!Service.ServiceRunning) {
				items.Add(Item("Start Container Service", "Run", () => actions.ExecuteAsync(r => r.StartSystemAsync())));
				return Task.FromResult<IReadOnlyList<DynamicMenuItem>>(items);
			}
			foreach (var container in Containers()) {
				bool running = container.Status == ContainerStatus.Running;
				string id = container.Id;
				items.Add(running
					? new DynamicMenuCommand("Stop " + id, (_, _) => actions.ExecuteAsync(r => r.StopAsync(id))) { DetailText = "running", Icon = "Icons.16x16.StopProcess" }
					: new DynamicMenuCommand("Start " + id, (_, _) => actions.ExecuteAsync(r => r.StartAsync(id))) { DetailText = ContainerLensText.StateText(container.Status), Icon = "Icons.16x16.Run" });
				if (running)
					items.Add(Item("Open Shell in " + id, "Console", () => actions.OpenTerminalAsync(id, logs: false)));
				items.Add(Item("Show Logs of " + id, "Log", () => actions.OpenTerminalAsync(id, logs: true)));
				items.Add(DynamicMenuItem.Separator);
			}
			string image = Property("image");
			if (image.Length > 0) {
				items.Add(Item("New Container...", "NewItem", () => actions.NewContainerAsync(image, Property("name"), Property("ports"), Property("environment"), Property("volumes"))));
				items.Add(Item(ContainerLensText.FindImage(Service, image) == null ? "Pull Image" : "Pull Image Again", "Download", () => actions.ExecuteAsync(r => r.PullImageAsync(ContainerFiles.Normalize(image)))));
			}
			string file = codeElementContext.Document.FilePath;
			if (ContainerFiles.IsDockerfile(file))
				items.Add(Item("Build Image...", "BuildSolution", () => actions.BuildImageAsync(Path.GetDirectoryName(file) ?? "", file)));
			items.Add(Item("Open Container Manager", "Container", () => actions.ShowWindowAsync()));
			return Task.FromResult<IReadOnlyList<DynamicMenuItem>>(items);
		}

		static DynamicMenuCommand Item(string text, string icon, Func<Task> action) => new(text, (_, _) => action()) { Icon = "Icons.16x16." + icon };
	}

	/// <summary>What the lenses say about a snapshot of the container service.</summary>
	public static class ContainerLensText
	{
		public static string ForImage(ContainerService service, string image)
		{
			if (Unavailable(service) is { } reason)
				return reason;
			var info = FindImage(service, image);
			var containers = ContainersOf(service, image);
			string text = info == null ? "not pulled" : info.SizeBytes is { } size ? "pulled, " + ContainersData.FormatSize(size) : "pulled";
			if (containers.Count > 0)
				text += $" | {containers.Count} container{(containers.Count == 1 ? "" : "s")}, {containers.Count(c => c.Status == ContainerStatus.Running)} running";
			return text;
		}

		public static string ForService(ContainerService service, IReadOnlyList<ContainerResource> containers)
		{
			if (Unavailable(service) is { } reason)
				return reason;
			if (containers.Count == 0)
				return "no container";
			if (containers.Count > 1)
				return $"{containers.Count(c => c.Status == ContainerStatus.Running)} of {containers.Count} running";
			var ports = containers[0].Status == ContainerStatus.Running ? containers[0].Ports : Array.Empty<PortMapping>();
			return StateText(containers[0].Status) + (ports.Count > 0 ? ", port " + string.Join(", ", ports.Select(p => p.HostPort).Distinct()) : "");
		}

		/// <summary>Green: pulled. Blue: to be downloaded.</summary>
		public static string IconForImage(ContainerService service, string image) =>
			UnavailableIcon(service) ?? (FindImage(service, image) == null ? "Icons.16x16.CloudDownload" : "Icons.16x16.StatusOK");

		/// <summary>Green: running. Red: stopped. Yellow: only some of them run. Otherwise there is none, or it has not run yet.</summary>
		public static string IconForService(ContainerService service, IReadOnlyList<ContainerResource> containers)
		{
			if (UnavailableIcon(service) is { } icon)
				return icon;
			int running = containers.Count(c => c.Status == ContainerStatus.Running);
			return running > 0 ? running == containers.Count ? "Icons.16x16.StatusRunning" : "Icons.16x16.StatusWarning"
				: containers.Any(c => c.Status is ContainerStatus.Stopped or ContainerStatus.Stopping) ? "Icons.16x16.StatusStopped" : "Icons.16x16.StatusNotStarted";
		}

		static string? UnavailableIcon(ContainerService service) => !service.Available ? "Icons.16x16.StatusError"
			: !service.ServiceRunning ? "Icons.16x16.StatusWarning" : null;

		static string? Unavailable(ContainerService service) => !service.Available ? "container tool not found"
			: !service.ServiceRunning ? "container service not running" : null;

		public static string StateText(ContainerStatus status) => status.ToString().ToLowerInvariant();

		public static ImageResource? FindImage(ContainerService service, string image)
		{
			string name = ContainerFiles.Normalize(image);
			return service.Images.FirstOrDefault(i => IsNamed(i.Reference, name));
		}

		/// <summary>Podman lists an image built here as "app:1" as "localhost/app:1".</summary>
		static bool IsNamed(string reference, string name) => ContainerFiles.Normalize(reference) == name
			|| reference.StartsWith(LocalPrefix, StringComparison.Ordinal) && ContainerFiles.Normalize(reference[LocalPrefix.Length..]) == name;
		const string LocalPrefix = "localhost/";

		public static IReadOnlyList<ContainerResource> ContainersOf(ContainerService service, string image)
		{
			string name = ContainerFiles.Normalize(image);
			return service.Containers.Where(c => IsNamed(c.Image, name)).ToArray();
		}

		public static IReadOnlyList<ContainerResource> ContainersNamed(ContainerService service, string pattern)
			=> pattern.Length == 0 ? Array.Empty<ContainerResource>() : service.Containers.Where(c => Regex.IsMatch(c.Id, pattern)).ToArray();
	}

	/// <summary>Container operations that need no Containers window: a failure is shown in a message box.</summary>
	sealed class ContainerActions(OpenDevelopExtensibility extensibility, ContainerService service)
	{
		public ContainerService Service => service;

		public Task ShowWindowAsync() => extensibility.Shell().ShowToolWindowAsync<ContainersToolWindow>(activate: true, CancellationToken.None);

		public async Task ExecuteAsync(Func<ContainerEngineClient, Task> operation)
		{
			if (!await service.ExecuteAsync(operation).ConfigureAwait(false))
				await extensibility.Shell().ShowPromptAsync(service.LastError ?? "The operation failed.", PromptOptions.OK, CancellationToken.None).ConfigureAwait(false);
		}

		public async Task OpenTerminalAsync(string id, bool logs)
		{
			var engine = service.Engine;
			var command = await engine.GetCommandLineAsync(new(logs ? CommandKind.Logs : CommandKind.Shell, id)).ConfigureAwait(false);
			await extensibility.Shell().OpenTerminalAsync(
				new TerminalRequest(command.Executable, command.Arguments, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
					(logs ? "logs " : "sh ") + id, "container:" + (logs ? "logs:" : "sh:") + engine.Engine.Id + ":" + id) { Environment = command.Environment },
				CancellationToken.None).ConfigureAwait(false);
		}

		public async Task<bool> ShowFormAsync(FormData form, string title)
		{
			var result = await extensibility.Shell().ShowDialogAsync(
				new RemoteUserControl(form, ContainerXaml.Load("FormView.xaml")), title, DialogOption.OKCancel, CancellationToken.None).ConfigureAwait(false);
			return result == DialogResult.OK;
		}

		/// <summary>The New Container form, filled in with what is known; null when it was cancelled.</summary>
		public async Task<ContainerSpecification?> AskNewContainerAsync(string image, string name = "", string ports = "", string environment = "", string volumes = "")
		{
			var form = new FormData(new[] {
				("Image", image), ("Name", name), ("Ports (8080:80, ...)", ports), ("Environment (K=V, ...)", environment),
				("Volumes (host:container, ...)", volumes), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""), ("Network", ""),
			}, v => service.Engine.PreviewAsync(ContainersData.ToSpecification(v)), hidden: ContainersData.HiddenRunFields(service.State));
			return await ShowFormAsync(form, "New Container").ConfigureAwait(false) ? ContainersData.ToSpecification(form.Values) : null;
		}

		public async Task NewContainerAsync(string image, string name, string ports, string environment, string volumes)
		{
			if (await AskNewContainerAsync(image, name, ports, environment, volumes).ConfigureAwait(false) is { } options)
				await ExecuteAsync(r => r.RunAsync(options)).ConfigureAwait(false);
		}

		/// <summary>The Build Image form; null when it was cancelled.</summary>
		public async Task<ImageBuild?> AskBuildAsync(string directory, string tag = "", string file = "")
		{
			var form = new FormData(new[] { ("Context directory", directory), ("Tag", tag), ("Containerfile (optional)", file) });
			if (!await ShowFormAsync(form, "Build Image").ConfigureAwait(false))
				return null;
			var v = form.Values;
			return new ImageBuild(v[0], v[1]) { File = v[2].Length > 0 ? v[2] : null };
		}

		public async Task BuildImageAsync(string directory, string file)
		{
			string tag = Regex.Replace(Path.GetFileName(directory).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
			if (await AskBuildAsync(directory, tag, file).ConfigureAwait(false) is { } options)
				await ExecuteAsync(r => r.BuildAsync(options)).ConfigureAwait(false);
		}
	}
}
