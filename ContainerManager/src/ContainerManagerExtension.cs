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
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.ContainerManager
{
	[Contribution]
	public sealed class ContainerManagerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.ContainerManager", new Version(1, 0), "OpenDevelop", "Container Manager",
				"Runs and manages Linux containers with the macOS-native `container` tool or WSL containers: containers, images, run and build, with shells and logs in the integrated Terminal."),
		};
	}

	/// <summary>Tools &gt; Container Manager: shows the Containers tool window.</summary>
	[Contribution]
	public sealed class ShowContainersCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Container Manager...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
			Icon = "Icons.16x16.Container",
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> Extensibility.Shell().ShowToolWindowAsync<ContainersToolWindow>(activate: true, cancellationToken);
	}

	/// <summary>
	/// The Containers window: an icon tool bar, an info bar when the container service needs attention, Containers and
	/// Images lists with a state icon and a context menu, and a details panel for the selection. It runs the container
	/// CLI (or the WSL SDK) here, in the add-in host.
	/// </summary>
	[Contribution]
	public sealed class ContainersToolWindow : ToolWindow
	{
		ContainersData? data;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Containers") {
			Placement = ToolWindowPlacement.Bottom,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data?.Dispose();
			data = new ContainersData(Extensibility, ContainerService.Default);
			_ = data.Service.RefreshAsync();
			return Task.FromResult(new RemoteUserControl(data, ContainerXaml.Load("ContainersView.xaml")));
		}

		public override void Dispose()
		{
			data?.Dispose();
			data = null;
			base.Dispose();
		}
	}

	/// <summary>Reads the Remote UI XAML files embedded in this assembly.</summary>
	static class ContainerXaml
	{
		public static string Load(string name)
		{
			using var stream = typeof(ContainerXaml).Assembly.GetManifestResourceStream("ICSharpCode.ContainerManager." + name)
				?? throw new InvalidOperationException("Not embedded: " + name);
			using var reader = new StreamReader(stream);
			return reader.ReadToEnd();
		}
	}

	/// <summary>The Containers window's data context.</summary>
	public sealed class ContainersData : NotifyPropertyChangedObject, IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
		readonly object renderLock = new();
		ContainerRow? selectedContainer;
		ImageRow? selectedImage;
		int selectedTab;
		bool showDetails;
		bool infoVisible;
		bool canStartService;
		string infoText = "";
		string details = "";
		string footer = "";
		string presetNote = "";
		bool footerIsError;

		internal ContainersData(OpenDevelopExtensibility extensibility, ContainerService service)
		{
			this.extensibility = extensibility;
			Service = service;
			Refresh = Command(() => Service.RefreshAsync(), () => true);
			NewContainer = Command(RunDialogAsync, () => ServiceRunning);
			NewFromPreset = Command(PresetDialogAsync, () => ServiceRunning);
			Start = Command(() => OnContainer("Starting", (r, id) => r.StartAsync(id)),
				() => selectedContainer is { StateValue: ContainerState.Stopped or ContainerState.Created or ContainerState.Unknown });
			Stop = Command(() => OnContainer("Stopping", (r, id) => r.StopAsync(id)), () => selectedContainer is { StateValue: ContainerState.Running });
			Kill = Command(() => OnContainer("Killing", (r, id) => r.KillAsync(id)), () => selectedContainer is { StateValue: ContainerState.Running });
			Delete = Command(() => OnContainer("Deleting", (r, id) => r.DeleteAsync(id)), () => selectedContainer != null);
			Shell = Command(() => OpenTerminalAsync(logs: false), () => selectedContainer is { StateValue: ContainerState.Running });
			Logs = Command(() => OpenTerminalAsync(logs: true), () => selectedContainer != null);
			Inspect = Command(InspectAsync, () => selectedContainer != null);
			PullImage = Command(PullAsync, () => ServiceRunning);
			BuildImage = Command(BuildAsync, () => ServiceRunning);
			DeleteImage = Command(DeleteImageAsync, () => selectedImage != null);
			StartService = Command(() => ExecuteAsync("Starting the container service...", r => r.StartSystemAsync()), () => Service.Status.Available && !Service.Status.ServiceRunning);
			StopService = Command(() => ExecuteAsync("Stopping the container service...", r => r.StopSystemAsync()), () => ServiceRunning);
			Service.Changed += OnServiceChanged;
			Render();
		}

		internal ContainerService Service { get; }

		bool ServiceRunning => Service.Status.Available && Service.Status.ServiceRunning;

		public ObservableCollection<ContainerRow> Containers { get; } = new();
		public ObservableCollection<ImageRow> Images { get; } = new();

		public ContainerRow? SelectedContainer {
			get => selectedContainer;
			set { if (SetProperty(ref selectedContainer, value)) SelectionChanged(); }
		}

		public ImageRow? SelectedImage {
			get => selectedImage;
			set { if (SetProperty(ref selectedImage, value)) SelectionChanged(); }
		}

		/// <summary>0: Containers, 1: Images.</summary>
		public int SelectedTab {
			get => selectedTab;
			set { if (SetProperty(ref selectedTab, value)) SelectionChanged(); }
		}

		/// <summary>Whether the details panel is shown (the tool bar's toggle).</summary>
		public bool ShowDetails { get => showDetails; set => SetProperty(ref showDetails, value); }
		public bool InfoVisible { get => infoVisible; private set => SetProperty(ref infoVisible, value); }
		public bool CanStartService { get => canStartService; private set => SetProperty(ref canStartService, value); }
		public string InfoText { get => infoText; private set => SetProperty(ref infoText, value); }
		public string Details { get => details; private set => SetProperty(ref details, value); }
		public string Footer { get => footer; private set => SetProperty(ref footer, value); }
		public bool FooterIsError { get => footerIsError; private set => SetProperty(ref footerIsError, value); }

		public AsyncCommand Refresh { get; }
		public AsyncCommand NewContainer { get; }
		public AsyncCommand NewFromPreset { get; }
		public AsyncCommand Start { get; }
		public AsyncCommand Stop { get; }
		public AsyncCommand Kill { get; }
		public AsyncCommand Delete { get; }
		public AsyncCommand Shell { get; }
		public AsyncCommand Logs { get; }
		public AsyncCommand Inspect { get; }
		public AsyncCommand PullImage { get; }
		public AsyncCommand BuildImage { get; }
		public AsyncCommand DeleteImage { get; }
		public AsyncCommand StartService { get; }
		public AsyncCommand StopService { get; }

		/// <summary>A command whose failure (a <see cref="ContainerOperationException"/> or any other) shows in the footer.</summary>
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
			Details = selectedTab == 0 ? DescribeContainer(selectedContainer) : DescribeImage(selectedImage);
		}

		internal static string DescribeContainer(ContainerRow? c) => c == null ? "Select a container to see its details." :
			$"{c.Id}\n\nState: {c.State}\nImage: {c.Image}\nAddress: {Or(c.Address)}\nPorts: {Or(c.PortsText)}\nCPUs: {Or(c.Cpus)}\nMemory: {Or(c.Memory)}";

		internal static string DescribeImage(ImageRow? i) => i == null ? "Select an image to see its details." :
			$"{i.Reference}\n\nDigest: {Or(i.Digest)}\nSize: {Or(i.SizeText)}";

		static string Or(string? value) => string.IsNullOrEmpty(value) ? "-" : value!;

		void OnServiceChanged(object? sender, EventArgs e) => Render();

		/// <summary>Shows the service's snapshot, keeping the selected container and image when they still exist.</summary>
		void Render()
		{
			lock (renderLock) {
				var s = Service.Status;
				if (!s.Available) {
					InfoText = s.Detail;
					CanStartService = false;
					InfoVisible = true;
				} else if (!s.ServiceRunning) {
					InfoText = "The container service is not running.";
					CanStartService = true;
					InfoVisible = true;
				} else {
					InfoVisible = false;
				}

				// Keep existing row objects so a refresh does not clear the UI's selected item.
				foreach (var row in Containers.ToArray()) {
					var current = Service.Containers.FirstOrDefault(c => c.Id == row.Id);
					if (current == null) Containers.Remove(row); else row.Update(current);
				}
				foreach (var c in Service.Containers)
					if (!Containers.Any(row => row.Id == c.Id)) Containers.Add(new ContainerRow(c));
				foreach (var row in Images.ToArray()) {
					var current = Service.Images.FirstOrDefault(i => i.Reference == row.Reference);
					if (current == null) Images.Remove(row); else row.Update(current);
				}
				foreach (var i in Service.Images)
					if (!Images.Any(row => row.Reference == i.Reference)) Images.Add(new ImageRow(i));

				if (Service.LastError != null) {
					ShowError(Service.LastError);
				} else {
					int running = Service.Containers.Count(c => c.State == ContainerState.Running);
					Footer = s.Available ? $"{s.Version}   |   {Service.Containers.Count} containers ({running} running), {Service.Images.Count} images"
						+ (presetNote.Length > 0 ? "   |   " + presetNote : "") : "";
					FooterIsError = false;
				}
				SelectionChanged();
			}
		}

		string RequireContainer() => selectedContainer?.Id ?? throw new ContainerOperationException("Select a container first.");

		Task OnContainer(string verb, Func<IContainerRuntime, string, Task> operation)
		{
			var id = RequireContainer();
			return ExecuteAsync($"{verb} {id}...", r => operation(r, id));
		}

		Task OpenTerminalAsync(bool logs)
		{
			var id = RequireContainer();
			var command = logs ? Service.Runtime.LogsCommand(id) : Service.Runtime.ShellCommand(id);
			return extensibility.Shell().OpenTerminalAsync(
				new TerminalRequest(command.Executable, command.Arguments, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
					(logs ? "logs " : "sh ") + id, "container:" + (logs ? "logs:" : "sh:") + id),
				CancellationToken.None);
		}

		async Task InspectAsync()
		{
			var id = RequireContainer();
			var json = await Service.Runtime.InspectAsync(id).ConfigureAwait(false);
			await extensibility.Shell().ShowDialogAsync(
				new RemoteUserControl(new InspectData(json), ContainerXaml.Load("InspectView.xaml")), "Inspect " + id, DialogOption.Close, CancellationToken.None);
		}

		async Task RunDialogAsync()
		{
			var form = new FormData(new[] {
				("Image", selectedImage?.Reference ?? ""), ("Name", ""), ("Ports (8080:80, ...)", ""), ("Environment (K=V, ...)", ""),
				("Volumes (host:container, ...)", ""), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""),
			}, v => Service.Runtime.CliName + " " + string.Join(' ', Service.Runtime.RunArguments(ToRunOptions(v))));
			if (!await ShowFormAsync(form, "New Container").ConfigureAwait(false))
				return;
			var options = ToRunOptions(form.Values);
			presetNote = "";
			await ExecuteAsync($"Creating a container from {options.Image}...", r => r.RunAsync(options)).ConfigureAwait(false);
		}

		/// <summary>
		/// The New Container form prefilled from a preset: typing another preset name in the first field refills the others, and every
		/// field stays editable, so a preset is only a starting point. The footer then carries the preset's connection notes.
		/// </summary>
		async Task PresetDialogAsync()
		{
			var first = ContainerPresets.All[0];
			var form = new FormData(new[] {
				("Preset (" + ContainerPresets.Names + ")", first.Name),
				("Image", first.Image), ("Name", first.ContainerName), ("Ports (8080:80, ...)", string.Join(", ", first.Ports)),
				("Environment (K=V, ...)", ""), ("Volumes (host:container, ...)", ""), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""),
			}, v => Service.Runtime.CliName + " " + string.Join(' ', Service.Runtime.RunArguments(ToRunOptions(v[1..]))),
			(f, index) => FillFromPreset(f, index));
			if (!await ShowFormAsync(form, "New Container from Preset").ConfigureAwait(false))
				return;
			var values = form.Values;
			var options = ToRunOptions(values[1..]);
			var note = ContainerPresets.Find(values[0])?.Notes ?? "";
			// A failed run (a port in use, an image that cannot be pulled) keeps its error in the footer and advertises nothing.
			if (!await ExecuteAsync($"Creating a container from {options.Image}...", r => r.RunAsync(options)).ConfigureAwait(false))
				return;
			presetNote = note;
			Footer = (Footer.Length > 0 ? Footer + "   |   " : "") + note;
		}

		/// <summary>When the Preset field names a preset, copies its values into the other fields (field 0 is the preset, 1..8 the form).</summary>
		internal static void FillFromPreset(FormData form, int changedIndex)
		{
			if (ContainerPresets.Refill(form.Fields.Select(f => f.Value).ToArray(), changedIndex) is not { } values)
				return;
			for (int i = 1; i < values.Length; i++)
				form.Fields[i].Value = values[i];
		}

		internal static RunOptions ToRunOptions(string[] v) => new RunOptions {
			Image = v[0],
			Name = v[1].Length > 0 ? v[1] : null,
			Ports = FormData.Split(v[2]),
			Environment = FormData.Split(v[3]),
			Volumes = FormData.Split(v[4]),
			Cpus = int.TryParse(v[5], out var cpus) ? cpus : null,
			Memory = v[6].Length > 0 ? v[6] : null,
			Command = v[7].Length > 0 ? v[7].Split(' ', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>(),
		};

		async Task PullAsync()
		{
			var form = new FormData(new[] { ("Reference", "docker.io/library/") });
			if (!await ShowFormAsync(form, "Pull Image").ConfigureAwait(false))
				return;
			var reference = form.Values[0];
			await ExecuteAsync($"Pulling {reference}...", r => r.PullImageAsync(reference)).ConfigureAwait(false);
		}

		async Task BuildAsync()
		{
			var solution = await extensibility.Workspaces().GetSolutionAsync(CancellationToken.None).ConfigureAwait(false);
			var contextDirectory = solution == null ? "" : Path.GetDirectoryName(solution.Path) ?? "";
			var form = new FormData(new[] { ("Context directory", contextDirectory), ("Tag", ""), ("Containerfile (optional)", "") });
			if (!await ShowFormAsync(form, "Build Image").ConfigureAwait(false))
				return;
			var v = form.Values;
			var options = new BuildOptions(v[0], v[1], v[2].Length > 0 ? v[2] : null);
			await ExecuteAsync($"Building {options.Tag}...", r => r.BuildAsync(options)).ConfigureAwait(false);
		}

		async Task DeleteImageAsync()
		{
			var reference = selectedImage?.Reference ?? throw new ContainerOperationException("Select an image first.");
			if (!await extensibility.Shell().ShowPromptAsync($"Delete image {reference}?", PromptOptions.OKCancel, CancellationToken.None).ConfigureAwait(false))
				return;
			await ExecuteAsync($"Deleting {reference}...", r => r.DeleteImageAsync(reference)).ConfigureAwait(false);
		}

		async Task<bool> ShowFormAsync(FormData form, string title)
		{
			var result = await extensibility.Shell().ShowDialogAsync(
				new RemoteUserControl(form, ContainerXaml.Load("FormView.xaml")), title, DialogOption.OKCancel, CancellationToken.None).ConfigureAwait(false);
			return result == DialogResult.OK;
		}

		/// <summary>Runs one operation and says so in the footer until the refresh after it: a pull or a build can take minutes.</summary>
		Task<bool> ExecuteAsync(string progress, Func<IContainerRuntime, Task> operation)
		{
			Footer = progress;
			FooterIsError = false;
			return Service.ExecuteAsync(operation);
		}

		public void Dispose() => Service.Changed -= OnServiceChanged;
	}

	public sealed class ContainerRow : NotifyPropertyChangedObject
	{
		string image = "", state = "", address = "", portsText = "", cpus = "", memory = "";
		internal ContainerRow(ContainerInfo c) { Id = c.Id; Update(c); }
		internal void Update(ContainerInfo c)
		{
			StateValue = c.State;
			SetProperty(ref image, c.Image, nameof(Image));
			SetProperty(ref state, c.State.ToString(), nameof(State));
			SetProperty(ref address, c.Address ?? "", nameof(Address));
			SetProperty(ref portsText, string.Join(", ", c.Ports), nameof(PortsText));
			SetProperty(ref cpus, c.Cpus?.ToString() ?? "", nameof(Cpus));
			SetProperty(ref memory, c.MemoryBytes is { } m ? $"{m / 1048576} MB" : "", nameof(Memory));
		}
		public string Id { get; }
		public string Image => image;
		public string State => state;
		internal ContainerState StateValue { get; private set; }
		public string Address => address;
		public string PortsText => portsText;
		public string Cpus => cpus;
		public string Memory => memory;
	}

	public sealed class ImageRow : NotifyPropertyChangedObject
	{
		string digest = "", sizeText = "";
		internal ImageRow(ImageInfo i) { Reference = i.Reference; Update(i); }
		internal void Update(ImageInfo i)
		{
			SetProperty(ref digest, i.Digest ?? "", nameof(Digest));
			SetProperty(ref sizeText, i.SizeBytes is { } b ? $"{b / 1048576.0:F1} MB" : "", nameof(SizeText));
		}
		public string Reference { get; }
		public string Digest => digest;
		public string SizeText => sizeText;
	}

	/// <summary>The Inspect dialog: the container's JSON, read-only.</summary>
	public sealed class InspectData : NotifyPropertyChangedObject
	{
		internal InspectData(string json) => Json = json;
		public string Json { get; }
	}

	/// <summary>A labelled-fields dialog with an optional live preview line (the exact command a form will run).</summary>
	public sealed class FormData : NotifyPropertyChangedObject
	{
		readonly Func<string[], string>? preview;
		readonly Action<FormData, int>? fieldChanged;
		string previewText = "";

		/// <param name="fieldChanged">Called with the index of the field the user changed, so a form can refill other fields.</param>
		public FormData(IReadOnlyList<(string Label, string Initial)> fields, Func<string[], string>? preview = null, Action<FormData, int>? fieldChanged = null)
		{
			this.preview = preview;
			this.fieldChanged = fieldChanged;
			if (fields.Count > MaxFields)
				throw new ArgumentException($"A form has at most {MaxFields} fields.", nameof(fields));
			foreach (var (label, initial) in fields) {
				var field = new FormField(label, initial);
				var index = Fields.Count;
				field.PropertyChanged += (_, _) => { RaiseNotifyPropertyChangedEvent("Value" + index); fieldChanged?.Invoke(this, index); UpdatePreview(); };
				Fields.Add(field);
			}
			UpdatePreview();
		}

		public ObservableCollection<FormField> Fields { get; } = new();

		/// <summary>The most fields a form can show: the form view writes its rows out so each box has an x:Name (Field0Box ...).</summary>
		public const int MaxFields = 10;

		static string Label(ObservableCollection<FormField> f, int i) => i < f.Count ? f[i].Label : "";
		static string Value(ObservableCollection<FormField> f, int i) => i < f.Count ? f[i].Value : "";
		void Set(int i, string value) { if (i < Fields.Count) Fields[i].Value = value; }

		public string Label0 => Label(Fields, 0);
		public string Value0 { get => Value(Fields, 0); set => Set(0, value); }
		public bool Visible0 => 0 < Fields.Count;
		public string Label1 => Label(Fields, 1);
		public string Value1 { get => Value(Fields, 1); set => Set(1, value); }
		public bool Visible1 => 1 < Fields.Count;
		public string Label2 => Label(Fields, 2);
		public string Value2 { get => Value(Fields, 2); set => Set(2, value); }
		public bool Visible2 => 2 < Fields.Count;
		public string Label3 => Label(Fields, 3);
		public string Value3 { get => Value(Fields, 3); set => Set(3, value); }
		public bool Visible3 => 3 < Fields.Count;
		public string Label4 => Label(Fields, 4);
		public string Value4 { get => Value(Fields, 4); set => Set(4, value); }
		public bool Visible4 => 4 < Fields.Count;
		public string Label5 => Label(Fields, 5);
		public string Value5 { get => Value(Fields, 5); set => Set(5, value); }
		public bool Visible5 => 5 < Fields.Count;
		public string Label6 => Label(Fields, 6);
		public string Value6 { get => Value(Fields, 6); set => Set(6, value); }
		public bool Visible6 => 6 < Fields.Count;
		public string Label7 => Label(Fields, 7);
		public string Value7 { get => Value(Fields, 7); set => Set(7, value); }
		public bool Visible7 => 7 < Fields.Count;
		public string Label8 => Label(Fields, 8);
		public string Value8 { get => Value(Fields, 8); set => Set(8, value); }
		public bool Visible8 => 8 < Fields.Count;
		public string Label9 => Label(Fields, 9);
		public string Value9 { get => Value(Fields, 9); set => Set(9, value); }
		public bool Visible9 => 9 < Fields.Count;
		public bool HasPreview => preview != null;
		public string Preview { get => previewText; private set => SetProperty(ref previewText, value); }

		public string[] Values => Fields.Select(f => f.Value.Trim()).ToArray();

		void UpdatePreview()
		{
			if (preview == null)
				return;
			try { Preview = preview(Values); } catch (ContainerOperationException ex) { Preview = ex.Message; }
		}

		/// <summary>Splits a comma-separated field into trimmed, non-empty entries.</summary>
		public static string[] Split(string value) =>
			value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	}

	public sealed class FormField : NotifyPropertyChangedObject
	{
		string value;

		internal FormField(string label, string initial)
		{
			Label = label;
			value = initial;
		}

		public string Label { get; }
		public string Value { get => value; set => SetProperty(ref this.value, value ?? ""); }
	}
}
