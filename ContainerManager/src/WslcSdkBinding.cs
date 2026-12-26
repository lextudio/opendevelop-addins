using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// <see cref="IWslcSdk"/> over wslcsdk.dll. One session, created on first use and kept for the IDE's lifetime; containers are opened by
	/// name or id for each operation and released straight away. Native calls block, so each runs on the thread pool.
	/// Windows only; written from the header and not yet run against a real WSL (see doc/technotes/container-manager.md).
	/// </summary>
	public sealed class WslcSdkBinding : IWslcSdk, IDisposable
	{
		public const string DefaultSessionName = "opendevelop";

		readonly object gate = new object();
		readonly string preferredName;
		readonly string storageRoot;
		IntPtr session;
		string? sessionName;
		bool stopped;

		/// <param name="storageRoot">Each session keeps its storage in a folder of its own name below this one.</param>
		public WslcSdkBinding(string sessionName = DefaultSessionName, string? storageRoot = null)
		{
			preferredName = sessionName;
			this.storageRoot = storageRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenDevelop", "wslc");
		}

		public string OpenSession() => Native(() => {
			lock (gate) {
				EnsureSession();
				return sessionName!;
			}
		});

		public bool Stopped {
			get {
				lock (gate)
					return stopped;
			}
		}

		public Task TerminateSessionAsync(CancellationToken ct) => Task.Run(() => Native(() => {
			lock (gate) {
				stopped = true;
				if (session == IntPtr.Zero)
					return "";
				try {
					Check(WslcNative.WslcTerminateSession(session));
				} finally {
					WslcNative.WslcReleaseSession(session);
					session = IntPtr.Zero;
					sessionName = null;
				}
				return "";
			}
		}), ct);

		public string? Version {
			get {
				return Native(() => {
					Check(WslcNative.WslcGetVersion(out var v));
					return $"{v.Major}.{v.Minor}.{v.Revision}";
				});
			}
		}

		public IReadOnlyList<string> MissingComponents() => Native(() => {
			Check(WslcNative.WslcGetMissingComponents(out var flags));
			var list = new List<string>();
			if ((flags & 1) != 0) list.Add("Virtual Machine Platform");
			if ((flags & 2) != 0) list.Add("WSL package");
			if ((flags & 4) != 0) list.Add("SDK update");
			return (IReadOnlyList<string>)list;
		});

		public Task StartAsync(string nameOrId, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcStartContainer(c, 0, out var err), err);
			return "";
		});

		public Task StopAsync(string nameOrId, bool kill, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcStopContainer(c, kill ? WslcNative.SignalKill : WslcNative.SignalTerm, kill ? 5u : 10u, out var err), err);
			return "";
		});

		public Task DeleteAsync(string nameOrId, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcDeleteContainer(c, 0, out var err), err);
			return "";
		});

		public Task<string> InspectAsync(string nameOrId, CancellationToken ct) => OnContainer(nameOrId, c => {
			Check(WslcNative.WslcInspectContainer(c, out var data));
			try {
				return Marshal.PtrToStringUTF8(data) ?? "";
			} finally {
				Marshal.FreeCoTaskMem(data);
			}
		});

		public Task<string> RunAsync(ContainerSpecification options, CancellationToken ct) => Task.Run(() => Native(() => {
			if (string.IsNullOrWhiteSpace(options.Image))
				throw new ContainerOperationException("An image is required.");
			var s = EnsureSession();
			// Everything below is only pointed to by the settings until WslcCreateContainer returns: `memory` owns the strings and
			// arrays, and `settings` and `process` are locals of this frame (the SDK keeps &process as the init process).
			using var memory = new NativeMemory();
			Check(WslcNative.WslcInitContainerSettings(memory.Utf8(options.Image), out var settings));
			if (!string.IsNullOrWhiteSpace(options.Name))
				Check(WslcNative.WslcSetContainerSettingsName(ref settings, memory.Utf8(options.Name!)));
			Check(WslcNative.WslcSetContainerSettingsNetworkingMode(ref settings, WslcNative.NetworkingModeBridged));

			var ports = options.Ports.Select(ParsePort).ToArray();
			if (ports.Length > 0)
				Check(WslcNative.WslcSetContainerSettingsPortMappings(ref settings, memory.Array(ports), (uint)ports.Length));
			var volumes = options.Volumes.Select(v => ToNative(ParseVolume(v), memory)).ToArray();
			if (volumes.Length > 0)
				Check(WslcNative.WslcSetContainerSettingsVolumes(ref settings, memory.Array(volumes), (uint)volumes.Length));

			var process = default(WslcNative.ProcessSettings);
			var hasProcess = options.Command.Count > 0 || options.Environment.Count > 0;
			if (hasProcess) {
				Check(WslcNative.WslcInitProcessSettings(out process));
				if (options.Command.Count > 0)
					Check(WslcNative.WslcSetProcessSettingsCmdLine(ref process, memory.Utf8Array(options.Command), (UIntPtr)options.Command.Count));
				// Docker's Env form: "KEY=VALUE" strings, as the command line takes them.
				if (options.Environment.Count > 0)
					Check(WslcNative.WslcSetProcessSettingsEnvVariables(ref process, memory.Utf8Array(options.EnvironmentArguments()), (UIntPtr)options.Environment.Count));
				Check(WslcNative.WslcSetContainerSettingsInitProcess(ref settings, ref process));
			}

			Check(WslcNative.WslcCreateContainer(s, ref settings, out var container, out var err), err);
			try {
				Check(WslcNative.WslcStartContainer(container, 0, out var startErr), startErr);
				var id = new byte[WslcNative.ContainerIdBufferSize];
				Check(WslcNative.WslcGetContainerID(container, id));
				return System.Text.Encoding.ASCII.GetString(id).TrimEnd('\0');
			} finally {
				WslcNative.WslcReleaseContainer(container);
			}
		}), ct);

		public Task PullImageAsync(string reference, CancellationToken ct) => Task.Run(() => Native(() => {
			using var memory = new NativeMemory();
			var options = new WslcNative.PullImageOptions { Uri = memory.Utf8(reference) };
			Check(WslcNative.WslcPullSessionImage(EnsureSession(), ref options, out var err), err);
			return "";
		}), ct);

		public Task DeleteImageAsync(string nameOrId, CancellationToken ct) => Task.Run(() => Native(() => {
			Check(WslcNative.WslcDeleteSessionImage(EnsureSession(), nameOrId, out var err), err);
			return "";
		}), ct);

		public Task<IReadOnlyList<ImageResource>> ListImagesAsync(CancellationToken ct) => Task.Run(() => Native(() => {
			Check(WslcNative.WslcListSessionImages(EnsureSession(), out var images, out var count));
			try {
				var list = new List<ImageResource>();
				for (var i = 0; i < count; i++) {
					var item = IntPtr.Add(images, i * WslcNative.ImageInfoSize);
					var sha = new byte[32];
					Marshal.Copy(IntPtr.Add(item, 256), sha, 0, 32);
					list.Add(new ImageResource(Marshal.PtrToStringUTF8(item) ?? "") {
						Digest = "sha256:" + Convert.ToHexString(sha).ToLowerInvariant(), SizeBytes = Marshal.ReadInt64(item, WslcNative.ImageInfoSizeOffset),
					});
				}
				return (IReadOnlyList<ImageResource>)list;
			} finally {
				Marshal.FreeCoTaskMem(images);
			}
		}), ct);

		public void Dispose()
		{
			lock (gate) {
				if (session != IntPtr.Zero) {
					WslcNative.WslcReleaseSession(session);
					session = IntPtr.Zero;
					sessionName = null;
				}
			}
		}

		// ---- helpers --------------------------------------------------------------------------------------

		/// <summary>
		/// The SDK only creates sessions: a name that is already live (another OpenDevelop, or a CLI still attached to one this
		/// process left) fails with ERROR_ALREADY_EXISTS, so the second choice is a name of this process's own. The CLI reaches
		/// the session by its exact name, which <see cref="OpenSession"/> reports. The session is not persistent: it ends when
		/// the last process holding it lets go.
		/// </summary>
		IntPtr EnsureSession()
		{
			lock (gate) {
				if (session != IntPtr.Zero)
					return session;
				var hr = TryCreateSession(preferredName, out var created, out var error);
				if (hr == WslcNative.AlreadyExists)
					hr = TryCreateSession(UniqueSessionName(preferredName, Environment.ProcessId), out created, out error);
				if (hr < 0)
					throw Failure(hr, error);
				stopped = false;
				return session = created;
			}
		}

		internal static string UniqueSessionName(string preferred, int processId) => $"{preferred}-{processId}";

		int TryCreateSession(string name, out IntPtr created, out string? error)
		{
			var storage = Path.Combine(storageRoot, name);
			try {
				Directory.CreateDirectory(storage);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				throw new ContainerOperationException($"The storage folder of the WSL container session could not be created ({storage}): {ex.Message}");
			}
			using var memory = new NativeMemory(); // WslcInitSessionSettings keeps both pointers until WslcCreateSession returns.
			var hr = WslcNative.WslcInitSessionSettings(memory.Utf16(name), memory.Utf16(storage), out var settings);
			created = IntPtr.Zero;
			var message = IntPtr.Zero;
			if (hr >= 0)
				hr = WslcNative.WslcCreateSession(ref settings, out created, out message);
			error = TakeMessage(message);
			if (hr >= 0)
				sessionName = name;
			return hr;
		}

		Task<T> OnContainer<T>(string nameOrId, Func<IntPtr, T> action) => Task.Run(() => Native(() => {
			Check(WslcNative.WslcOpenContainer(EnsureSession(), nameOrId, out var container, out var err), err);
			try {
				return action(container);
			} finally {
				WslcNative.WslcReleaseContainer(container);
			}
		}));

		/// <summary>A missing or mismatched native library becomes the pad's normal error instead of a crash.</summary>
		static T Native<T>(Func<T> call)
		{
			try {
				return call();
			} catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
				throw new ContainerOperationException("The WSL Containers SDK (wslcsdk.dll) could not be loaded: " + ex.Message);
			}
		}

		/// <summary>Checks an HRESULT; the error message, which the SDK sets only on failure and allocates with CoTaskMemAlloc, is always freed.</summary>
		static void Check(int hr, IntPtr errorMessage = default)
		{
			var text = TakeMessage(errorMessage);
			if (hr < 0)
				throw Failure(hr, text);
		}

		static string? TakeMessage(IntPtr errorMessage)
		{
			if (errorMessage == IntPtr.Zero)
				return null;
			try {
				return Marshal.PtrToStringUni(errorMessage);
			} finally {
				Marshal.FreeCoTaskMem(errorMessage);
			}
		}

		/// <summary>REGDB_E_CLASSNOTREG: the SDK library loads, but WSL has not registered its container service.</summary>
		const int ClassNotRegistered = unchecked((int)0x80040154);

		static ContainerOperationException Failure(int hr, string? text) => hr == ClassNotRegistered
			? new("WSL containers are not installed on this computer. They come with a current WSL on Windows 11: install or update WSL, then try again.") :
			new(string.IsNullOrWhiteSpace(text) ? $"WSL containers call failed (HRESULT 0x{hr:X8})." : $"{text.Trim()} (HRESULT 0x{hr:X8})");

		/// <summary>Parsed form of a port spec, for tests and diagnostics: host port, container port, protocol (0 TCP, 1 UDP).</summary>
		public static (int Host, int Container, int Protocol) ParsePortSpec(string spec)
		{
			var p = ParsePort(spec);
			return (p.WindowsPort, p.ContainerPort, p.Protocol);
		}

		/// <summary>Parsed form of a volume spec, for tests and diagnostics: host path, container path, read-only flag (0/1).</summary>
		public static (string HostPath, string ContainerPath, int ReadOnly) ParseVolumeSpec(string spec)
		{
			var v = ParseVolume(spec);
			return (v.HostPath, v.ContainerPath, v.ReadOnly ? 1 : 0);
		}

		/// <summary>"8080:80" or "8080:80/udp".</summary>
		internal static WslcNative.PortMapping ParsePort(string spec)
		{
			var protocol = 0;
			var text = spec;
			var slash = text.IndexOf('/');
			if (slash >= 0) {
				protocol = text[(slash + 1)..].Equals("udp", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
				text = text[..slash];
			}
			var parts = text.Split(':');
			if (parts.Length != 2 || !ushort.TryParse(parts[0], out var host) || !ushort.TryParse(parts[1], out var container))
				throw new ContainerOperationException($"'{spec}' is not a port mapping like 8080:80.");
			return new WslcNative.PortMapping { WindowsPort = host, ContainerPort = container, Protocol = protocol };
		}

		/// <summary>"C:\data:/data" or "C:\data:/data:ro"; the container path is the part after the last colon (before an optional ro/rw).</summary>
		internal static VolumeSpec ParseVolume(string spec)
		{
			var text = spec;
			var readOnly = false;
			if (text.EndsWith(":ro", StringComparison.OrdinalIgnoreCase)) { readOnly = true; text = text[..^3]; }
			else if (text.EndsWith(":rw", StringComparison.OrdinalIgnoreCase)) text = text[..^3];
			var split = text.LastIndexOf(':');
			if (split <= 0 || split == text.Length - 1 || !text[(split + 1)..].StartsWith('/'))
				throw new ContainerOperationException($"'{spec}' is not a volume like C:\\data:/data.");
			return new VolumeSpec(text[..split], text[(split + 1)..], readOnly);
		}

		internal sealed record VolumeSpec(string HostPath, string ContainerPath, bool ReadOnly);

		static WslcNative.Volume ToNative(VolumeSpec spec, NativeMemory memory) => new WslcNative.Volume {
			WindowsPath = memory.Utf16(spec.HostPath),
			ContainerPath = memory.Utf8(spec.ContainerPath),
			ReadOnly = spec.ReadOnly ? 1 : 0
		};

		/// <summary>
		/// Unmanaged strings and arrays that must outlive the Set call that receives them (the SDK keeps the pointers until the
		/// create call); they do not move, unlike a pinned managed array, and everything is freed on dispose.
		/// </summary>
		internal sealed class NativeMemory : IDisposable
		{
			readonly List<IntPtr> allocations = new List<IntPtr>();

			public IntPtr Utf8(string text) => Track(Marshal.StringToCoTaskMemUTF8(text));
			public IntPtr Utf16(string text) => Track(Marshal.StringToCoTaskMemUni(text));
			/// <summary>A PCSTR array (argv, key=value pairs): the strings and the array of their pointers.</summary>
			public IntPtr Utf8Array(IEnumerable<string> items) => Array(items.Select(Utf8).ToArray());

			public unsafe IntPtr Array<T>(T[] items) where T : unmanaged
			{
				var p = Track(Marshal.AllocCoTaskMem(Math.Max(1, items.Length) * sizeof(T)));
				items.AsSpan().CopyTo(new Span<T>((void*)p, items.Length));
				return p;
			}

			IntPtr Track(IntPtr p) { allocations.Add(p); return p; }

			public void Dispose()
			{
				foreach (var p in allocations)
					Marshal.FreeCoTaskMem(p);
				allocations.Clear();
			}
		}
	}
}
