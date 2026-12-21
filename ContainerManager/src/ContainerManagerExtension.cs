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
	/// The Containers window: an icon tool bar for the shown tab, an info bar when the container service needs attention,
	/// lists of containers (with their CPU and memory use), images, volumes, networks and the disk usage, each with a context
	/// menu, and a details panel for the selection. It runs the container CLI (or the WSL SDK) here, in the add-in host.
	/// </summary>
	[Contribution]
	public sealed class ContainersToolWindow : ToolWindow
	{
		ContainersData? data;
		bool shown;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Containers") {
			Placement = ToolWindowPlacement.Bottom,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data?.Dispose();
			data = new ContainersData(Extensibility, ContainerService.Default);
			data.SetSampling(shown);
			_ = data.Service.RefreshAsync();
			return Task.FromResult(new RemoteUserControl(data, ContainerXaml.Load("ContainersView.xaml")));
		}

		// CPU and memory are only measured while somebody can see them.
		public override Task OnShowAsync(CancellationToken cancellationToken)
		{
			shown = true;
			data?.SetSampling(true);
			return Task.CompletedTask;
		}

		public override Task OnHideAsync(CancellationToken cancellationToken)
		{
			shown = false;
			data?.SetSampling(false);
			return Task.CompletedTask;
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
		static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(3);
		CancellationTokenSource? sampling;
		VolumeRow? selectedVolume;
		NetworkRow? selectedNetwork;
		DiskRow? selectedDisk;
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
			// With several containers selected, each command takes those it applies to.
			Start = Command(() => OnContainers("Starting", CanStart, (r, id) => r.StartAsync(id)), () => SelectedContainers().Any(CanStart));
			Stop = Command(() => OnContainers("Stopping", IsRunning, (r, id) => r.StopAsync(id)), () => SelectedContainers().Any(IsRunning));
			Kill = Command(() => OnContainers("Killing", IsRunning, (r, id) => r.KillAsync(id)), () => SelectedContainers().Any(IsRunning));
			Delete = Command(DeleteContainersAsync, () => SelectedContainers().Count > 0);
			OpenInBrowser = Command(OpenInBrowserAsync, () => selectedContainer is { StateValue: ContainerState.Running } c && WebPorts(c).Count > 0);
			Shell = Command(() => OpenTerminalAsync(logs: false), () => selectedContainer is { StateValue: ContainerState.Running });
			Logs = Command(() => OpenTerminalAsync(logs: true), () => selectedContainer != null);
			Inspect = Command(InspectAsync, () => selectedContainer != null);
			PullImage = Command(PullAsync, () => ServiceRunning);
			BuildImage = Command(BuildAsync, () => ServiceRunning);
			DeleteImage = Command(DeleteImagesAsync, () => SelectedImages().Count > 0);
			NewVolume = Command(NewVolumeAsync, () => ServiceRunning);
			DeleteVolume = Command(DeleteVolumesAsync, () => SelectedVolumes().Count > 0);
			NewNetwork = Command(NewNetworkAsync, () => ServiceRunning);
			DeleteNetwork = Command(DeleteNetworksAsync, () => SelectedNetworks().Any(n => !n.BuiltIn));
			CleanUp = Command(CleanUpAsync, () => ServiceRunning && CleanUpTarget != null);
			StartService = Command(() => ExecuteAsync("Starting the container service...", r => r.StartSystemAsync()), () => Service.Status.Available && !Service.Status.ServiceRunning);
			StopService = Command(() => ExecuteAsync("Stopping the container service...", r => r.StopSystemAsync()), () => ServiceRunning);
			Service.Changed += OnServiceChanged;
			Render();
		}

		internal ContainerService Service { get; }

		bool ServiceRunning => Service.Status.Available && Service.Status.ServiceRunning;

		public ObservableCollection<ContainerRow> Containers { get; } = new();
		public ObservableCollection<ImageRow> Images { get; } = new();
		public ObservableCollection<VolumeRow> Volumes { get; } = new();
		public ObservableCollection<NetworkRow> Networks { get; } = new();
		public ObservableCollection<DiskRow> DiskUsage { get; } = new();

		public ContainerRow? SelectedContainer {
			get => selectedContainer;
			set { if (SetProperty(ref selectedContainer, value)) SelectionChanged(); }
		}

		public ImageRow? SelectedImage {
			get => selectedImage;
			set { if (SetProperty(ref selectedImage, value)) SelectionChanged(); }
		}

		public VolumeRow? SelectedVolume {
			get => selectedVolume;
			set { if (SetProperty(ref selectedVolume, value)) SelectionChanged(); }
		}

		public NetworkRow? SelectedNetwork {
			get => selectedNetwork;
			set { if (SetProperty(ref selectedNetwork, value)) SelectionChanged(); }
		}

		public DiskRow? SelectedDisk {
			get => selectedDisk;
			set { if (SetProperty(ref selectedDisk, value)) SelectionChanged(); }
		}

		const int ContainersTab = 0, ImagesTab = 1, VolumesTab = 2, NetworksTab = 3, DiskTab = 4;

		/// <summary>0: Containers, 1: Images, 2: Volumes, 3: Networks, 4: Disk usage.</summary>
		public int SelectedTab {
			get => selectedTab;
			set {
				if (!SetProperty(ref selectedTab, value))
					return;
				foreach (var name in new[] { nameof(ShowsContainers), nameof(ShowsImages), nameof(ShowsNewContainer), nameof(ShowsVolumes), nameof(ShowsNetworks) })
					RaiseNotifyPropertyChangedEvent(name);
				// Render, not only the selection: the footer carries the volume and network errors on their own tabs.
				Render();
				// The report takes longer than the lists, so refreshes include it only while it is shown.
				Service.IncludeDiskUsage = value == DiskTab;
				if (value == DiskTab)
					_ = Refresh.ExecuteAsync(null, CancellationToken.None);
			}
		}

		// The tool bar shows the buttons of the current tab.
		public bool ShowsContainers => selectedTab == ContainersTab;
		public bool ShowsImages => selectedTab == ImagesTab;
		/// <summary>New Container starts from the image selected on the Images tab.</summary>
		public bool ShowsNewContainer => selectedTab is ContainersTab or ImagesTab;
		public bool ShowsVolumes => selectedTab == VolumesTab;
		public bool ShowsNetworks => selectedTab == NetworksTab;
		public bool SupportsDiskUsage => Service.Runtime.SupportsDiskUsage;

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
		public AsyncCommand OpenInBrowser { get; }
		public AsyncCommand Shell { get; }
		public AsyncCommand Logs { get; }
		public AsyncCommand Inspect { get; }
		public AsyncCommand PullImage { get; }
		public AsyncCommand BuildImage { get; }
		public AsyncCommand DeleteImage { get; }
		public AsyncCommand NewVolume { get; }
		public AsyncCommand DeleteVolume { get; }
		public AsyncCommand NewNetwork { get; }
		public AsyncCommand DeleteNetwork { get; }
		public AsyncCommand CleanUp { get; }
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
			Details = selectedTab switch {
				ImagesTab => DescribeMany("images", SelectedImages(), i => i.Reference) ?? DescribeImage(selectedImage),
				VolumesTab => DescribeMany("volumes", SelectedVolumes(), v => v.Name) ?? DescribeVolume(selectedVolume),
				NetworksTab => DescribeMany("networks", SelectedNetworks(), n => n.Name) ?? DescribeNetwork(selectedNetwork),
				DiskTab => DescribeDisk(selectedDisk),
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

		static bool IsRunning(ContainerRow c) => c.StateValue == ContainerState.Running;
		static bool CanStart(ContainerRow c) => c.StateValue is ContainerState.Stopped or ContainerState.Created or ContainerState.Unknown;

		static string? DescribeMany<T>(string kind, IReadOnlyList<T> rows, Func<T, string> name) =>
			rows.Count > 1 ? $"{rows.Count} {kind} selected\n\n" + string.Join('\n', rows.Select(name)) : null;

		internal static string DescribeContainer(ContainerRow? c) => c == null ? "Select a container to see its details." :
			$"{c.Id}\n\nState: {c.State}\nImage: {c.Image}\nAddress: {Or(c.Address)}\nPorts: {Or(c.PortsText)}\nCPUs: {Or(c.Cpus)}\nMemory: {Or(c.Memory)}"
			+ (c.CpuUse.Length > 0 ? $"\n\nCPU use: {c.CpuUse}\nMemory use: {c.MemoryUse}\nNetwork: {Or(c.NetworkUse)}\nProcesses: {Or(c.Processes)}" : "");

		internal static string DescribeImage(ImageRow? i) => i == null ? "Select an image to see its details." :
			$"{i.Reference}\n\nDigest: {Or(i.Digest)}\nSize: {Or(i.SizeText)}";

		internal static string DescribeVolume(VolumeRow? v) => v == null ? "Select a volume to see its details." :
			$"{v.Name}\n\nDriver: {Or(v.Driver)}\nCapacity: {Or(v.SizeText)}\nStored in: {Or(v.Source)}";

		internal static string DescribeNetwork(NetworkRow? n) => n == null ? "Select a network to see its details." :
			$"{n.Name}\n\nMode: {Or(n.Mode)}\nSubnet: {Or(n.Subnet)}\nGateway: {Or(n.Gateway)}" + (n.BuiltIn ? "\n\nBuilt in: it cannot be deleted." : "");

		internal static string DescribeDisk(DiskRow? d) => d == null ? "Select a line to see what a clean-up can free." :
			$"{d.Name}\n\nTotal: {d.Total}\nIn use: {d.Active}\nSize: {d.SizeText}\nCan be freed: {d.ReclaimableText}";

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
					if (!Containers.Any(row => row.Id == c.Id)) Containers.Add(new ContainerRow(c) { SelectionChanged = SelectionChanged });
				foreach (var row in Images.ToArray()) {
					var current = Service.Images.FirstOrDefault(i => i.Reference == row.Reference);
					if (current == null) Images.Remove(row); else row.Update(current);
				}
				foreach (var i in Service.Images)
					if (!Images.Any(row => row.Reference == i.Reference)) Images.Add(new ImageRow(i) { SelectionChanged = SelectionChanged });
				Replace(Volumes, Service.Volumes, (row, v) => row.Info == v, v => new VolumeRow(v) { SelectionChanged = SelectionChanged });
				Replace(Networks, Service.Networks, (row, n) => row.Info == n, n => new NetworkRow(n) { SelectionChanged = SelectionChanged });
				foreach (var row in DiskUsage.ToArray()) {
					var current = Service.DiskUsage.FirstOrDefault(d => d.Kind == row.Kind);
					if (current == null) DiskUsage.Remove(row); else row.Update(current);
				}
				foreach (var d in Service.DiskUsage)
					if (!DiskUsage.Any(row => row.Kind == d.Kind)) DiskUsage.Add(new DiskRow(d));

				// A tool without volumes or networks only matters on those tabs.
				var error = Service.LastError ?? (selectedTab is VolumesTab or NetworksTab or DiskTab ? Service.ResourceError : null);
				if (error != null) {
					ShowError(error);
				} else {
					int running = Service.Containers.Count(c => c.State == ContainerState.Running);
					Footer = s.Available ? $"{s.Version}   |   {Service.Containers.Count} containers ({running} running), {Service.Images.Count} images"
						+ (presetNote.Length > 0 ? "   |   " + presetNote : "") : "";
					FooterIsError = false;
				}
				SelectionChanged();
			}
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
					if (selectedTab == ContainersTab) {
						try {
							ApplyStats(await Service.SampleStatsAsync(ct).ConfigureAwait(false));
						} catch (Exception ex) when (ex is not OperationCanceledException) {
							// The next sample may succeed; the lists report a tool that is really broken.
							ApplyStats(Array.Empty<ContainerStats>());
						}
					}
					await Task.Delay(SampleInterval, ct).ConfigureAwait(false);
				}
			} catch (OperationCanceledException) { }
		}

		internal void ApplyStats(IReadOnlyList<ContainerStats> stats)
		{
			lock (renderLock) {
				foreach (var row in Containers)
					row.Update(row.StateValue == ContainerState.Running ? stats.FirstOrDefault(s => s.Id == row.Id) : null);
				if (selectedTab == ContainersTab)
					SelectionChanged();
			}
		}

		string RequireContainer() => selectedContainer?.Id ?? throw new ContainerOperationException("Select a container first.");

		Task OnContainers(string verb, Func<ContainerRow, bool> applies, Func<IContainerRuntime, string, Task> operation) =>
			OnEachAsync(verb, "containers", SelectedContainers().Where(applies).Select(c => c.Id).ToArray(), operation);

		/// <summary>
		/// Runs an operation on each name in turn, as one step for the service. A failure does not stop the others; the footer
		/// then says how many failed and why.
		/// </summary>
		Task<bool> OnEachAsync(string verb, string kind, IReadOnlyList<string> names, Func<IContainerRuntime, string, Task> operation)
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
		internal static IReadOnlyList<PublishedPort> WebPorts(ContainerRow c) =>
			c.Ports.Where(p => string.Equals(p.Protocol, "tcp", StringComparison.OrdinalIgnoreCase)).ToList();

		internal static string WebAddress(PublishedPort port)
		{
			// A port published on every address is reached through this computer's own name.
			var host = port.HostAddress is "" or "0.0.0.0" or "::" or "[::]" or "127.0.0.1" ? "localhost"
				: port.HostAddress.Contains(':') && !port.HostAddress.StartsWith('[') ? "[" + port.HostAddress + "]" : port.HostAddress;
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
			using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(WebAddress(port)) { UseShellExecute = true });
		}

		async Task NewVolumeAsync()
		{
			var form = new FormData(new[] { ("Name", ""), ("Size (10G, optional)", "") });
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
			var form = new FormData(new[] { ("Name", ""), ("Subnet (optional)", "") });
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

		/// <summary>What Clean Up removes on the shown tab; on the disk usage tab, the selected line's kind.</summary>
		internal PruneTarget? CleanUpTarget => selectedTab switch {
			ContainersTab => PruneTarget.Containers,
			ImagesTab => PruneTarget.Images,
			VolumesTab => PruneTarget.Volumes,
			NetworksTab => PruneTarget.Networks,
			_ => selectedDisk?.Kind,
		};

		internal string CleanUpQuestion(PruneTarget target)
		{
			switch (target) {
				case PruneTarget.Containers:
					// A Docker-style prune also takes containers that were created but never started.
					var idle = Service.Containers.Where(c => c.State is ContainerState.Stopped or ContainerState.Created).Select(c => c.Id).ToArray();
					return idle.Length == 0 ? "Delete all containers that are not running? There are none now."
						: $"Delete all containers that are not running: {NameThem("containers", idle)}? Their files are lost.";
				case PruneTarget.Images:
					return "Delete every image that no container uses? Images you still need have to be pulled or built again.";
				case PruneTarget.Volumes:
					return "Delete every volume that no container uses? The data in them is lost.";
				default:
					return "Delete every network that no container uses?";
			}
		}

		async Task CleanUpAsync()
		{
			if (CleanUpTarget is not { } target || !await ConfirmAsync(CleanUpQuestion(target)).ConfigureAwait(false))
				return;
			await ExecuteAsync($"Cleaning up {target.ToString().ToLowerInvariant()}...", r => r.PruneAsync(target)).ConfigureAwait(false);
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
				("Volumes (host:container, ...)", ""), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""), ("Network", ""),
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
				("Environment (K=V, ...)", ""), ("Volumes (host:container, ...)", ""), ("CPUs", ""), ("Memory (1G)", ""), ("Command", ""), ("Network", ""),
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

		/// <summary>When the Preset field names a preset, copies its values into the other fields (field 0 is the preset, 1..9 the form; a preset sets no network).</summary>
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
			var form = new FormData(new[] { ("Context directory", contextDirectory), ("Tag", ""), ("Containerfile (optional)", "") });
			if (!await ShowFormAsync(form, "Build Image").ConfigureAwait(false))
				return;
			var v = form.Values;
			var options = new BuildOptions(v[0], v[1], v[2].Length > 0 ? v[2] : null);
			await ExecuteAsync($"Building {options.Tag}...", r => r.BuildAsync(options)).ConfigureAwait(false);
		}

		async Task DeleteImagesAsync()
		{
			var references = SelectedImages().Select(i => i.Reference).ToArray();
			if (references.Length == 0 || !await ConfirmAsync($"Delete {(references.Length == 1 ? "image " : "")}{NameThem("images", references)}?").ConfigureAwait(false))
				return;
			await OnEachAsync("Deleting", "images", references, (r, reference) => r.DeleteImageAsync(reference)).ConfigureAwait(false);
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

		public void Dispose()
		{
			SetSampling(false);
			Service.Changed -= OnServiceChanged;
		}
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
		internal VolumeRow(VolumeInfo v) => Info = v;
		internal VolumeInfo Info { get; }
		public string Name => Info.Name;
		public string Driver => Info.Driver ?? "";
		public string SizeText => Info.SizeBytes is { } b ? ContainersData.FormatSize(b) : "";
		public string Source => Info.Source ?? "";
	}

	public sealed class NetworkRow : SelectableRow
	{
		internal NetworkRow(NetworkInfo n) => Info = n;
		internal NetworkInfo Info { get; }
		public string Name => Info.Name;
		public string Mode => Info.Mode ?? "";
		public string Subnet => Info.Subnet ?? "";
		public string Gateway => Info.Gateway ?? "";
		public bool BuiltIn => Info.BuiltIn;
	}

	public sealed class DiskRow : NotifyPropertyChangedObject
	{
		int total, active;
		string sizeText = "", reclaimableText = "";
		internal DiskRow(DiskUsage d) { Kind = d.Kind; Update(d); }
		internal void Update(DiskUsage d)
		{
			SetProperty(ref total, d.Total, nameof(Total));
			SetProperty(ref active, d.Active, nameof(Active));
			SetProperty(ref sizeText, ContainersData.FormatSize(d.SizeBytes), nameof(SizeText));
			SetProperty(ref reclaimableText, ContainersData.FormatSize(d.ReclaimableBytes), nameof(ReclaimableText));
		}
		internal PruneTarget Kind { get; }
		public string Name => Kind.ToString();
		public int Total => total;
		public int Active => active;
		public string SizeText => sizeText;
		public string ReclaimableText => reclaimableText;
	}

	public sealed class ContainerRow : SelectableRow
	{
		string cpuUse = "", memoryUse = "", networkUse = "", processes = "";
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
			Ports = c.Ports;
			if (c.State != ContainerState.Running)
				Update((ContainerStats?)null);
		}
		internal void Update(ContainerStats? s)
		{
			SetProperty(ref cpuUse, s?.CpuPercent is { } p ? p.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%" : "", nameof(CpuUse));
			SetProperty(ref memoryUse, s?.MemoryBytes is { } used
				? ContainersData.FormatSize(used) + (s.MemoryLimitBytes is { } limit ? " / " + ContainersData.FormatSize(limit) : "") : "", nameof(MemoryUse));
			networkUse = s is { NetworkReceivedBytes: { } received, NetworkSentBytes: { } sent }
				? $"{ContainersData.FormatSize(received)} received, {ContainersData.FormatSize(sent)} sent" : "";
			processes = s?.Processes?.ToString() ?? "";
		}
		internal IReadOnlyList<PublishedPort> Ports { get; private set; } = Array.Empty<PublishedPort>();
		/// <summary>The CPU in use now; empty while the container does not run. <see cref="Cpus"/> is its limit.</summary>
		public string CpuUse => cpuUse;
		public string MemoryUse => memoryUse;
		internal string NetworkUse => networkUse;
		internal string Processes => processes;
		public string Id { get; }
		public string Image => image;
		public string State => state;
		internal ContainerState StateValue { get; private set; }
		public string Address => address;
		public string PortsText => portsText;
		public string Cpus => cpus;
		public string Memory => memory;
	}

	public sealed class ImageRow : SelectableRow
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
