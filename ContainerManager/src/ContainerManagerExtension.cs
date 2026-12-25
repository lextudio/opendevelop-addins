using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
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
				"Runs and manages Linux containers with Apple's container tool, WSL containers, Docker or Podman: containers, images, run and build, with shells and logs in the integrated Terminal."),
		};

		protected override Task OnInitializedAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken) =>
			ContainerEngines.InitializeAsync(extensibility, ContainerService.Default, cancellationToken);
	}

	/// <summary>Tools &gt; Container Manager: shows all of its tool windows, with Containers in front.</summary>
	[Contribution]
	public sealed class ShowContainersCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Container Manager...") {
			Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
			Icon = "Icons.16x16.Container",
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var shell = Extensibility.Shell();
			// Containers first: the lists dock beside it.
			await shell.ShowToolWindowAsync<ContainersToolWindow>(activate: false, cancellationToken);
			await shell.ShowToolWindowAsync<ImagesToolWindow>(activate: false, cancellationToken);
			await shell.ShowToolWindowAsync<VolumesToolWindow>(activate: false, cancellationToken);
			await shell.ShowToolWindowAsync<NetworksToolWindow>(activate: false, cancellationToken);
			await shell.ShowToolWindowAsync<EngineToolWindow>(activate: false, cancellationToken);
			await shell.ShowToolWindowAsync<ContainerDetailsToolWindow>(activate: false, cancellationToken);
			await shell.ShowToolWindowAsync<ContainersToolWindow>(activate: true, cancellationToken);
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

	/// <summary>
	/// The data context of all of the Container Manager's tool windows. They share one, so an operation or a refresh in one shows
	/// in the others, the runtime is asked once, and the Details window follows the selection wherever it is made.
	/// </summary>
	public sealed class ContainersData : NotifyPropertyChangedObject, IDisposable
	{
		readonly OpenDevelopExtensibility extensibility;
		readonly ContainerActions actions;
		readonly List<(AsyncCommand Command, Func<bool> CanExecute)> commands = new();
		readonly object renderLock = new();
		static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(3);
		CancellationTokenSource? sampling;
		VolumeRow? selectedVolume;
		NetworkRow? selectedNetwork;
		DiskRow? selectedDisk;
		ContainerRow? selectedContainer;
		ImageRow? selectedImage;
		ContainerWindow detailsOf = ContainerWindow.Containers;
		bool infoVisible;
		EngineSupport supports = new(null);
		EngineSelection? selection;
		EngineRow? selectedEngine;
		bool hasEngineChoice, rendering, disposed;
		bool canStartService;
		string infoText = "";
		string details = "";
		string footer = "";
		string resourceErrorText = "";
		string presetNote = "";
		bool footerIsError;

		static readonly object sharedLock = new();
		static ContainersData? shared;
		static int users;
		readonly HashSet<ContainerWindow> visible = new();

		/// <summary>The windows' data while at least one was opened, for what the coding agents are told is selected.</summary>
		internal static ContainersData? Shown { get { lock (sharedLock) return shared; } }

		/// <summary>The data the tool windows share, made for the first of them; each caller gives it back with <see cref="Release"/>.</summary>
		internal static ContainersData Acquire(OpenDevelopExtensibility extensibility)
		{
			ContainersData? created = null;
			ContainersData data;
			lock (sharedLock) {
				data = shared ??= created = new ContainersData(extensibility, ContainerService.Default, ContainerEngines.GetSelectionAsync());
				users++;
			}
			if (created != null)
				_ = created.Refresh.ExecuteAsync(null, CancellationToken.None);
			return data;
		}

		internal static void Release()
		{
			ContainersData? last = null;
			lock (sharedLock) {
				if (--users == 0) {
					last = shared;
					shared = null;
				}
			}
			last?.Dispose();
		}

		/// <summary>The container selected in the window, or null.</summary>
		internal string? SelectedContainerId => selectedContainer?.Id;

		internal ContainersData(OpenDevelopExtensibility extensibility, ContainerService service, Task<EngineSelection?>? engines = null)
		{
			this.extensibility = extensibility;
			Service = service;
			actions = new ContainerActions(extensibility, service);
			Refresh = Command(RefreshAsync, () => true);
			NewContainer = Command(RunDialogAsync, () => ServiceRunning);
			NewFromPreset = Command(PresetDialogAsync, () => ServiceRunning);
			// With several containers selected, each command takes those it applies to.
			Start = Command(() => OnContainers("Starting", CanStart, (r, id) => r.StartAsync(id)), () => SelectedContainers().Any(CanStart));
			Stop = Command(() => OnContainers("Stopping", CanStop, (r, id) => r.StopAsync(id)), () => SelectedContainers().Any(CanStop));
			Kill = Command(() => OnContainers("Killing", CanStop, (r, id) => r.KillAsync(id)), () => SelectedContainers().Any(CanStop));
			Delete = Command(DeleteContainersAsync, () => SelectedContainers().Count > 0);
			OpenInBrowser = Command(OpenInBrowserAsync, () => selectedContainer is { StateValue: ContainerStatus.Running } c && WebPorts(c).Count > 0);
			Shell = Command(() => OpenTerminalAsync(logs: false), () => selectedContainer is { StateValue: ContainerStatus.Running });
			AttachDebugger = Command(AttachDebuggerAsync, () => selectedContainer is { StateValue: ContainerStatus.Running });
			Logs = Command(() => OpenTerminalAsync(logs: true), () => selectedContainer != null);
			Inspect = Command(InspectAsync, () => selectedContainer != null);
			PullImage = Command(PullAsync, () => ServiceRunning);
			BuildImage = Command(BuildAsync, () => ServiceRunning);
			DeleteImage = Command(DeleteImagesAsync, () => SelectedImages().Count > 0);
			NewVolume = Command(NewVolumeAsync, () => ServiceRunning);
			DeleteVolume = Command(DeleteVolumesAsync, () => SelectedVolumes().Count > 0);
			NewNetwork = Command(NewNetworkAsync, () => ServiceRunning);
			DeleteNetwork = Command(DeleteNetworksAsync, () => SelectedNetworks().Any(n => !n.BuiltIn));
			CleanUpContainers = Command(() => CleanUpAsync(ResourceKind.Containers), () => ServiceRunning);
			CleanUpImages = Command(() => CleanUpAsync(ResourceKind.Images), () => ServiceRunning);
			CleanUpVolumes = Command(() => CleanUpAsync(ResourceKind.Volumes), () => ServiceRunning);
			CleanUpNetworks = Command(() => CleanUpAsync(ResourceKind.Networks), () => ServiceRunning);
			CleanUpDisk = Command(() => selectedDisk is { } disk ? CleanUpAsync(disk.Kind) : Task.CompletedTask, () => ServiceRunning && selectedDisk != null);
			StartService = Command(() => ExecuteAsync("Starting the container service...", r => r.StartSystemAsync()), () => Service.State.Status == EngineStatus.Stopped && Service.State.Operations.Contains(OperationKind.StartEngine));
			StopService = Command(() => ExecuteAsync("Stopping the container service...", r => r.StopSystemAsync()), () => ServiceRunning);
			Service.Changed += OnServiceChanged;
			Render();
			if (engines != null)
				_ = FollowAsync(engines);
		}

		async Task FollowAsync(Task<EngineSelection?> engines)
		{
			if (await engines.ConfigureAwait(false) is not { } known)
				return;
			lock (renderLock) {
				if (disposed)
					return;
				selection = known;
				selection.Changed += OnServiceChanged;
			}
			Render();
		}

		/// <summary>The user's refresh also finds an engine that was installed or removed since.</summary>
		async Task RefreshAsync()
		{
			if (selection != null)
				await selection.FindAsync(CancellationToken.None).ConfigureAwait(false);
			await Service.RefreshAsync().ConfigureAwait(false);
		}

		/// <summary>The engines to choose from, and the one in use, also when it is not here now.</summary>
		public ObservableCollection<EngineRow> Engines { get; } = new();

		/// <summary>With one engine there is no choice to show.</summary>
		public bool HasEngineChoice { get => hasEngineChoice; private set => SetProperty(ref hasEngineChoice, value); }

		public EngineRow? SelectedEngine {
			get => selectedEngine;
			set {
				// The list says null while its rows change.
				if (value == null || rendering || !SetProperty(ref selectedEngine, value) || selection == null)
					return;
				_ = ChooseAsync(selection, value.Engine);
			}
		}

		async Task ChooseAsync(EngineSelection engines, ContainerEngine engine)
		{
			try {
				await engines.ChooseAsync(engine, CancellationToken.None).ConfigureAwait(false);
			} catch (Exception ex) {
				ShowError(ex.Message);
			}
		}

		void RenderEngines()
		{
			var used = Service.Engine.Engine;
			var engines = (selection?.Engines ?? []).ToList();
			if (!engines.Any(e => e.Id == used.Id))
				engines.Insert(0, used);
			rendering = true;
			try {
				Replace(Engines, engines, (row, e) => row.Engine == e, e => new EngineRow(e));
				HasEngineChoice = engines.Count > 1;
				SetProperty(ref selectedEngine, Engines.FirstOrDefault(e => e.Engine.Id == used.Id), nameof(SelectedEngine));
			} finally {
				rendering = false;
			}
		}

		internal ContainerService Service { get; }

		bool ServiceRunning => Service.ServiceRunning;

		public ObservableCollection<ContainerRow> Containers { get; } = new();
		public ObservableCollection<ImageRow> Images { get; } = new();
		public ObservableCollection<VolumeRow> Volumes { get; } = new();
		public ObservableCollection<NetworkRow> Networks { get; } = new();
		public ObservableCollection<DiskRow> DiskUsage { get; } = new();
		/// <summary>What the runtime says about itself and this computer.</summary>
		public ObservableCollection<EngineFactRow> EngineFacts { get; } = new();

		public ContainerRow? SelectedContainer {
			get => selectedContainer;
			set { if (SetProperty(ref selectedContainer, value)) SelectionChanged(ContainerWindow.Containers); }
		}

		public ImageRow? SelectedImage {
			get => selectedImage;
			set { if (SetProperty(ref selectedImage, value)) SelectionChanged(ContainerWindow.Images); }
		}

		public VolumeRow? SelectedVolume {
			get => selectedVolume;
			set { if (SetProperty(ref selectedVolume, value)) SelectionChanged(ContainerWindow.Volumes); }
		}

		public NetworkRow? SelectedNetwork {
			get => selectedNetwork;
			set { if (SetProperty(ref selectedNetwork, value)) SelectionChanged(ContainerWindow.Networks); }
		}

		public DiskRow? SelectedDisk {
			get => selectedDisk;
			set { if (SetProperty(ref selectedDisk, value)) UpdateCommands(); }
		}

		/// <summary>
		/// A tool window became visible or hidden. Usage is only measured, and the engine's report only read, while somebody can
		/// see them: both cost the tool more than its lists.
		/// </summary>
		internal void SetVisible(ContainerWindow window, bool isVisible)
		{
			bool sample, engine;
			lock (visible) {
				if (!(isVisible ? visible.Add(window) : visible.Remove(window)))
					return;
				sample = visible.Contains(ContainerWindow.Containers) || visible.Contains(ContainerWindow.Details);
				engine = visible.Contains(ContainerWindow.Engine);
			}
			SetSampling(sample);
			Service.IncludeEngine = engine;
			if (window == ContainerWindow.Engine && isVisible)
				_ = Refresh.ExecuteAsync(null, CancellationToken.None);
		}

		public bool SupportsDiskUsage => Service.State.Resources.Contains(ResourceKind.DiskUsage);

		/// <summary>What the engine can do; the views hide the rest.</summary>
		public EngineSupport Supports { get => supports; private set => SetProperty(ref supports, value); }

		public bool InfoVisible { get => infoVisible; private set => SetProperty(ref infoVisible, value); }
		public bool CanStartService { get => canStartService; private set => SetProperty(ref canStartService, value); }
		public string InfoText { get => infoText; private set => SetProperty(ref infoText, value); }
		public string Details { get => details; private set => SetProperty(ref details, value); }
		public string Footer { get => footer; private set => SetProperty(ref footer, value); }
		/// <summary>Why the volumes, networks or disk usage are missing when the containers are not; only their windows show it.</summary>
		public string ResourceErrorText { get => resourceErrorText; private set { if (SetProperty(ref resourceErrorText, value)) RaiseNotifyPropertyChangedEvent(nameof(HasResourceError)); } }
		public bool HasResourceError => resourceErrorText.Length > 0;
		public bool FooterIsError { get => footerIsError; private set => SetProperty(ref footerIsError, value); }

		public AsyncCommand Refresh { get; }
		public AsyncCommand NewContainer { get; }
		public AsyncCommand NewFromPreset { get; }
		public AsyncCommand Start { get; }
		public AsyncCommand Stop { get; }
		public AsyncCommand Kill { get; }
		public AsyncCommand Delete { get; }
		public AsyncCommand OpenInBrowser { get; }
		public AsyncCommand Shell { get; }
		public AsyncCommand AttachDebugger { get; }
		public AsyncCommand Logs { get; }
		public AsyncCommand Inspect { get; }
		public AsyncCommand PullImage { get; }
		public AsyncCommand BuildImage { get; }
		public AsyncCommand DeleteImage { get; }
		public AsyncCommand NewVolume { get; }
		public AsyncCommand DeleteVolume { get; }
		public AsyncCommand NewNetwork { get; }
		public AsyncCommand DeleteNetwork { get; }
		public AsyncCommand CleanUpContainers { get; }
		public AsyncCommand CleanUpImages { get; }
		public AsyncCommand CleanUpVolumes { get; }
		public AsyncCommand CleanUpNetworks { get; }
		/// <summary>Cleans up the kind of the selected disk usage line.</summary>
		public AsyncCommand CleanUpDisk { get; }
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

		// Set on the thread that clears the other lists: what they report meanwhile is that clearing, not a selection.
		[ThreadStatic] static bool clearing;

		/// <summary>
		/// A list's selection changed. One list has a selection at a time, as Details and the coding agents speak of "the" selection,
		/// so selecting in one clears the others.
		/// </summary>
		void SelectionChanged(ContainerWindow list)
		{
			if (clearing)
				return;
			bool any = list switch {
				ContainerWindow.Images => SelectedImages().Count > 0,
				ContainerWindow.Volumes => SelectedVolumes().Count > 0,
				ContainerWindow.Networks => SelectedNetworks().Count > 0,
				_ => SelectedContainers().Count > 0,
			};
			if (any && detailsOf != list) {
				detailsOf = list;
				clearing = true;
				if (list != ContainerWindow.Containers) { SelectedContainer = null; Deselect(Containers); }
				if (list != ContainerWindow.Images) { SelectedImage = null; Deselect(Images); }
				if (list != ContainerWindow.Volumes) { SelectedVolume = null; Deselect(Volumes); }
				if (list != ContainerWindow.Networks) { SelectedNetwork = null; Deselect(Networks); }
				clearing = false;
			}
			UpdateSelection();
		}

		void Deselect<T>(ObservableCollection<T> rows) where T : SelectableRow
		{
			T[] selected;
			lock (renderLock)
				selected = rows.Where(r => r.IsSelected).ToArray();
			foreach (var row in selected)
				row.IsSelected = false;
		}

		void UpdateSelection()
		{
			UpdateCommands();
			Details = detailsOf switch {
				ContainerWindow.Images => DescribeMany("images", SelectedImages(), i => i.Reference) ?? DescribeImage(selectedImage),
				ContainerWindow.Volumes => DescribeMany("volumes", SelectedVolumes(), v => v.Name) ?? DescribeVolume(selectedVolume),
				ContainerWindow.Networks => DescribeMany("networks", SelectedNetworks(), n => n.Name) ?? DescribeNetwork(selectedNetwork),
				_ => DescribeMany("containers", SelectedContainers(), c => c.Id) ?? DescribeContainer(selectedContainer),
			};
		}

		/// <summary>
		/// The selected rows of a list. The rows carry the selection of a multi-select list; the list's selected item is the
		/// fallback for the moment before the rows hear of it.
		/// </summary>
		IReadOnlyList<T> Selected<T>(ObservableCollection<T> rows, T? current) where T : SelectableRow
		{
			lock (renderLock) {
				var selected = rows.Where(r => r.IsSelected).ToList();
				return selected.Count > 0 ? selected : current != null && rows.Contains(current) ? new[] { current } : Array.Empty<T>();
			}
		}

		IReadOnlyList<ContainerRow> SelectedContainers() => Selected(Containers, selectedContainer);
		IReadOnlyList<ImageRow> SelectedImages() => Selected(Images, selectedImage);
		IReadOnlyList<VolumeRow> SelectedVolumes() => Selected(Volumes, selectedVolume);
		IReadOnlyList<NetworkRow> SelectedNetworks() => Selected(Networks, selectedNetwork);

		static bool IsRunning(ContainerRow c) => c.StateValue == ContainerStatus.Running;
		static bool CanStop(ContainerRow c) => c.StateValue is ContainerStatus.Running or ContainerStatus.Paused;
		static bool CanStart(ContainerRow c) => c.StateValue is ContainerStatus.Stopped or ContainerStatus.Created or ContainerStatus.Unknown;

		static string? DescribeMany<T>(string kind, IReadOnlyList<T> rows, Func<T, string> name) =>
			rows.Count > 1 ? $"{rows.Count} {kind} selected\n\n" + string.Join('\n', rows.Select(name)) : null;

		internal const string NothingSelected = "Select a container, an image, a volume or a network to see its details.";

		internal static string DescribeContainer(ContainerRow? c) => c == null ? NothingSelected :
			$"{c.Id}\n\nState: {c.State}\nImage: {c.Image}\nAddress: {Or(c.Address)}\nPorts: {Or(c.PortsText)}\nCPUs: {Or(c.Cpus)}\nMemory: {Or(c.Memory)}"
			+ (c.CpuUse.Length > 0 ? $"\n\nCPU use: {c.CpuUse}\nMemory use: {c.MemoryUse}\nNetwork: {Or(c.NetworkUse)}\nProcesses: {Or(c.Processes)}" : "");

		internal static string DescribeImage(ImageRow? i) => i == null ? NothingSelected :
			$"{i.Reference}\n\nDigest: {Or(i.Digest)}\nSize: {Or(i.SizeText)}";

		internal static string DescribeVolume(VolumeRow? v) => v == null ? NothingSelected :
			$"{v.Name}\n\nDriver: {Or(v.Driver)}\nCapacity: {Or(v.SizeText)}\nStored in: {Or(v.Source)}";

		internal static string DescribeNetwork(NetworkRow? n) => n == null ? NothingSelected :
			$"{n.Name}\n\nMode: {Or(n.Mode)}\nSubnet: {Or(n.Subnet)}\nGateway: {Or(n.Gateway)}" + (n.BuiltIn ? "\n\nBuilt in: it cannot be deleted." : "");

		/// <summary>"512 KB", "18 MB", "1.2 GB".</summary>
		internal static string FormatSize(long bytes) => bytes switch {
			>= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB",
			>= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " MB",
			_ => (bytes / 1024.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " KB",
		};

		static string Or(string? value) => string.IsNullOrEmpty(value) ? "-" : value!;

		void OnServiceChanged(object? sender, EventArgs e) => Render();

		/// <summary>Shows the service's snapshot, keeping the selected container and image when they still exist.</summary>
		void Render()
		{
			lock (renderLock) {
				RenderEngines();
				if (!Service.Available) {
					InfoText = Service.State.Message;
					CanStartService = false;
					InfoVisible = true;
				} else if (!Service.ServiceRunning) {
					InfoText = Service.State.Operations.Contains(OperationKind.StartEngine) ? "The container service is not running." : Service.State.Message;
					CanStartService = Service.State.Operations.Contains(OperationKind.StartEngine);
					InfoVisible = true;
				} else {
					InfoVisible = false;
				}

				if (Service.State.Status != EngineStatus.Unknown && !Supports.Of(Service.State)) {
					Supports = new EngineSupport(Service.State);
					RaiseNotifyPropertyChangedEvent(nameof(SupportsDiskUsage));
				}

				// Keep existing row objects so a refresh does not clear the UI's selected item.
				foreach (var row in Containers.ToArray()) {
					var current = Service.Containers.FirstOrDefault(c => c.Id == row.Id);
					if (current == null) Containers.Remove(row); else row.Update(current);
				}
				foreach (var c in Service.Containers)
					if (!Containers.Any(row => row.Id == c.Id)) Containers.Add(new ContainerRow(c) { SelectionChanged = () => SelectionChanged(ContainerWindow.Containers) });
				foreach (var row in Images.ToArray()) {
					var current = Service.Images.FirstOrDefault(i => i.Reference == row.Reference);
					if (current == null) Images.Remove(row); else row.Update(current);
				}
				foreach (var i in Service.Images)
					if (!Images.Any(row => row.Reference == i.Reference)) Images.Add(new ImageRow(i) { SelectionChanged = () => SelectionChanged(ContainerWindow.Images) });
				Replace(Volumes, Service.Volumes, (row, v) => row.Info == v, v => new VolumeRow(v) { SelectionChanged = () => SelectionChanged(ContainerWindow.Volumes) });
				Replace(Networks, Service.Networks, (row, n) => row.Info == n, n => new NetworkRow(n) { SelectionChanged = () => SelectionChanged(ContainerWindow.Networks) });
				foreach (var row in DiskUsage.ToArray()) {
					var current = Service.DiskUsage.FirstOrDefault(d => d.Kind == row.Kind);
					if (current == null) DiskUsage.Remove(row); else row.Update(current);
				}
				foreach (var d in Service.DiskUsage)
					if (!DiskUsage.Any(row => row.Kind == d.Kind)) DiskUsage.Add(new DiskRow(d));
				var facts = EngineFactsNow();
				if (!EngineFacts.Select(f => (f.Name, f.Value)).SequenceEqual(facts)) {
					EngineFacts.Clear();
					foreach (var (name, value) in facts)
						EngineFacts.Add(new EngineFactRow(name, value));
				}

				ResourceErrorText = Service.ResourceError ?? "";
				if (Service.LastError is { } error) {
					ShowError(error);
				} else {
					int running = Service.Containers.Count(c => c.Status == ContainerStatus.Running);
					Footer = Service.Available ? $"{Service.Containers.Count} containers ({running} running), {Service.Images.Count} images"
						+ (presetNote.Length > 0 ? "   |   " + presetNote : "") : "";
					FooterIsError = false;
				}
				UpdateSelection();
			}
		}

		/// <summary>The engine's own facts after what is known of every runtime.</summary>
		IReadOnlyList<(string Name, string Value)> EngineFactsNow()
		{
			var facts = new List<(string, string)> {
				("Engine", Service.Available ? Or(Service.State.Version) : "Not available"),
				("Service", !Service.Available ? Service.State.Message : Service.ServiceRunning ? "Running" : "Not running"),
			};
			if (ServiceRunning) {
				facts.Add(("Containers", $"{Service.Containers.Count} ({Service.Containers.Count(c => c.Status == ContainerStatus.Running)} running)"));
				facts.Add(("Images", Service.Images.Count.ToString()));
				facts.Add(("Volumes", Service.Volumes.Count.ToString()));
				facts.Add(("Networks", Service.Networks.Count.ToString()));
			}
			facts.AddRange(Service.EngineFacts.Select(f => (f.Name, f.Value)));
			return facts;
		}

		/// <summary>Drops the rows that are gone or changed and adds the new ones, so an unchanged row keeps its selection.</summary>
		static void Replace<TRow, TInfo>(ObservableCollection<TRow> rows, IReadOnlyList<TInfo> infos, Func<TRow, TInfo, bool> same, Func<TInfo, TRow> create)
		{
			foreach (var row in rows.ToArray())
				if (!infos.Any(i => same(row, i))) rows.Remove(row);
			foreach (var info in infos)
				if (!rows.Any(row => same(row, info))) rows.Add(create(info));
		}

		/// <summary>Starts or stops measuring the running containers every few seconds.</summary>
		internal void SetSampling(bool on)
		{
			lock (commands) {
				sampling?.Cancel();
				sampling = on ? new CancellationTokenSource() : null;
				if (sampling != null)
					_ = SampleAsync(sampling.Token);
			}
		}

		async Task SampleAsync(CancellationToken ct)
		{
			try {
				while (true) {
					try {
						ApplyStats(await Service.SampleStatsAsync(ct).ConfigureAwait(false));
					} catch (Exception ex) when (ex is not OperationCanceledException) {
						// The next sample may succeed; the lists report a tool that is really broken.
						ApplyStats(Array.Empty<StatisticsSample>());
					}
					await Task.Delay(SampleInterval, ct).ConfigureAwait(false);
				}
			} catch (OperationCanceledException) { }
		}

		internal void ApplyStats(IReadOnlyList<StatisticsSample> stats)
		{
			lock (renderLock) {
				foreach (var row in Containers)
					row.Update(row.StateValue == ContainerStatus.Running ? stats.FirstOrDefault(s => s.ContainerId == row.Id) : null);
				if (detailsOf == ContainerWindow.Containers)
					UpdateSelection();
			}
		}

		string RequireContainer() => selectedContainer?.Id ?? throw new ContainerOperationException("Select a container first.");

		Task OnContainers(string verb, Func<ContainerRow, bool> applies, Func<ContainerEngineClient, string, Task> operation) =>
			OnEachAsync(verb, "containers", SelectedContainers().Where(applies).Select(c => c.Id).ToArray(), operation);

		/// <summary>
		/// Runs an operation on each name in turn, as one step for the service. A failure does not stop the others; the footer
		/// then says how many failed and why.
		/// </summary>
		Task<bool> OnEachAsync(string verb, string kind, IReadOnlyList<string> names, Func<ContainerEngineClient, string, Task> operation)
		{
			if (names.Count == 0)
				return Task.FromResult(false);
			return ExecuteAsync(names.Count == 1 ? $"{verb} {names[0]}..." : $"{verb} {names.Count} {kind}...", async r => {
				var errors = new List<string>();
				foreach (var name in names) {
					try {
						await operation(r, name).ConfigureAwait(false);
					} catch (ContainerOperationException ex) {
						errors.Add(ex.Message);
					}
				}
				if (errors.Count > 0)
					throw new ContainerOperationException(names.Count == 1 ? errors[0] : $"{errors.Count} of {names.Count} {kind} failed: {string.Join("; ", errors)}");
			});
		}

		Task<bool> ConfirmAsync(string question) =>
			extensibility.Shell().ShowPromptAsync(question, PromptOptions.OKCancel, CancellationToken.None);

		/// <summary>"web" or "3 containers (web, db, cache)", for a question.</summary>
		internal static string NameThem(string kind, IReadOnlyList<string> names)
		{
			const int shown = 10;
			return names.Count == 1 ? names[0]
				: $"{names.Count} {kind} ({string.Join(", ", names.Take(shown))}{(names.Count > shown ? ", ..." : "")})";
		}

		async Task DeleteContainersAsync()
		{
			var ids = SelectedContainers().Select(c => c.Id).ToArray();
			if (ids.Length > 1 && !await ConfirmAsync($"Delete {NameThem("containers", ids)}?").ConfigureAwait(false))
				return;
			await OnEachAsync("Deleting", "containers", ids, (r, id) => r.DeleteAsync(id)).ConfigureAwait(false);
		}

		/// <summary>The published ports a browser can open.</summary>
		internal static IReadOnlyList<PortMapping> WebPorts(ContainerRow c) =>
			c.Ports.Where(p => string.Equals(p.Protocol, "tcp", StringComparison.OrdinalIgnoreCase)).ToList();

		internal static string WebAddress(PortMapping port, string? publishedHost = null)
		{
			// A port published on every address is reached through this computer's own name.
			var host = publishedHost ?? (port.HostAddress is "" or "0.0.0.0" or "::" or "[::]" or "127.0.0.1" ? "localhost"
				: port.HostAddress.Contains(':') && !port.HostAddress.StartsWith('[') ? "[" + port.HostAddress + "]" : port.HostAddress);
			return $"{(port.ContainerPort is 443 or 8443 ? "https" : "http")}://{host}:{port.HostPort}/";
		}

		async Task OpenInBrowserAsync()
		{
			var container = selectedContainer ?? throw new ContainerOperationException("Select a container first.");
			var ports = WebPorts(container);
			if (ports.Count == 0)
				throw new ContainerOperationException(container.Id + " publishes no port.");
			var port = ports[0];
			if (ports.Count > 1) {
				var form = new FormData(new[] { ("Port (" + string.Join(", ", ports.Select(p => p.HostPort)) + ")", port.HostPort.ToString()) });
				if (!await ShowFormAsync(form, "Open in Browser").ConfigureAwait(false))
					return;
				port = ports.FirstOrDefault(p => p.HostPort.ToString() == form.Values[0])
					?? throw new ContainerOperationException($"{container.Id} does not publish port {form.Values[0]}.");
			}
			using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(WebAddress(port, Service.State.PublishedHost)) { UseShellExecute = true });
		}

		async Task NewVolumeAsync()
		{
			var form = new FormData(new[] { ("Name", ""), ("Size (10G, optional)", "") }, hidden: Service.State.RunFeatures.Contains(RunFeature.VolumeSize) ? null : [1]);
			if (!await ShowFormAsync(form, "New Volume").ConfigureAwait(false))
				return;
			var v = form.Values;
			await ExecuteAsync($"Creating volume {v[0]}...", r => r.CreateVolumeAsync(v[0], v[1])).ConfigureAwait(false);
		}

		async Task DeleteVolumesAsync()
		{
			var names = SelectedVolumes().Select(v => v.Name).ToArray();
			if (names.Length == 0 || !await ConfirmAsync($"Delete {NameThem("volumes", names)}? The data in {(names.Length == 1 ? "it" : "them")} is lost.").ConfigureAwait(false))
				return;
			await OnEachAsync("Deleting", "volumes", names, (r, name) => r.DeleteVolumeAsync(name)).ConfigureAwait(false);
		}

		async Task NewNetworkAsync()
		{
			var form = new FormData(new[] { ("Name", ""), ("Subnet (optional)", "") }, hidden: Service.State.RunFeatures.Contains(RunFeature.Subnet) ? null : [1]);
			if (!await ShowFormAsync(form, "New Network").ConfigureAwait(false))
				return;
			var v = form.Values;
			await ExecuteAsync($"Creating network {v[0]}...", r => r.CreateNetworkAsync(v[0], v[1])).ConfigureAwait(false);
		}

		async Task DeleteNetworksAsync()
		{
			var names = SelectedNetworks().Where(n => !n.BuiltIn).Select(n => n.Name).ToArray();
			if (names.Length == 0 || !await ConfirmAsync($"Delete {NameThem("networks", names)}?").ConfigureAwait(false))
				return;
			await OnEachAsync("Deleting", "networks", names, (r, name) => r.DeleteNetworkAsync(name)).ConfigureAwait(false);
		}

		internal string CleanUpQuestion(ResourceKind target)
		{
			switch (target) {
				case ResourceKind.Containers:
					// A Docker-style prune also takes containers that were created but never started.
					var idle = Service.Containers.Where(c => c.Status is ContainerStatus.Stopped or ContainerStatus.Created).Select(c => c.Id).ToArray();
					return idle.Length == 0 ? "Delete all containers that are not running? There are none now."
						: $"Delete all containers that are not running: {NameThem("containers", idle)}? Their files are lost.";
				case ResourceKind.Images:
					return "Delete every image that no container uses? Images you still need have to be pulled or built again.";
				case ResourceKind.Volumes:
					return "Delete every volume that no container uses? The data in them is lost.";
				default:
					return "Delete every network that no container uses?";
			}
		}

		async Task CleanUpAsync(ResourceKind target)
		{
			if (!await ConfirmAsync(CleanUpQuestion(target)).ConfigureAwait(false))
				return;
			await ExecuteAsync($"Cleaning up {target.ToString().ToLowerInvariant()}...", r => r.PruneAsync(target)).ConfigureAwait(false);
		}

		async Task AttachDebuggerAsync()
		{
			string id = RequireContainer();
			void Say(string text)
			{
				Footer = text;
				FooterIsError = false;
			}
			bool attached = await new ContainerDebugging(new DebuggerShell(extensibility), Service.Engine).AttachAsync(id, Say, CancellationToken.None).ConfigureAwait(false);
			Say(attached ? $"The debugger is attached to {id}. Stop Debugging leaves it running." : "");
		}

		Task OpenTerminalAsync(bool logs)
		{
			return actions.OpenTerminalAsync(RequireContainer(), logs);
		}

		async Task InspectAsync()
		{
			var id = RequireContainer();
			var json = await Service.Engine.InspectAsync(id).ConfigureAwait(false);
			await extensibility.Shell().ShowDialogAsync(
				new RemoteUserControl(new InspectData(json), ContainerXaml.Load("InspectView.xaml")), "Inspect " + id, DialogOption.Close, CancellationToken.None);
		}

		async Task RunDialogAsync()
		{
			if (await actions.AskNewContainerAsync(selectedImage?.Reference ?? "").ConfigureAwait(false) is not { } options)
				return;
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
				("Environment (K=V, ...)", ""), ("Volumes (host:container, ...)", ""), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""), ("Network", ""),
			}, v => Service.Engine.PreviewAsync(ToSpecification(v[1..])),
			(f, index) => FillFromPreset(f, index), HiddenRunFields(Service.State).Select(i => i + 1).ToArray());
			if (!await ShowFormAsync(form, "New Container from Preset").ConfigureAwait(false))
				return;
			var values = form.Values;
			var options = ToSpecification(values[1..]);
			var note = ContainerPresets.Find(values[0])?.Notes ?? "";
			// A failed run (a port in use, an image that cannot be pulled) keeps its error in the footer and advertises nothing.
			if (!await ExecuteAsync($"Creating a container from {options.Image}...", r => r.RunAsync(options)).ConfigureAwait(false))
				return;
			presetNote = note;
			Footer = (Footer.Length > 0 ? Footer + "   |   " : "") + note;
		}

		/// <summary>When the Preset field names a preset, copies its values into the other fields (field 0 is the preset, 1..9 the form; a preset sets no network).</summary>
		internal static void FillFromPreset(FormData form, int changedIndex)
		{
			if (ContainerPresets.Refill(form.Fields.Select(f => f.Value).ToArray(), changedIndex) is not { } values)
				return;
			for (int i = 1; i < values.Length; i++)
				form.Fields[i].Value = values[i];
		}

		/// <summary>The fields of the New Container form, 0 for the image, that the engine takes nothing for.</summary>
		internal static int[] HiddenRunFields(EngineState state) =>
			new[] { (5, RunFeature.Cpus), (6, RunFeature.Memory), (8, RunFeature.Network) }.Where(f => !state.RunFeatures.Contains(f.Item2)).Select(f => f.Item1).ToArray();

		internal static ContainerSpecification ToSpecification(string[] v) => new ContainerSpecification(v[0]) {
			Name = v[1].Length > 0 ? v[1] : null,
			Ports = FormData.Split(v[2]),
			Environment = CliArguments.ParseEnvironment(FormData.Split(v[3])),
			Volumes = FormData.Split(v[4]),
			Cpus = int.TryParse(v[5], out var cpus) ? cpus : null,
			Memory = v[6].Length > 0 ? v[6] : null,
			Command = v[7].Length > 0 ? v[7].Split(' ', StringSplitOptions.RemoveEmptyEntries) : Array.Empty<string>(),
			Network = v.Length > 8 && v[8].Length > 0 ? v[8] : null,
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
			if (await actions.AskBuildAsync(contextDirectory).ConfigureAwait(false) is not { } options)
				return;
			await ExecuteAsync($"Building {options.Tag}...", r => r.BuildAsync(options)).ConfigureAwait(false);
		}

		async Task DeleteImagesAsync()
		{
			var references = SelectedImages().Select(i => i.Reference).ToArray();
			if (references.Length == 0 || !await ConfirmAsync($"Delete {(references.Length == 1 ? "image " : "")}{NameThem("images", references)}?").ConfigureAwait(false))
				return;
			await OnEachAsync("Deleting", "images", references, (r, reference) => r.DeleteImageAsync(reference)).ConfigureAwait(false);
		}

		Task<bool> ShowFormAsync(FormData form, string title) => actions.ShowFormAsync(form, title);

		/// <summary>Runs one operation and says so in the footer until the refresh after it: a pull or a build can take minutes.</summary>
		Task<bool> ExecuteAsync(string progress, Func<ContainerEngineClient, Task> operation)
		{
			Footer = progress;
			FooterIsError = false;
			return Service.ExecuteAsync(operation);
		}

		public void Dispose()
		{
			SetSampling(false);
			Service.Changed -= OnServiceChanged;
			lock (renderLock) {
				disposed = true;
				if (selection != null)
					selection.Changed -= OnServiceChanged;
			}
		}
	}

	/// <summary>An engine in the list to choose from.</summary>
	public sealed class EngineRow(ContainerEngine engine) : NotifyPropertyChangedObject
	{
		internal ContainerEngine Engine => engine;
		public string Name => engine.Name;
		public string Detail => engine.Detail ?? engine.Name;
	}

	/// <summary>What an engine can do, for the views to show nothing else. Without a state, before the first answer, it is everything.</summary>
	public sealed class EngineSupport : NotifyPropertyChangedObject
	{
		readonly EngineState? state;

		internal EngineSupport(EngineState? state) => this.state = state;

		bool Can(OperationKind operation) => state == null || state.Operations.Contains(operation);
		bool Can(CommandKind command) => state == null || state.Commands.Contains(command);

		/// <summary>Whether this is what the state says.</summary>
		internal bool Of(EngineState other) => state != null && state.Operations.SequenceEqual(other.Operations) && state.Commands.SequenceEqual(other.Commands)
			&& state.Resources.SequenceEqual(other.Resources);

		public bool Run => Can(OperationKind.RunContainer);
		public bool Start => Can(OperationKind.StartContainer);
		public bool Stop => Can(OperationKind.StopContainer);
		public bool Kill => Can(OperationKind.KillContainer);
		public bool Delete => Can(OperationKind.DeleteContainer);
		public bool Inspect => Can(OperationKind.InspectContainer);
		public bool Shell => Can(CommandKind.Shell);
		public bool Logs => Can(CommandKind.Logs);
		public bool Attach => state == null || ContainerDebugging.CanAttach(state);
		public bool PullImage => Can(OperationKind.PullImage);
		public bool BuildImage => Can(OperationKind.BuildImage);
		public bool DeleteImage => Can(OperationKind.DeleteImage);
		public bool CreateVolume => Can(OperationKind.CreateVolume);
		public bool DeleteVolume => Can(OperationKind.DeleteVolume);
		public bool CreateNetwork => Can(OperationKind.CreateNetwork);
		public bool DeleteNetwork => Can(OperationKind.DeleteNetwork);
		public bool Prune => Can(OperationKind.Prune);
		public bool StopService => Can(OperationKind.StopEngine);
	}

	/// <summary>A row of a list that takes several selected rows: the view binds each list item's selection to it.</summary>
	public abstract class SelectableRow : NotifyPropertyChangedObject
	{
		bool isSelected;
		internal Action? SelectionChanged { get; init; }
		public bool IsSelected {
			get => isSelected;
			set { if (SetProperty(ref isSelected, value)) SelectionChanged?.Invoke(); }
		}
	}

	public sealed class VolumeRow : SelectableRow
	{
		internal VolumeRow(VolumeResource v) => Info = v;
		internal VolumeResource Info { get; }
		public string Name => Info.Name;
		public string Driver => Info.Driver ?? "";
		public string SizeText => Info.CapacityBytes is { } b ? ContainersData.FormatSize(b) : "";
		public string Source => Info.Location ?? "";
	}

	public sealed class NetworkRow : SelectableRow
	{
		internal NetworkRow(NetworkResource n) => Info = n;
		internal NetworkResource Info { get; }
		public string Name => Info.Name;
		public string Mode => Info.Driver ?? "";
		public string Subnet => Info.Subnet ?? "";
		public string Gateway => Info.Gateway ?? "";
		public bool BuiltIn => Info.BuiltIn;
	}

	public sealed class DiskRow : NotifyPropertyChangedObject
	{
		int total, active;
		string sizeText = "", reclaimableText = "";
		internal DiskRow(DiskUsageLine d) { Kind = d.Kind; Update(d); }
		internal void Update(DiskUsageLine d)
		{
			SetProperty(ref total, d.Total, nameof(Total));
			SetProperty(ref active, d.Active, nameof(Active));
			SetProperty(ref sizeText, ContainersData.FormatSize(d.SizeBytes), nameof(SizeText));
			SetProperty(ref reclaimableText, ContainersData.FormatSize(d.ReclaimableBytes), nameof(ReclaimableText));
		}
		internal ResourceKind Kind { get; }
		public string Name => Kind.ToString();
		public int Total => total;
		public int Active => active;
		public string SizeText => sizeText;
		public string ReclaimableText => reclaimableText;
	}

	public sealed class EngineFactRow(string name, string value) : NotifyPropertyChangedObject
	{
		public string Name => name;
		public string Value => value;
	}

	public sealed class ContainerRow : SelectableRow
	{
		string cpuUse = "", memoryUse = "", networkUse = "", processes = "";
		string image = "", state = "", address = "", portsText = "", cpus = "", memory = "";
		internal ContainerRow(ContainerResource c) { Id = c.Id; Update(c); }
		internal void Update(ContainerResource c)
		{
			StateValue = c.Status;
			SetProperty(ref image, c.Image, nameof(Image));
			SetProperty(ref state, c.Status.ToString(), nameof(State));
			SetProperty(ref address, c.Address ?? "", nameof(Address));
			SetProperty(ref portsText, string.Join(", ", c.Ports), nameof(PortsText));
			SetProperty(ref cpus, c.Cpus?.ToString() ?? "", nameof(Cpus));
			SetProperty(ref memory, c.MemoryBytes is { } m ? $"{m / 1048576} MB" : "", nameof(Memory));
			Ports = c.Ports;
			if (c.Status != ContainerStatus.Running)
				Update((StatisticsSample?)null);
		}
		internal void Update(StatisticsSample? s)
		{
			SetProperty(ref cpuUse, s?.CpuPercent is { } p ? p.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%" : "", nameof(CpuUse));
			SetProperty(ref memoryUse, s?.MemoryBytes is { } used
				? ContainersData.FormatSize(used) + (s.MemoryLimitBytes is { } limit ? " / " + ContainersData.FormatSize(limit) : "") : "", nameof(MemoryUse));
			networkUse = s is { NetworkReceivedBytes: { } received, NetworkSentBytes: { } sent }
				? $"{ContainersData.FormatSize(received)} received, {ContainersData.FormatSize(sent)} sent" : "";
			processes = s?.Processes?.ToString() ?? "";
		}
		internal IReadOnlyList<PortMapping> Ports { get; private set; } = [];
		/// <summary>The CPU in use now; empty while the container does not run. <see cref="Cpus"/> is its limit.</summary>
		public string CpuUse => cpuUse;
		public string MemoryUse => memoryUse;
		internal string NetworkUse => networkUse;
		internal string Processes => processes;
		public string Id { get; }
		public string Image => image;
		public string State => state;
		internal ContainerStatus StateValue { get; private set; }
		public string Address => address;
		public string PortsText => portsText;
		public string Cpus => cpus;
		public string Memory => memory;
	}

	public sealed class ImageRow : SelectableRow
	{
		string digest = "", sizeText = "";
		internal ImageRow(ImageResource i) { Reference = i.Reference; Update(i); }
		internal void Update(ImageResource i)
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
		readonly Func<string[], Task<string>>? preview;
		readonly IReadOnlyList<int> hidden;
		int previews;
		readonly Action<FormData, int>? fieldChanged;
		string previewText = "";

		/// <param name="fieldChanged">Called with the index of the field the user changed, so a form can refill other fields.</param>
		/// <param name="hidden">The indexes of fields that are not shown; their values count as they are.</param>
		public FormData(IReadOnlyList<(string Label, string Initial)> fields, Func<string[], Task<string>>? preview = null, Action<FormData, int>? fieldChanged = null, IReadOnlyList<int>? hidden = null)
		{
			this.hidden = hidden ?? [];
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
		bool Visible(int i) => i < Fields.Count && !hidden.Contains(i);
		void Set(int i, string value) { if (i < Fields.Count) Fields[i].Value = value; }

		public string Label0 => Label(Fields, 0);
		public string Value0 { get => Value(Fields, 0); set => Set(0, value); }
		public bool Visible0 => Visible(0);
		public string Label1 => Label(Fields, 1);
		public string Value1 { get => Value(Fields, 1); set => Set(1, value); }
		public bool Visible1 => Visible(1);
		public string Label2 => Label(Fields, 2);
		public string Value2 { get => Value(Fields, 2); set => Set(2, value); }
		public bool Visible2 => Visible(2);
		public string Label3 => Label(Fields, 3);
		public string Value3 { get => Value(Fields, 3); set => Set(3, value); }
		public bool Visible3 => Visible(3);
		public string Label4 => Label(Fields, 4);
		public string Value4 { get => Value(Fields, 4); set => Set(4, value); }
		public bool Visible4 => Visible(4);
		public string Label5 => Label(Fields, 5);
		public string Value5 { get => Value(Fields, 5); set => Set(5, value); }
		public bool Visible5 => Visible(5);
		public string Label6 => Label(Fields, 6);
		public string Value6 { get => Value(Fields, 6); set => Set(6, value); }
		public bool Visible6 => Visible(6);
		public string Label7 => Label(Fields, 7);
		public string Value7 { get => Value(Fields, 7); set => Set(7, value); }
		public bool Visible7 => Visible(7);
		public string Label8 => Label(Fields, 8);
		public string Value8 { get => Value(Fields, 8); set => Set(8, value); }
		public bool Visible8 => Visible(8);
		public string Label9 => Label(Fields, 9);
		public string Value9 { get => Value(Fields, 9); set => Set(9, value); }
		public bool Visible9 => Visible(9);
		public bool HasPreview => preview != null;
		public string Preview { get => previewText; private set => SetProperty(ref previewText, value); }

		public string[] Values => Fields.Select(f => f.Value.Trim()).ToArray();

		async void UpdatePreview()
		{
			if (preview == null)
				return;
			int number = Interlocked.Increment(ref previews);
			string text;
			try {
				text = await preview(Values).ConfigureAwait(false);
			} catch (Exception ex) {
				text = ex.Message;
			}
			// The engine may answer for an earlier text later.
			if (number == Volatile.Read(ref previews))
				Preview = text;
		}

		/// <summary>Splits a comma-separated field into trimmed, non-empty entries. "\," is a comma inside an entry.</summary>
		public static string[] Split(string value) =>
			System.Text.RegularExpressions.Regex.Split(value, @"(?<!\\),").Select(e => e.Replace("\\,", ",").Trim()).Where(e => e.Length > 0).ToArray();

		/// <summary>The field that <see cref="Split"/> takes apart into these entries.</summary>
		public static string Join(IEnumerable<string> entries) => string.Join(", ", entries.Select(e => e.Replace(",", "\\,") + (e.EndsWith('\\') ? " " : "")));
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
