using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Remote;
using StreamJsonRpc;

namespace ICSharpCode.WinUIXamlDesigner.UnoDesignHost;

/// <summary>
/// Owns the out-of-process design host child: locates its deployed binary, spawns it
/// (same .NET host that is running this process), connects the authenticated loopback
/// control plane and speaks the common designer protocol. One instance per design surface.
/// The process lifecycle (spawn, token handshake, log pump, timeouts, shutdown) comes from
/// <see cref="DesignerHostProcessClient"/>; the Uno-specific method mapping lives here.
/// </summary>
public sealed class UnoDesignClient : RecoverableDesignerDocumentHostClient, IDesignHostClient, IDesignHostEventBinding,
	IDesignHostBounds, IDesignHostHitTesting, IDesignHostTheme, IDesignHostExport, IDesignHostAppResources
{
	/// <summary>The Output pad channel this designer's children report into. Named as the user knows
	/// the designer, per <see cref="DesignerOutput"/>'s convention.</summary>
	internal const string OutputChannelName = "WinUI Designer";

	static readonly SharedDesignerHostPool<CompatibilityKey, Connection> sharedPool = new(
		ReusePooledConnection, CreateSharedConnectionAsync);
	static readonly object fallbackGate = new();
	static readonly HashSet<CompatibilityKey> x11Fallbacks = new();
	static readonly object verifiedGate = new();
	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Connection, object> verifiedConnections = new();
	static bool RequiresX11(CompatibilityKey key) { lock (fallbackGate) return x11Fallbacks.Contains(key); }
	static void RememberX11(CompatibilityKey key) { lock (fallbackGate) x11Fallbacks.Add(key); }
	static readonly Dictionary<CompatibilityKey, int> pendingAcquires = new();

	/// <summary>An acquire in flight has not registered its client yet, so a concurrent Dispose of the
	/// key's last client must not forget the X11 memo that this acquire just recorded.</summary>
	static void BeginAcquire(CompatibilityKey key)
	{
		lock (fallbackGate) pendingAcquires[key] = pendingAcquires.GetValueOrDefault(key) + 1;
	}

	static void EndAcquire(CompatibilityKey key)
	{
		lock (fallbackGate) {
			var left = pendingAcquires.GetValueOrDefault(key) - 1;
			if (left > 0) pendingAcquires[key] = left; else pendingAcquires.Remove(key);
		}
		ForgetX11WhenUnused(key);
	}

	/// <summary>The pool must not lease a child that was started only because Wayland had failed once
	/// the memo for its key is gone: the broker would hand it out and later documents would never
	/// retry native Wayland. This runs inside the broker's own gate during acquire, so refusing the
	/// child is atomic with the lease - unlike evicting it from Dispose, which races a concurrent
	/// acquire of the same key.</summary>
	static bool ReusePooledConnection(CompatibilityKey key, Connection connection)
		=> IsReusableConnection(connection.IsAlive, connection.ForceX11, RequiresX11(key));

	/// <summary>Pure form of <see cref="ReusePooledConnection"/>, unit-tested on every OS: a dead child
	/// is never reused, a native (Wayland) child always is, and a forced-X11 child only while the key
	/// still remembers that Wayland failed.</summary>
	static bool IsReusableConnection(bool alive, bool forcedX11, bool x11Memo)
		=> alive && (!forcedX11 || x11Memo);

	/// <summary>The X11 memo is per compatibility key and lives only as long as a document client for
	/// that key: once the last one is disposed, the next open tries Wayland again. Keeping it would
	/// disable the native path for the rest of the IDE session after one transient failure.</summary>
	static void ForgetX11WhenUnused(CompatibilityKey key)
	{
		lock (clientsGate) {
			if (clients.Any(client => !client.disposed && Equals(client.poolKey, key))) return;
			lock (fallbackGate) { if (!pendingAcquires.ContainsKey(key)) x11Fallbacks.Remove(key); }
		}
	}

	static async Task<Connection> CreateSharedConnectionAsync(CompatibilityKey key, CancellationToken token)
	{
		Connection NewConnection(bool forceX11 = false) {
			var connection = new Connection(key.RuntimeConfigPath, key.DepsFilePath, key.HostDllPath, key.AppBinPath, key.DotnetHostPath, key.ExtraArguments, forceX11);
			RouteOutput(connection);
			return connection;
		}
		async Task<Connection> StartX11Async(Exception waylandError) {
			var fallback = NewConnection(forceX11: true);
			try { await fallback.StartConnectionAsync(token).ConfigureAwait(false); RememberX11(key); return fallback; }
			catch (Exception x11Error) when (!token.IsCancellationRequested) {
				fallback.Dispose();
				throw BothBackendsFailed(waylandError, x11Error);
			} catch { fallback.Dispose(); throw; }
		}
		var forceX11 = RequiresX11(key);
		var first = NewConnection(forceX11);
		try { await first.StartConnectionAsync(token).ConfigureAwait(false); }
		catch (Exception startupError) when (ShouldRetryWithoutWayland(OperatingSystem.IsLinux(), IsWaylandSession(),
			forceX11, token.IsCancellationRequested, startupError)) {
			// The child died during Wayland initialisation, before it could answer any RPC. Do not
			// decide from its stderr: the log pump drains asynchronously and may not have the final
			// line yet. A child-exit or handshake failure is enough evidence to try X11 directly.
			first.Dispose();
			return await StartX11Async(startupError).ConfigureAwait(false);
		}
		catch { first.Dispose(); throw; }
		// The backend gate and the render probe are NOT here: the shared broker holds its gate while
		// this start delegate runs, so a 20-second probe would freeze concurrent Acquire/Release calls
		// (closing one document while another opens one). AcquireSharedAsync probes after the lease.
		return first;
	}

	/// <summary>Asks the child which graphics backend it selected. A child that cannot answer this
	/// cheap question is not usable as a designer host, so the failure is reported as a render probe
	/// failure and the caller falls back to X11 - but only while X11 is still an option.</summary>
	static async Task<string> ReportBackendAsync(Connection connection, CancellationToken cancellationToken)
	{
		try {
			return await connection.InvokeAsync<string>("design/backend", new { }, cancellationToken,
				TimeSpan.FromSeconds(5), terminateHostOnTimeout: false).ConfigureAwait(false) ?? "other";
		} catch (RemoteMethodNotFoundException) {
			// A host built before native Wayland support has no design/backend and cannot be on Wayland.
			return "other";
		} catch (Exception e) when (!cancellationToken.IsCancellationRequested) {
			throw new WaylandRenderProbeException("The Uno design host did not report its graphics backend: " + e.GetBaseException().Message, e);
		}
	}

	/// <summary>A child that already produced the probe image is not probed again for every document
	/// opened on it; the marker dies with the connection.</summary>
	static bool IsVerified(Connection connection)
	{
		lock (verifiedGate) return verifiedConnections.TryGetValue(connection, out _);
	}

	static void MarkVerified(Connection connection)
	{
		lock (verifiedGate) {
			if (!verifiedConnections.TryGetValue(connection, out _)) verifiedConnections.Add(connection, new object());
		}
	}

	/// <summary>Only a failed Wayland start is retried on X11; a forced-X11 attempt, a cancelled one,
	/// an unrelated start failure (missing host dll, bad dotnet host) and every non-Linux OS keep
	/// their own error.</summary>
	static bool ShouldRetryWithoutWayland(bool linux, bool waylandSession, bool forcedX11, bool cancelled, Exception error)
		=> linux && waylandSession && !forcedX11 && !cancelled && error is InvalidOperationException;

	static bool IsWaylandSession()
		=> ICSharpCode.WinUIXamlDesigner.UnoHost.LinuxHostSelection.IsWaylandSession(
			Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
			Environment.GetEnvironmentVariable("WAYLAND_SOCKET"),
			Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"));

	/// <summary>After a successful start only a probe that proved the Wayland renderer is not producing
	/// pixels justifies X11. An unrelated child or RPC failure must not be retried, and must not
	/// remember X11 for the pool key.</summary>
	static bool ShouldFallback(bool linux, bool cancelled, bool forcedX11, Exception error)
		=> linux && !cancelled && !forcedX11 && error is WaylandRenderProbeException;

	static AggregateException BothBackendsFailed(Exception waylandError, Exception x11Error)
		=> new(WinUIText.Get("Host.NoDisplay", "The Uno designer could start neither with native Wayland nor with X11/XWayland. Install sway for native Wayland, or enable XWayland and set DISPLAY, then reopen the designer."), waylandError, x11Error);

	sealed class WaylandRenderProbeException : Exception
	{
		public WaylandRenderProbeException(string message, Exception? inner = null) : base(message, inner) { }
	}

	static async Task VerifyWaylandRenderAsync(Connection connection, CancellationToken cancellationToken)
	{
		// Probe a known opaque colour before leasing the shared child to any real document.
		// A user's own document can legitimately be blank or invalid, and is not evidence that
		// the backend is broken. Give the probe its own document id and always close it.
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeout.CancelAfter(TimeSpan.FromSeconds(20));
		var probe = new DesignerDocumentRpcClient(connection, connection.SessionId, Guid.NewGuid().ToString("N"));
		var snapshot = new DesignerDocumentSnapshot { PrimaryFileName = "WaylandProbe.xaml", Version = 1 };
		snapshot.Files.Add(new DesignerSourceFileSnapshot { FileName = "WaylandProbe.xaml", Kind = "Source",
			Text = "<Grid xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Background=\"#FF12AB34\" />" });
		try {
			var state = await probe.OpenAsync(snapshot, new DesignerViewport { Width = 32, Height = 32, Dpi = 1, IsFixedSize = true }, timeout.Token).ConfigureAwait(false);
			if (!state.Accepted) throw new WaylandRenderProbeException("The native Wayland renderer rejected the startup probe document: " + state.Error);
			if (!HasProbeColour(state)) throw new WaylandRenderProbeException("The native Wayland renderer did not produce the expected probe image: " + state.Error);
		} catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
		catch (OperationCanceledException error) when (timeout.IsCancellationRequested) { throw new WaylandRenderProbeException("The native Wayland renderer timed out during its startup probe.", error); }
		catch (WaylandRenderProbeException) { throw; }
		finally {
			using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
			try { await probe.CloseAsync(closeTimeout.Token).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { }
		}
	}

	static bool HasProbeColour(DesignerSessionState state)
	{
		if (!state.Accepted || state.Render is not { Width: > 0, Height: > 0, Data.Length: > 0 } frame) return false;
		try {
			var pixels = DesignerFrameCodec.DecodeDeflateBase64(frame.Data);
			if (pixels.Length != (long)frame.Width * frame.Height * 4) return false;
			for (int i = 0; i + 3 < pixels.Length; i += 4)
				if (pixels[i] == 0x34 && pixels[i + 1] == 0xab && pixels[i + 2] == 0x12 && pixels[i + 3] == 0xff) return true;
			return false;
		} catch (Exception error) when (error is FormatException or InvalidDataException or IOException) { return false; }
	}

	/// <summary>
	/// Sends a child's output to the designer's Output pad channel.
	///
	/// Wired per CONNECTION, not per document: one child is shared by every document with the same
	/// compatibility key, so subscribing per document would print each line once per open document.
	/// </summary>
	static void RouteOutput(DesignerHostProcessClient connection)
		=> connection.OutputLineReceived += (_, line)
			#if DESIGNER_STANDALONE_CLIENT
			=> Console.Error.WriteLine(line);
			#else
			=> DesignerOutput.AppendLine(DesignerOutput.Channel(OutputChannelName), line);
			#endif
	static readonly object clientsGate = new();
	static readonly HashSet<UnoDesignClient> clients = new();
	static readonly Dictionary<CompatibilityKey, SharedDesignerHostRecovery<UnoDesignClient, Connection>> recoveries = new();
	DesignerHostProcessClient connection;
	readonly CompatibilityKey? poolKey;
	DesignerCapabilities capabilities;
	// Theme and forced visual states exist only in the child process.  Keep the last successful
	// user choices in the parent so a crash recovery restores the design the user was inspecting.
	string? recoveryTheme;
	readonly Dictionary<string, string> recoveryVisualStates = new(StringComparer.Ordinal);
	bool disposed;

	// DocumentId deliberately comes from DesignerDocumentHostClient and is NOT redeclared here.
	//
	// It used to be shadowed by an identically-named property carrying its own fresh Guid, which
	// silently split every session in two: the RPCs written out inline below (session/open,
	// session/update, design/add-element, ...) picked up this class's id, while everything routed
	// through the base's Document client (session/flush, design/set-property, design/set-bounds,
	// design/rename) carried the base's id - captured in the base constructor before the derived
	// initializer even ran. The child's document registry keys on that id, so the two families of
	// calls landed on two different DesignHost instances: open loaded the XAML into one, and flush
	// then reported an empty document from the other while set-property mutated a host that had no
	// root at all.

	UnoDesignClient(DesignerHostProcessClient connection, CompatibilityKey? poolKey) : base(connection)
	{
		this.connection = connection;
		this.poolKey = poolKey;
		capabilities = connection is Connection own ? own.Capabilities : connection.HandshakeCapabilities ?? new DesignerCapabilities();
		if (poolKey != null) { connection.HostExited += OnConnectionExited; lock (clientsGate) clients.Add(this); }
	}

	public int RecoveryCount { get; private set; }
	public event EventHandler<DesignerSessionState>? Recovered;
	/// <summary>Raised when this document cannot be reopened while sibling documents recover.</summary>
	public event EventHandler<Exception>? RecoveryFailed;

	// A document whose content crashes the child NATIVELY during session/open (no managed
	// exception - the host dies before the RPC call can reply) never reaches RestoreAsync's
	// "RecoveryCount++": OpenAsync itself throws, so SharedDesignerHostRecovery reports it via
	// RecoveryFailed and moves on - but the FRESH child it just spawned then dies too on its own
	// HostExited, which re-enters OnConnectionExited with no memory of any of this, spawning
	// another child, forever. Measured against a real reproducer (WinUI-Gallery's
	// AccessibilityScreenReaderPage): 25+ child processes in well under a minute, until the
	// preload-vs-crash race started silently losing, at which point the app's own types stopped
	// resolving for the NEXT document opened in this same host - one bad page took down
	// everything else sharing its child. This counter is what breaks the cycle: it only ever
	// climbs on a failed recovery attempt and resets to 0 the moment one succeeds, so an isolated
	// crash still recovers silently and only a genuine loop trips the breaker.
	int consecutiveFailedRecoveries;
	const int MaxConsecutiveFailedRecoveries = 3;

	/// <summary>Path of the deployed child binary, or null when the addin tree lacks it.</summary>
	public static string? LocateChildDll()
	{
		var dir = Path.GetDirectoryName(typeof(UnoDesignClient).Assembly.Location);
		if (string.IsNullOrEmpty(dir))
			return null;
		var candidate = Path.Combine(dir, "UnoHost", "WinUIXamlDesigner.UnoHost.dll");
		return File.Exists(candidate) ? candidate : null;
	}

	/// <summary>
	/// Spawns the child, waits for it to connect back on a fresh loopback port and to
	/// complete the authenticated handshake, then returns a client that can speak the
	/// design protocol.
	/// </summary>
	/// <param name="runtimeConfigPath">The designed project's runtimeconfig.json, to run the
	/// child inside the project's own dependency graph (its real Uno version and assemblies).
	/// Null falls back to the child's own deployment.</param>
	/// <param name="depsFilePath">The designed project's deps.json, paired with the runtimeconfig.</param>
	/// <param name="hostDllPath">Explicit path to the child host dll, overriding the production
	/// deployment lookup. Null falls back to <see cref="LocateChildDll"/> - used by tests that
	/// point directly at a build-output copy of the child.</param>
	/// <param name="appBinPath">The designed app's output directory, preloaded by the child so
	/// XamlReader can resolve its types. Normally implied by <paramref name="runtimeConfigPath"/>,
	/// but passing it on its own is what makes the designer usable when the app and the host target
	/// DIFFERENT frameworks: adopting the app's runtimeconfig pins the child to the app's framework
	/// version, so an app on an older TFM than the IDE's host simply fails to launch it.</param>
	/// <param name="dotnetHostPath">An explicit "dotnet" executable to launch the child under,
	/// overriding this process's own. Required when <paramref name="appBinPath"/> is a
	/// self-contained app built for a DIFFERENT architecture than this process - resolved by the
	/// caller (see UnoDesignRuntimeHost.CanHostRunOnAppArchitecture), never here: this project
	/// links into a Base-free standalone test build (WinUIXamlDesigner.UnoDesignHost.Remote), so it
	/// cannot reference DotNetSdkService (in the Base project) itself.</param>
	public static async Task<UnoDesignClient> StartAsync(string runtimeConfigPath, string depsFilePath, CancellationToken cancellationToken, string? hostDllPath = null, string? appBinPath = null, string? dotnetHostPath = null)
	{
		var connection = new Connection(runtimeConfigPath, depsFilePath, hostDllPath ?? LocateChildDll(), appBinPath, dotnetHostPath);
		RouteOutput(connection);
		await connection.StartConnectionAsync(cancellationToken).ConfigureAwait(false);
		return new UnoDesignClient(connection, null);
	}

	/// <summary>
	/// Wraps a design host that something else already started and connected: the iOS/Android heads,
	/// which live in a simulator or emulator and are launched by <c>IosSimulatorHostProcess</c> /
	/// <c>AndroidEmulatorHostProcess</c> rather than spawned here. Such a client is not pooled and has no
	/// automatic crash recovery: when the host goes away <see cref="DesignerHostProcessClient.HostExited"/> fires
	/// and the view decides what to do (retry, fall back). Disposing the client disposes the host process.
	/// </summary>
	public static UnoDesignClient AdoptDeviceHost(DesignerHostProcessClient startedHost)
	{
		if (startedHost == null) throw new ArgumentNullException(nameof(startedHost));
		RouteOutput(startedHost);
		return new UnoDesignClient(startedHost, null);
	}

	/// <param name="appBinPath">The designed app's output directory, preloaded by the child so
	/// XamlReader can resolve its types. Pass it WITHOUT a runtimeconfig/depsfile when the app
	/// targets an older framework than the host: adopting the app's runtime graph pins the child
	/// to the app's framework version, and a net10.0 host then cannot load at all - see
	/// <see cref="StartAsync"/>. Part of the pool key, so documents from different projects never
	/// share a child that preloaded the wrong app.</param>
	/// <param name="dotnetHostPath">An explicit "dotnet" executable to launch the child under, when
	/// the app is self-contained for a different architecture than this process (see
	/// <see cref="StartAsync"/>'s remarks).</param>
	/// <param name="dotnetHostArchitecture">The architecture of <paramref name="dotnetHostPath"/>,
	/// already known to the caller - folded into the pool key so apps of different architectures
	/// never share a child. Defaults to this process's own when <paramref name="dotnetHostPath"/>
	/// is null.</param>
	/// <param name="extraArguments">Command-line text appended after the standard child arguments, for a child that needs
	/// more than the common port/token/appbin (the Surface child's matched-host and run-root options). Part of the pool
	/// key, so documents that need different arguments never share a child.</param>
	public static async Task<UnoDesignClient> AcquireSharedAsync(string runtimeConfigPath, string depsFilePath, CancellationToken cancellationToken, string? hostDllPath = null, string? appBinPath = null, string? dotnetHostPath = null, Architecture? dotnetHostArchitecture = null, string? extraArguments = null)
	{
		var host = Path.GetFullPath(hostDllPath ?? LocateChildDll() ?? throw new FileNotFoundException("The Uno design host child is not deployed."));
		var architecture = dotnetHostArchitecture ?? RuntimeInformation.ProcessArchitecture;
		var key = new CompatibilityKey(Normalize(runtimeConfigPath), Normalize(depsFilePath), host, architecture, Normalize(appBinPath), dotnetHostPath, string.IsNullOrEmpty(extraArguments) ? null : extraArguments);
		BeginAcquire(key);
		try { return await AcquireSharedCoreAsync(key, host, runtimeConfigPath, depsFilePath, cancellationToken, hostDllPath, appBinPath, dotnetHostPath, dotnetHostArchitecture, extraArguments).ConfigureAwait(false); }
		finally { EndAcquire(key); }
	}

	static async Task<UnoDesignClient> AcquireSharedCoreAsync(CompatibilityKey key, string host, string runtimeConfigPath, string depsFilePath, CancellationToken cancellationToken, string? hostDllPath, string? appBinPath, string? dotnetHostPath, Architecture? dotnetHostArchitecture, string? extraArguments)
	{
		var connection = await sharedPool.AcquireAsync(key, cancellationToken).ConfigureAwait(false);
		if (!(OperatingSystem.IsLinux() && string.Equals(Path.GetFileName(host), "WinUIXamlDesigner.UnoHost.dll", StringComparison.OrdinalIgnoreCase)))
			return new UnoDesignClient(connection, key);
		// The backend gate and the 20-second render probe run here, outside the pool's gate, on purpose:
		// the broker holds that gate while its start delegate spawns and handshakes a child, and probing
		// there would block a concurrent Acquire/Release on the UI thread for the probe's duration.
		try {
			if (await ReportBackendAsync(connection, cancellationToken).ConfigureAwait(false) == "wayland" && !IsVerified(connection)) {
				await VerifyWaylandRenderAsync(connection, cancellationToken).ConfigureAwait(false);
				MarkVerified(connection);
			}
			return new UnoDesignClient(connection, key);
		} catch (Exception waylandError) when (ShouldFallback(OperatingSystem.IsLinux(), cancellationToken.IsCancellationRequested, RequiresX11(key), waylandError)) {
			// The child is healthy but cannot produce the probe image: drop it from the pool, remember
			// that this key needs X11 and lease the forced-X11 child the start delegate now builds.
			sharedPool.Invalidate(key, connection);
			RememberX11(key);
			return await AcquireSharedCoreAsync(key, host, runtimeConfigPath, depsFilePath, cancellationToken, hostDllPath, appBinPath, dotnetHostPath, dotnetHostArchitecture, extraArguments).ConfigureAwait(false);
		} catch {
			// Not a Wayland verdict (or X11 is already the only option): keep the healthy child pooled
			// for the next document instead of leaking this lease.
			sharedPool.Release(key, connection);
			throw;
		}
	}
	static string Normalize(string path) => string.IsNullOrEmpty(path) ? "" : Path.GetFullPath(path);

	/// <summary>Capabilities collected during the handshake (runtime version + toolbox catalog).</summary>
	public Task<DesignerCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken = default)
		=> Task.FromResult(capabilities);

	public Task<DesignerElementNode?> MeasureToolboxAsync(string parentId, string itemXaml, CancellationToken cancellationToken = default)
		=> HostConnection.InvokeAsync<DesignerElementNode?>("design/measure-toolbox",
			new { sessionId = SessionId, documentId = DocumentId, parentId, itemXaml }, cancellationToken,
			TimeSpan.FromSeconds(5), terminateHostOnTimeout: false);

	// Viewport (surface size and DPI) is presentation state, deliberately kept out of the
	// document snapshot: the DDP document/model protocol must not carry presenter-specific
	// state. The presenter pushes it here with SetViewport and the client sends it in the shared
	// session request's Viewport field.
	double viewportWidth = 1280;
	double viewportHeight = 720;
	double viewportDpi = 1.0;

	/// <summary>Sets the surface size/DPI used by the next open/update (not an RPC).</summary>
	public void SetViewport(double width, double height, double dpi)
	{
		viewportWidth = width;
		viewportHeight = height;
		viewportDpi = dpi;
	}

	/// <summary>First load for a session (session/open) - the initial render of a document.</summary>
	public async Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default, DesignerViewport? viewport = null)
		=> await OpenAsync(snapshot, viewport ?? Viewport(), cancellationToken).ConfigureAwait(false);

	/// <summary>First load with an explicit viewport. This is the common
	/// <see cref="DesignerDocumentRequest.Viewport"/> payload, exposed for callers that already
	/// have the surface metrics rather than storing them through <see cref="SetViewport"/>.</summary>
	public async Task<DesignerSessionState> OpenAsync(DesignerDocumentSnapshot snapshot, DesignerViewport viewport, CancellationToken cancellationToken = default)
	{
		var state = await Document.OpenAsync(snapshot, viewport, cancellationToken).ConfigureAwait(false);
		// Even a rejected initial parse needs a recovery authority. The shared child can later
		// crash while this malformed document is open; without this snapshot the client remains
		// permanently attached to the dead connection and can never accept a corrected update.
		SetRecoverySnapshot(snapshot, viewport);
		return state;
	}

	/// <summary>Subsequent full-document push for an already-open session (session/update) -
	/// theme reloads, size-preset changes and any other full re-render after the first load.</summary>
	public async Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, CancellationToken cancellationToken = default, DesignerViewport? viewport = null)
		=> await UpdateAsync(snapshot, viewport ?? RecoveryViewport ?? Viewport(), cancellationToken).ConfigureAwait(false);

	/// <summary>Updates with an explicit common document-request viewport.</summary>
	public async Task<DesignerSessionState> UpdateAsync(DesignerDocumentSnapshot snapshot, DesignerViewport viewport, CancellationToken cancellationToken = default)
	{
		var state = await Document.UpdateAsync(snapshot, viewport, cancellationToken).ConfigureAwait(false);
		// A rejected update (stale version, or markup the child could not load) must not replace
		// the last accepted source as the crash-recovery authority; OpenAsync is the only place a
		// rejected document becomes one, because a first load has nothing earlier to fall back to.
		if (state.Accepted)
			SetRecoverySnapshot(snapshot, viewport);
		return state;
	}

	DesignerViewport Viewport() => new() { Width = viewportWidth, Height = viewportHeight, Dpi = viewportDpi };

	/// <summary>Stub: this host holds no independent child-side edit buffer, so this reports
	/// the current XAML as the sole file - lands the wire shape now.</summary>
	public Task<DesignerEditSet> FlushAsync(long baseVersion, CancellationToken cancellationToken = default)
		=> Document.FlushAsync(baseVersion, cancellationToken);

	/// <summary>Applies a single property change directly to the live element and re-renders,
	/// without re-running the full XAML parse/load path.</summary>
	public Task<DesignerSessionState> SetPropertyAsync(long baseVersion, string elementId, string propertyName, string value, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetPropertyAsync(baseVersion, elementId, propertyName, value, cancellationToken), cancellationToken);

	/// <summary>Validates the element/event names exist; no live code-behind instance exists in
	/// this design host, so no real wiring happens yet.</summary>
	public Task<DesignerSessionState> SetEventAsync(long baseVersion, string elementId, string eventName, string handlerName, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetEventAsync(baseVersion, elementId, eventName, handlerName, cancellationToken), cancellationToken);

	/// <summary>Parses the toolbox item's XAML template and inserts it as a child of the named
	/// parent element, then re-renders without re-running the full document XAML parse.
	/// <paramref name="proposedName"/> is ignored: this markup backend derives the element name
	/// from the parsed XAML (which already carries x:Name).</summary>
	public Task<DesignerSessionState> AddElementAsync(long baseVersion, string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y, DesignerDropTarget? dropTarget = null, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.AddElementAsync(baseVersion, parentId, item, proposedName, x, y, dropTarget, cancellationToken), cancellationToken);

	/// <summary>Sets an element's width/height directly, and its Canvas position when its
	/// parent is a Canvas, then re-renders.</summary>
	public Task<DesignerSessionState> SetBoundsAsync(long baseVersion, string elementId, double x, double y, double width, double height, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.SetBoundsAsync(baseVersion, elementId, x, y, width, height, cancellationToken), cancellationToken);

	/// <summary>Removes each named element from its Panel parent, then re-renders.</summary>
	public Task<DesignerSessionState> DeleteElementsAsync(long baseVersion, string[] elementIds, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.DeleteElementsAsync(baseVersion, elementIds, cancellationToken), cancellationToken);

	/// <summary>Renames the live element, then re-renders.</summary>
	public Task<DesignerSessionState> RenameAsync(long baseVersion, string elementId, string newName, CancellationToken cancellationToken = default)
		=> TrackMutationAsync(Document.RenameAsync(baseVersion, elementId, newName, cancellationToken), cancellationToken);

	public Task<DesignerAppResourcesResult> SetAppResourcesAsync(string xaml, CancellationToken cancellationToken = default)
		=> connection.InvokeAsync<DesignerAppResourcesResult>("app/resources",
			new { sessionId = SessionId, documentId = DocumentId, xaml }, cancellationToken);

	public async Task<DesignerSessionState> SetThemeAsync(long baseVersion, string theme, CancellationToken cancellationToken = default)
	{
		var state = await Document.SetThemeAsync(baseVersion, theme, cancellationToken).ConfigureAwait(false);
		if (state.Accepted)
			recoveryTheme = theme;
		return state;
	}

	/// <summary>Previews one VisualState. A null <paramref name="state"/> stops forcing that group
	/// and returns it to however the document naturally loads.</summary>
	public async Task<DesignerSessionState> GoToStateAsync(long baseVersion, string group, string? state, CancellationToken cancellationToken = default)
	{
		var result = await connection.InvokeAsync<DesignerSessionState>("design/go-to-state",
			new { sessionId = SessionId, documentId = DocumentId, baseVersion, group, state = state ?? "" }, cancellationToken).ConfigureAwait(false);
		if (result.Accepted) {
			if (string.IsNullOrEmpty(state)) recoveryVisualStates.Remove(group);
			else recoveryVisualStates[group] = state;
		}
		return result;
	}

	/// <summary>
	/// <c>design/native-live</c> (only the Surface child implements it): switch the document to the renderer's own window, or back.
	/// Entering returns the window handle; leaving (or a lost renderer) returns the snapshot to show and a message.
	/// </summary>
	public Task<DesignerNativeLiveReply> NativeLiveAsync(bool enabled, CancellationToken cancellationToken = default)
		=> connection.InvokeAsync<DesignerNativeLiveReply>("design/native-live",
			new { sessionId = SessionId, documentId = DocumentId, enabled, current = (DesignerDocumentRequest?)null }, cancellationToken);

	/// <summary>
	/// <c>design/live-bindings</c> (only the Surface child implements it): turn design-time <c>{x:Bind}</c> evaluation on
	/// or off. The reply carries the mode the child actually reached and the re-render that applied it.
	/// </summary>
	public Task<DesignerLiveBindingsReply> LiveBindingsAsync(bool enabled, CancellationToken cancellationToken = default)
		=> connection.InvokeAsync<DesignerLiveBindingsReply>("design/live-bindings",
			new { sessionId = SessionId, documentId = DocumentId, enabled }, cancellationToken);

	/// <summary><c>design/describe-properties</c> (Surface child only): the runtime's property list for the element at the shell's
	/// child-index path. An old child answers with a method-not-found error, which the caller treats as "no catalog".</summary>
	public Task<DesignerPropertyInfo[]> DescribePropertiesAsync(string elementPath, CancellationToken cancellationToken = default)
		=> connection.InvokeAsync<DesignerPropertyInfo[]>("design/describe-properties",
			new { sessionId = SessionId, documentId = DocumentId, elementPath }, cancellationToken);

	public Task<string> ExportPngAsync(string path, CancellationToken cancellationToken = default)
		=> connection.InvokeAsync<string>("design/export-png",
			new { sessionId = SessionId, documentId = DocumentId, path }, cancellationToken);

	/// <summary>Maps a surface point to the element chain under it. The common version envelope is
	/// carried even though hit testing is read-only, so all DDP adapters share one request shape.</summary>
	public Task<DesignerHitTestResult> HitTestAsync(long baseVersion, double x, double y, CancellationToken cancellationToken = default)
		=> Document.HitTestAsync(baseVersion, x, y, cancellationToken);

	/// <summary>True while the child process is running and not yet shut down.</summary>
	public bool IsProcessAlive => IsAlive;

	static SharedDesignerHostRecovery<UnoDesignClient, Connection> RecoveryFor(CompatibilityKey key)
	{
		lock (clientsGate) {
			if (!recoveries.TryGetValue(key, out var recovery)) {
				recovery = new SharedDesignerHostRecovery<UnoDesignClient, Connection>(sharedPool.GetBroker(key),
					failed => GetAffectedClients(key, failed), client => client.RecoverySnapshot != null,
					(client, token) => client.CaptureRecoverySnapshotAsync(client.RecoverySnapshot!.Version, token),
					(client, replacement, token) => client.RestoreAsync(replacement, token),
					(client, exception) => client.OnRecoveryFailed(exception));
				recoveries.Add(key, recovery);
			}
			return recovery;
		}
	}

	static UnoDesignClient[] GetAffectedClients(CompatibilityKey key, Connection failed)
	{
		lock (clientsGate) return clients.Where(client => !client.disposed && Equals(client.poolKey, key) && ReferenceEquals(client.connection, failed)).ToArray();
	}

	async Task RestoreAsync(Connection replacement, CancellationToken cancellationToken)
	{
		connection.HostExited -= OnConnectionExited;
		connection = replacement;
		capabilities = replacement.Capabilities;
		RebindConnection(replacement);
		replacement.HostExited += OnConnectionExited;
		var state = await Document.OpenAsync(RecoverySnapshot!, RecoveryViewport, cancellationToken).ConfigureAwait(false);
		if (state.Accepted && recoveryTheme != null) {
			var themed = await SetThemeAsync(state.Version, recoveryTheme, cancellationToken).ConfigureAwait(false);
			if (themed.Accepted) state = themed;
		}
		if (state.Accepted) {
			foreach (var visualState in recoveryVisualStates.ToArray()) {
				var previewed = await GoToStateAsync(state.Version, visualState.Key, visualState.Value, cancellationToken).ConfigureAwait(false);
				if (previewed.Accepted) state = previewed;
			}
		}
		Volatile.Write(ref consecutiveFailedRecoveries, 0);
		RecoveryCount++;
		Recovered?.Invoke(this, state);
	}

	void OnConnectionExited(object? sender, EventArgs e)
	{
		if (disposed || poolKey == null) return;
		if (Interlocked.Increment(ref consecutiveFailedRecoveries) > MaxConsecutiveFailedRecoveries)
		{
			// Stop feeding this document to a new child - see consecutiveFailedRecoveries' remarks.
			// The document stays exactly as it was on the last successful render (RenderAsync's own
			// "process exited" message already covers that), so this only needs to explain WHY
			// automatic recovery gave up.
			OnRecoveryFailed(new InvalidOperationException(
				$"The design host crashed {MaxConsecutiveFailedRecoveries} times in a row while" +
				" loading this document; giving up on automatic recovery to avoid spawning child" +
				" processes indefinitely. Fix or replace the document's content, then reopen it."));
			return;
		}
		_ = RecoveryFor(poolKey).RecoverAllAsync((Connection)connection, false, CancellationToken.None); // pooled clients always hold a Connection
	}

	void OnRecoveryFailed(Exception exception) => RecoveryFailed?.Invoke(this, exception);

	public void Dispose()
	{
		if (disposed) return;
		disposed = true;
		if (poolKey != null) {
			connection.HostExited -= OnConnectionExited;
			DetachHostConnection();
			lock (clientsGate) clients.Remove(this);
		}
		try { ShutdownAsync().Wait(TimeSpan.FromSeconds(3)); } catch { }
		if (poolKey != null) {
			sharedPool.Release(poolKey, (Connection)connection);
			ForgetX11WhenUnused(poolKey);
		} else connection.Dispose();
	}

	sealed record CompatibilityKey(string RuntimeConfigPath, string DepsFilePath, string HostDllPath, Architecture Architecture, string AppBinPath = "", string? DotnetHostPath = null, string? ExtraArguments = null);
	sealed class Connection : DesignerHostProcessClient
	{
		readonly string runtimeConfigPath;
		readonly string depsFilePath;
		readonly string? hostDllPath;
		readonly string? appBinPath;
		readonly string? dotnetHostPath;
		readonly string? extraArguments;
		readonly bool forceX11;
		public DesignerCapabilities Capabilities { get; private set; } = null!;
		public Connection(string runtimeConfigPath, string depsFilePath, string? hostDllPath, string? appBinPath = null, string? dotnetHostPath = null, string? extraArguments = null, bool forceX11 = false)
		{
			this.runtimeConfigPath = runtimeConfigPath;
			this.depsFilePath = depsFilePath;
			this.hostDllPath = hostDllPath;
			this.appBinPath = appBinPath;
			this.dotnetHostPath = dotnetHostPath;
			this.extraArguments = extraArguments;
			this.forceX11 = forceX11;
		}
		public Task StartConnectionAsync(CancellationToken token) => StartAsync(token);
		/// <summary>Whether this child was launched with the X11 switch. The shared pool refuses such a
		/// child once the compatibility key no longer remembers that Wayland failed.</summary>
		public bool ForceX11 => forceX11;
		protected override string GetChildDllPath() => hostDllPath ?? throw new FileNotFoundException("The Uno design host child is not deployed.");
		protected override string? DotnetHostPath => dotnetHostPath;

		/// <summary>
		/// Runs the child FROM the designed app's output directory.
		///
		/// This is what lets the app's compiled XAML load. A control declared in XAML calls
		/// <c>LoadComponent(ms-appx:///Controls/Example.xaml)</c>, and the framework first probes
		/// for the compiled <c>.xbf</c> beside it; when MRT holds no such virtualized resource it
		/// falls back to a physical file path, resolved relative to the process. An unpackaged app
		/// keeps those .xbf files loose in its output directory, so running there is what makes them
		/// findable - and the compiled form is the one that matters, because only it carries
		/// <c>x:Bind</c> as generated code the runtime parser never has to understand.
		///
		/// Chosen over copying the .xbf files next to this host: the deployment directory is shared
		/// by every child, so copies from two different projects would overwrite each other, while
		/// a working directory is per-process and costs nothing.
		/// </summary>
		protected override void ConfigureChildProcess(ProcessStartInfo startInfo)
		{
			if (forceX11) startInfo.Environment["OD_UNO_FORCE_X11"] = "1";
			if (!string.IsNullOrEmpty(appBinPath) && Directory.Exists(appBinPath))
			{
				startInfo.WorkingDirectory = appBinPath;
			}
		}
		protected override string BuildCommandLine(string childDll, int port, string token)
		{
			var commandLine = new DesignerHostLaunchSpec {
				RuntimeConfigPath = runtimeConfigPath,
				DepsFilePath = depsFilePath,
				AppBinPath = appBinPath,
				IncludeAppBin = true
			}.BuildCommandLine(childDll, port, token);
			return string.IsNullOrEmpty(extraArguments) ? commandLine : commandLine + " " + extraArguments;
		}
		protected override TimeSpan HandshakeTimeout => TimeSpan.FromSeconds(60);
		protected override async Task OnConnectedAsync(JsonRpc rpc, string token, CancellationToken cancellationToken)
		{
			await base.OnConnectedAsync(rpc, token, cancellationToken).ConfigureAwait(false);
			Capabilities = Handshake.Capabilities;
		}
	}
}

/// <summary>The reply of the Surface child's <c>design/native-live</c> (its twin is <c>SurfaceNativeLiveReply</c> in the child).</summary>
public sealed class DesignerNativeLiveReply
{
	public bool Native { get; set; }
	public long Hwnd { get; set; }
	public int PixelWidth { get; set; }
	public int PixelHeight { get; set; }
	public double DipWidth { get; set; }
	public double DipHeight { get; set; }
	public double Scale { get; set; } = 1;
	public DesignerSessionState? State { get; set; }
	public string? Message { get; set; }
}

/// <summary>The reply of the Surface child's <c>design/live-bindings</c> (its twin is <c>SurfaceLiveBindingsReply</c> in the child).</summary>
public sealed class DesignerLiveBindingsReply
{
	public bool Live { get; set; }
	public string? Message { get; set; }
}
