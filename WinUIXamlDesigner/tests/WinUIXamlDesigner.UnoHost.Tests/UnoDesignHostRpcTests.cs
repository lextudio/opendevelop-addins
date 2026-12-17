using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.WinUIXamlDesigner.UnoDesignHost;
using Xunit;

namespace ICSharpCode.WinUIXamlDesigner.UnoHost.Tests;

public sealed class UnoDesignHostRpcTests
{
	const string Ns = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
	const string XNs = "http://schemas.microsoft.com/winfx/2006/xaml";

	static string Fixture(string text) =>
		$"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}" x:Name="root">
		    <TextBlock x:Name="greeting" Text="{text}" Canvas.ZIndex="7"/>
		</Grid>
		""";

	/// <summary>The child host binary under test. Defaults to the Uno host; setting
	/// OPENDEVELOP_WINUIDESIGNER_HOST_DLL points this same suite at the Microsoft WinUI 3 host,
	/// which source-links the very same DesignHost/DesignRpc implementation. The DDP contract is
	/// what is being verified and it is identical for both, so the tests are shared rather than
	/// duplicated - only the child binary changes.</summary>
	static string HostDll() =>
		Environment.GetEnvironmentVariable("OPENDEVELOP_WINUIDESIGNER_HOST_DLL") is { Length: > 0 } overridden
			? Path.GetFullPath(overridden)
		#if MICROSOFT_WINUI_DESIGNER_HOST
			: MicrosoftHostDll();
		#else
			// bin/<configuration>/<tfm>/ here; the host is an Addin SDK project, whose output has no target framework folder.
			: Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/WinUIXamlDesigner.UnoHost/bin",
				new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name, "WinUIXamlDesigner.UnoHost.dll"));
		#endif

	#if MICROSOFT_WINUI_DESIGNER_HOST
	static string MicrosoftHostDll()
	{
		// Exercise the same deployed child the IDE probes.  Besides matching production, this
		// avoids a Windows App SDK bootstrap failure from the much longer source/bin path.
		var directory = new DirectoryInfo(AppContext.BaseDirectory);
		while (directory != null && !string.Equals(directory.Name, "WinUIXamlDesigner", StringComparison.OrdinalIgnoreCase))
			directory = directory.Parent;
		if (directory == null)
			throw new DirectoryNotFoundException("Could not locate the WinUIXamlDesigner directory.");
		// Deployed into the add-in's output folder (WinUIXamlDesignerDeployDir).
		var configuration = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent!.Name;
		var deployed = Path.Combine(directory.FullName, "src", "WinUIXamlDesigner.AddIn", "bin", configuration, "MicrosoftHost", "WinUIXamlDesigner.MicrosoftHost.dll");
		if (deployed != null && File.Exists(deployed))
			return deployed;

		// Fallback is useful for a developer who built the host but has not deployed it yet.
		return Directory.EnumerateFiles(Path.Combine(directory.FullName, "WinUIXamlDesigner.MicrosoftHost", "bin"),
			"WinUIXamlDesigner.MicrosoftHost.dll", SearchOption.AllDirectories).FirstOrDefault()
			?? throw new FileNotFoundException("Build WinUIXamlDesigner.MicrosoftHost before running its test suite.");
	}
	#endif

	static Task<UnoDesignClient> StartAsync(CancellationToken cancellationToken)
		=> UnoDesignClient.StartAsync(
			Environment.GetEnvironmentVariable("OD_GEOMETRY_RUNTIME_CONFIG") ?? "",
			Environment.GetEnvironmentVariable("OD_GEOMETRY_DEPS_FILE") ?? "",
			cancellationToken,
			HostDll(),
			Environment.GetEnvironmentVariable("OD_GEOMETRY_APP_BIN"));

	/// <summary>Wraps fixture XAML as a single-file document snapshot. Viewport metrics travel in
	/// the sibling <see cref="DesignerDocumentRequest.Viewport"/> field of the common DDP request.</summary>
	static DesignerDocumentSnapshot Document(UnoDesignClient client, string xaml, long version = 1)
	{
		client.SetViewport(320, 240, 1.0);
		return new DesignerDocumentSnapshot {
			SessionId = client.SessionId,
			DocumentId = client.DocumentId,
			Version = version,
			PrimaryFileName = "MainPage.xaml",
			Language = "",
			Files = { new DesignerSourceFileSnapshot { FileName = "MainPage.xaml", Kind = "Source", Text = xaml } }
		};
	}

	[Fact]
	public async Task ChildHost_HandshakePublishesCapabilitiesThroughCommonEnvelope()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);

		var capabilities = await client.GetCapabilitiesAsync(timeout.Token);

		Assert.Equal(client.SessionId, capabilities.SessionId);
		Assert.False(string.IsNullOrWhiteSpace(capabilities.Runtime));
	}

	[Fact]
	public void WaylandFallback_RetriesStartupAndProbeFailuresOnly()
	{
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
		var startup = typeof(UnoDesignClient).GetMethod("ShouldRetryWithoutWayland", flags)!;
		bool RetryStart(bool linux, bool waylandSession, bool forcedX11, bool cancelled, Exception error)
			=> (bool)startup.Invoke(null, new object[] { linux, waylandSession, forcedX11, cancelled, error })!;
		var exited = new InvalidOperationException("The designer host process exited before connecting (exit code 1).");
		Assert.True(RetryStart(true, true, false, false, exited));
		Assert.False(RetryStart(true, true, true, false, exited), "A forced-X11 child must not be retried.");
		Assert.False(RetryStart(true, false, false, false, exited), "An X11 session has no Wayland attempt to retry.");
		Assert.False(RetryStart(true, true, false, true, exited));
		Assert.False(RetryStart(false, true, false, false, exited));
		Assert.False(RetryStart(true, true, false, false, new FileNotFoundException("host missing")));

		var shouldFallback = typeof(UnoDesignClient).GetMethod("ShouldFallback", flags)!;
		bool RetryProbe(bool linux, bool cancelled, bool forcedX11, Exception error)
			=> (bool)shouldFallback.Invoke(null, new object[] { linux, cancelled, forcedX11, error })!;
		var probeType = typeof(UnoDesignClient).GetNestedType("WaylandRenderProbeException", System.Reflection.BindingFlags.NonPublic)!;
		var probeFailure = (Exception)Activator.CreateInstance(probeType, "blank probe", null)!;
		Assert.True(RetryProbe(true, false, false, probeFailure));
		Assert.False(RetryProbe(true, true, false, probeFailure));
		Assert.False(RetryProbe(false, false, false, probeFailure));
		Assert.False(RetryProbe(true, false, false, new InvalidOperationException("unrelated RPC failure")));
		Assert.False(RetryProbe(true, false, true, probeFailure), "A forced-X11 child must not be retried, or the acquire recurses forever.");

		var wayland = new InvalidOperationException("Wayland initialization failed");
		var x11 = new InvalidOperationException("X11 unavailable");
		var combined = (AggregateException)typeof(UnoDesignClient).GetMethod("BothBackendsFailed", flags)!.Invoke(null, new object[] { wayland, x11 })!;
		Assert.Equal(new[] { wayland, x11 }, combined.InnerExceptions);
	}

	[Fact]
	public void AnAcquireInFlightKeepsTheX11MemoUntilItEnds()
	{
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
		var keyType = typeof(UnoDesignClient).GetNestedType("CompatibilityKey", System.Reflection.BindingFlags.NonPublic)!;
		var key = Activator.CreateInstance(keyType, "runtimeconfig", "deps", "/host/pending.dll",
			System.Runtime.InteropServices.Architecture.X64, "", null, null)!;
		object? Call(string name) => typeof(UnoDesignClient).GetMethod(name, flags)!.Invoke(null, new[] { key });
		Call("BeginAcquire");
		Call("RememberX11");
		Call("ForgetX11WhenUnused");
		Assert.True((bool)Call("RequiresX11")!, "A concurrent Dispose must not forget the memo while an acquire has not registered its client.");
		Call("EndAcquire");
		Assert.False((bool)Call("RequiresX11")!, "Ending the acquire with no client left must forget the memo.");
	}

	[Fact]
	public void ForcedX11ChildGetsTheEnvironmentSwitchAndTheMemoIsPerKey()
	{
		var instanceFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
		var staticFlags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
		var connectionType = typeof(UnoDesignClient).GetNestedType("Connection", System.Reflection.BindingFlags.NonPublic)!;
		var configure = connectionType.GetMethod("ConfigureChildProcess", instanceFlags)!;
		foreach (var forceX11 in new[] { false, true }) {
			var connection = Activator.CreateInstance(connectionType, instanceFlags, null,
				new object?[] { "runtimeconfig", "deps", "/host/WinUIXamlDesigner.UnoHost.dll", "", null, null, forceX11 }, null)!;
			var startInfo = new System.Diagnostics.ProcessStartInfo();
			startInfo.Environment.Remove("OD_UNO_FORCE_X11");
			configure.Invoke(connection, new object[] { startInfo });
			Assert.Equal(forceX11, startInfo.Environment.ContainsKey("OD_UNO_FORCE_X11"));
			if (forceX11) Assert.Equal("1", startInfo.Environment["OD_UNO_FORCE_X11"]);
		}

		var keyType = typeof(UnoDesignClient).GetNestedType("CompatibilityKey", System.Reflection.BindingFlags.NonPublic)!;
		object NewKey(string host) => Activator.CreateInstance(keyType, "runtimeconfig", "deps", host,
			System.Runtime.InteropServices.Architecture.X64, "", null, null)!;
		var first = NewKey("/host/one.dll");
		var second = NewKey("/host/two.dll");
		var requires = typeof(UnoDesignClient).GetMethod("RequiresX11", staticFlags)!;
		var remember = typeof(UnoDesignClient).GetMethod("RememberX11", staticFlags)!;
		var forgetWhenUnused = typeof(UnoDesignClient).GetMethod("ForgetX11WhenUnused", staticFlags)!;
		bool IsX11(object key) => (bool)requires.Invoke(null, new[] { key })!;
		Assert.False(IsX11(first));
		try {
			remember.Invoke(null, new[] { first });
			Assert.True(IsX11(first));
			Assert.False(IsX11(second), "The memo must be per CompatibilityKey.");
		} finally {
			forgetWhenUnused.Invoke(null, new[] { first });
		}
		Assert.False(IsX11(first));
	}

	[Fact]
	public void AForcedX11ChildIsReusedOnlyWhileTheX11MemoExists()
	{
		var method = typeof(UnoDesignClient).GetMethod("IsReusableConnection", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
		bool Reusable(bool alive, bool forcedX11, bool memo) => (bool)method.Invoke(null, new object[] { alive, forcedX11, memo })!;
		Assert.True(Reusable(true, true, true), "While the key remembers the failure, the X11 child is the right child.");
		Assert.False(Reusable(true, true, false), "Once the memo is gone, the pooled X11 child must not be leased again.");
		Assert.True(Reusable(true, false, false), "A native child is not affected by the X11 memo.");
		Assert.False(Reusable(false, false, true), "A dead child is never reused.");
	}

	[Fact]
	public async Task DisposingTheLastSharedClientClearsTheX11MemoAndRetiresTheX11Child()
	{
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
		var keyField = typeof(UnoDesignClient).GetField("poolKey", flags)!;
		var requires = typeof(UnoDesignClient).GetMethod("RequiresX11", flags)!;
		var remember = typeof(UnoDesignClient).GetMethod("RememberX11", flags)!;
		var forgetWhenUnused = typeof(UnoDesignClient).GetMethod("ForgetX11WhenUnused", flags)!;
		var reusable = typeof(UnoDesignClient).GetMethod("IsReusableConnection", flags)!;
		var pool = typeof(UnoDesignClient).GetField("sharedPool", flags)!.GetValue(null)!;
		var getGeneration = pool.GetType().GetMethod("GetGeneration")!;
		async Task<UnoDesignClient> AcquireAsync(CancellationToken token)
			=> await UnoDesignClient.AcquireSharedAsync(
				Environment.GetEnvironmentVariable("OD_GEOMETRY_RUNTIME_CONFIG") ?? "",
				Environment.GetEnvironmentVariable("OD_GEOMETRY_DEPS_FILE") ?? "",
				token, HostDll(), Environment.GetEnvironmentVariable("OD_GEOMETRY_APP_BIN"));
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
		var first = await AcquireAsync(timeout.Token);
		var second = await AcquireAsync(timeout.Token);
		var key = keyField.GetValue(first);
		Assert.NotNull(key);
		Assert.Equal(key, keyField.GetValue(second));
		bool IsX11() => (bool)requires.Invoke(null, new[] { key })!;
		bool PoolWouldReuseAForcedX11Child() => (bool)reusable.Invoke(null, new object[] { true, true, IsX11() })!;
		long Generation() => (long)getGeneration.Invoke(pool, new[] { key })!;
		try {
			remember.Invoke(null, new[] { key });
			Assert.True(IsX11());
			Assert.True(PoolWouldReuseAForcedX11Child());
			var generation = Generation();

			first.Dispose(); // the real dispose path, not a replay of its bookkeeping

			Assert.True(IsX11(), "A live sibling lease for the key must keep the memo.");
			Assert.True(PoolWouldReuseAForcedX11Child());
			Assert.Equal(generation, Generation());

			second.Dispose();

			Assert.False(IsX11(), "Disposing the last client for the key must clear the memo.");
			// The pooled child was started for the memo (forced X11). Now that the memo is gone the
			// shared pool must refuse it on the next acquire, so native Wayland is tried again.
			Assert.False(PoolWouldReuseAForcedX11Child());
			using (await AcquireAsync(timeout.Token))
				Assert.Equal(generation, Generation()); // this machine's child is native, so it stays pooled
		} finally {
			first.Dispose();
			second.Dispose();
			forgetWhenUnused.Invoke(null, new[] { key });
		}
	}

	[Fact]
	public async Task AClearedX11MemoMakesThePoolReplaceItsForcedX11Child()
	{
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
		var keyType = typeof(UnoDesignClient).GetNestedType("CompatibilityKey", System.Reflection.BindingFlags.NonPublic)!;
		var remember = typeof(UnoDesignClient).GetMethod("RememberX11", flags)!;
		var forgetWhenUnused = typeof(UnoDesignClient).GetMethod("ForgetX11WhenUnused", flags)!;
		var pool = typeof(UnoDesignClient).GetField("sharedPool", flags)!.GetValue(null)!;
		var acquire = pool.GetType().GetMethod("AcquireAsync")!;
		var release = pool.GetType().GetMethod("Release")!;
		var getGeneration = pool.GetType().GetMethod("GetGeneration")!;
		// A compatibility key of its own: the different app-bin path keeps this broker away from the
		// document tests, and the child tolerates an app-bin directory that does not exist.
		var key = Activator.CreateInstance(keyType, "", "", HostDll(),
			System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture,
			Path.Combine(Path.GetTempPath(), "od-x11-memo-" + Guid.NewGuid().ToString("N")), null, null)!;
		long Generation() => (long)getGeneration.Invoke(pool, new[] { key })!;
		async Task<object> AcquirePooledAsync(CancellationToken token)
		{
			var task = (Task)acquire.Invoke(pool, new object?[] { key, token })!;
			await task;
			return task.GetType().GetProperty("Result")!.GetValue(task)!;
		}
		void ReleasePooled(object connection) => release.Invoke(pool, new[] { key, connection });
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
		try {
			remember.Invoke(null, new[] { key });
			ReleasePooled(await AcquirePooledAsync(timeout.Token)); // started with the X11 switch
			var generation = Generation();

			forgetWhenUnused.Invoke(null, new[] { key }); // no document client is registered for this key

			var replacement = await AcquirePooledAsync(timeout.Token);
			Assert.True(generation + 1 == Generation(),
				"The pool leased the forced-X11 child after its memo was gone, so Wayland would never be retried.");
			ReleasePooled(replacement);
		} finally {
			forgetWhenUnused.Invoke(null, new[] { key });
		}
	}

	[Fact]
	public async Task ClosingTheLastClientWithoutAnX11MemoKeepsThePooledChild()
	{
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
		var keyField = typeof(UnoDesignClient).GetField("poolKey", flags)!;
		var requires = typeof(UnoDesignClient).GetMethod("RequiresX11", flags)!;
		var pool = typeof(UnoDesignClient).GetField("sharedPool", flags)!.GetValue(null)!;
		var getGeneration = pool.GetType().GetMethod("GetGeneration")!;
		async Task<UnoDesignClient> AcquireAsync(CancellationToken token)
			=> await UnoDesignClient.AcquireSharedAsync(
				Environment.GetEnvironmentVariable("OD_GEOMETRY_RUNTIME_CONFIG") ?? "",
				Environment.GetEnvironmentVariable("OD_GEOMETRY_DEPS_FILE") ?? "",
				token, HostDll(), Environment.GetEnvironmentVariable("OD_GEOMETRY_APP_BIN"));
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
		var client = await AcquireAsync(timeout.Token);
		var key = keyField.GetValue(client);
		Assert.NotNull(key);
		Assert.False((bool)requires.Invoke(null, new[] { key })!);
		var generation = (long)getGeneration.Invoke(pool, new[] { key })!;

		client.Dispose();

		Assert.False((bool)requires.Invoke(null, new[] { key })!);
		using (await AcquireAsync(timeout.Token))
			Assert.Equal(generation, (long)getGeneration.Invoke(pool, new[] { key })!);
	}

	[Fact]
	public async Task WaylandStartupProbe_RendersAndClosesItsOwnDocument()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
		var connection = typeof(UnoDesignClient).GetField("connection", flags)!.GetValue(client)!;
		var backend = await ((DesignerHostProcessClient)connection).InvokeAsync<string>("design/backend", new { }, timeout.Token);
		Assert.True(backend is "wayland" or "other", backend);
		var method = typeof(UnoDesignClient).GetMethod("VerifyWaylandRenderAsync", flags)!;
		await (Task)method.Invoke(null, new object[] { connection, timeout.Token })!;
		var result = await client.OpenAsync(Document(client, Fixture("Still usable")), timeout.Token);
		Assert.True(result.Accepted, result.Error);
		Assert.NotNull(result.Render);
	}

	[Fact]
	public void WaylandStartupProbe_RejectsBlankCorruptAndRejectedFrames()
	{
		var method = typeof(UnoDesignClient).GetMethod("HasProbeColour", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
		bool Valid(DesignerSessionState state) => (bool)method.Invoke(null, new object[] { state })!;
		var frame = new DesignerRenderFrame { Width = 1, Height = 1, Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[] { 0x34, 0xab, 0x12, 0xff }) };
		Assert.True(Valid(new DesignerSessionState { Accepted = true, Render = frame }));
		Assert.False(Valid(new DesignerSessionState { Accepted = false, Render = frame }));
		frame.Data = DesignerFrameCodec.EncodeDeflateBase64(new byte[4]);
		Assert.False(Valid(new DesignerSessionState { Accepted = true, Render = frame }));
		frame.Data = "not base64";
		Assert.False(Valid(new DesignerSessionState { Accepted = true, Render = frame }));
	}

	[Fact]
	public async Task WaylandSession_SelectsPrivateCompositorAndPassesTheStartupProbe()
	{
		if (!OperatingSystem.IsLinux()) Assert.Skip("Native Wayland is a Linux-only backend.");
		if (!LinuxHostSelection.IsWaylandSession(
			Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
			Environment.GetEnvironmentVariable("WAYLAND_SOCKET"),
			Environment.GetEnvironmentVariable("XDG_SESSION_TYPE")))
			Assert.Skip("Not a Wayland session; set XDG_SESSION_TYPE=wayland to run the private-compositor path.");
		var appBin = Environment.GetEnvironmentVariable("OD_GEOMETRY_APP_BIN");
		if (string.IsNullOrEmpty(appBin) || !File.Exists(Path.Combine(appBin, "Uno.UI.Runtime.Wayland.dll")))
			Assert.Skip("Set OD_GEOMETRY_APP_BIN to a Uno 7.2+ app output that contains Uno.UI.Runtime.Wayland.dll.");
		static bool OnPath(string command) => (Environment.GetEnvironmentVariable("PATH") ?? "")
			.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Any(directory => File.Exists(Path.Combine(directory, command)));
		if (!OnPath("sway")) Assert.Skip("Install sway to run the private-compositor path.");
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
		// The shared acquisition asks the child which backend it selected and, only for "wayland", runs
		// the render probe before leasing it. A client still on "wayland" afterwards is therefore proof
		// that the real trigger ran the probe and it produced the expected image; a failed probe would
		// have come back as the forced-X11 connection.
		using var client = await UnoDesignClient.AcquireSharedAsync(
			Environment.GetEnvironmentVariable("OD_GEOMETRY_RUNTIME_CONFIG") ?? "",
			Environment.GetEnvironmentVariable("OD_GEOMETRY_DEPS_FILE") ?? "",
			timeout.Token, HostDll(), appBin);
		Assert.Contains("(private Wayland)", client.ChildLog);
		var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
		var connection = (DesignerHostProcessClient)typeof(UnoDesignClient).GetField("connection", flags)!.GetValue(client)!;
		Assert.Equal("wayland", await connection.InvokeAsync<string>("design/backend", new { }, timeout.Token));
	}

	[Fact]
	public async Task SharedChildHost_OpensAndRendersThroughTheSelectedDesktopBackend()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
		using var client = await UnoDesignClient.AcquireSharedAsync(
			Environment.GetEnvironmentVariable("OD_GEOMETRY_RUNTIME_CONFIG") ?? "",
			Environment.GetEnvironmentVariable("OD_GEOMETRY_DEPS_FILE") ?? "",
			timeout.Token, HostDll(), Environment.GetEnvironmentVariable("OD_GEOMETRY_APP_BIN"));
		if (Environment.GetEnvironmentVariable("OD_EXPECT_UNO_DESIGN_HOST") is { Length: > 0 } expectedHost)
			Assert.Contains(expectedHost, client.ChildLog);
		var result = await client.OpenAsync(Document(client, Fixture("Wayland preview")), timeout.Token);
		Assert.True(result.Accepted, result.Error);
		Assert.NotNull(result.Render);
		Assert.True(result.Render!.Width > 0 && result.Render.Height > 0);
		Assert.False(string.IsNullOrEmpty(result.Render.Data));
		if (Environment.GetEnvironmentVariable("OD_TEST_UNO_WAYLAND_CRASH") == "1") {
			Assert.Contains("(private Wayland)", client.ChildLog);
			var recovered = new TaskCompletionSource<DesignerSessionState>(TaskCreationOptions.RunContinuationsAsynchronously);
			client.Recovered += (_, state) => recovered.TrySetResult(state);
			client.RecoveryFailed += (_, error) => recovered.TrySetException(error);
			using var host = System.Diagnostics.Process.GetProcessById(client.ProcessId);
			host.Kill();
			var restored = await recovered.Task.WaitAsync(timeout.Token);
			Assert.True(restored.Accepted, restored.Error);
			Assert.NotNull(restored.Render);
			// An arbitrary document/host crash is not evidence of a broken Wayland renderer.
			// Recovery must try Wayland again rather than poisoning the shared pool key.
			Assert.Contains("Uno.UI.Runtime.Wayland.WaylandApplicationHost", client.ChildLog);
		}
	}

	[Fact]
	public async Task ChildHost_AcceptsSourceOwnedContextFlyoutAndAdvertisesItsToolboxItem()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var capabilities = await client.GetCapabilitiesAsync(timeout.Token);
		Assert.Contains(capabilities.Toolbox, item => item.Name == "ContextFlyout" && item.Category == "Components");
		Assert.Contains(capabilities.Toolbox, item => item.Name == "Flyout" && item.Category == "Components");
		Assert.Contains(capabilities.Toolbox, item => item.Name == "CommandBarFlyout" && item.Category == "Components");
		Assert.Contains(capabilities.Toolbox, item => item.Name == "MenuFlyoutItem" && item.Category == "Components");
		Assert.Contains(capabilities.Toolbox, item => item.Name == "ToggleMenuFlyoutItem" && item.Category == "Components");
		Assert.Contains(capabilities.Toolbox, item => item.Name == "MenuFlyoutSubItem" && item.Category == "Components");
		var xaml = $"""
		<Button xmlns="{Ns}" xmlns:x="{XNs}" x:Name="Target" Content="Open">
		    <Button.ContextFlyout>
		        <MenuFlyout x:Name="MenuFlyout1"><MenuFlyoutItem Text="Menu item" /></MenuFlyout>
		    </Button.ContextFlyout>
		</Button>
		""";

		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
	}

	[Fact]
	public async Task ChildHost_OpenAcceptsViewportThroughCommonDocumentRequest()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var snapshot = Document(client, Fixture("Viewport"));
		var viewport = new DesignerViewport { Width = 517, Height = 293, Dpi = 1.5 };

		var opened = await client.OpenAsync(snapshot, viewport, timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		Assert.NotNull(opened.Render);
		Assert.Equal(775, opened.Render!.Width);
		// The fixture root has no explicit Height, so it intentionally sizes to content instead
		// of the viewport's height. Width still proves the explicit request viewport was used.
		Assert.True(opened.Render.Height > 0);

		// A later source-only update must retain the explicitly accepted viewport rather than
		// reverting to the legacy SetViewport value that Document(client, ...) initialized.
		var updated = await client.UpdateAsync(Document(client, Fixture("Updated"), version: 2), timeout.Token);
		Assert.True(updated.Accepted, updated.Error);
		Assert.Equal(775, updated.Render!.Width);
	}

	/// <summary>
	/// Exercises the real macOS Skia child rather than only the XML rewriter: the child preloads
	/// this test assembly as its designed app, constructs the x:Class object, and assigns it to the
	/// parsed root's DataContext. If the rewritten x:Bind did not resolve, its raster would differ
	/// from the literal control rendering.
	/// </summary>
	[Fact]
	public async Task ChildHost_Renders_a_live_xBind_member_path_from_the_design_page_instance()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var appBin = AppContext.BaseDirectory;
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(
			Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"),
			timeout.Token, host, appBin);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage""
      xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80"">
  <TextBlock Text=""{{x:Bind Title}}"" FontSize=""24"" />
</Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80"">
  <TextBlock Text=""Live binding from page"" FontSize=""24"" />
</Grid>";
		var blank = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80"">
  <TextBlock Text="""" FontSize=""24"" />
</Grid>";

		var opened = await client.OpenAsync(Document(client, bound), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token);
		Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
		var empty = await client.UpdateAsync(Document(client, blank, version: 3), timeout.Token);
		Assert.True(empty.Accepted, empty.Error);
		Assert.NotEqual(empty.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_Renders_a_safe_root_xBind_function_from_the_design_page_instance()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var appBin = AppContext.BaseDirectory;
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"), timeout.Token, host, appBin);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage""
      xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80""><TextBlock Text=""{{x:Bind Shout(Title)}}"" FontSize=""24"" /></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80""><TextBlock Text=""LIVE BINDING FROM PAGE!"" FontSize=""24"" /></Grid>";

		var opened = await client.OpenAsync(Document(client, bound), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token);
		Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_Renders_a_root_xDataType_member_path_without_code_behind()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var appBin = AppContext.BaseDirectory;
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"), timeout.Token, host, appBin);
		var bound = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" x:DataType=""local:LiveBindingPage"" Width=""320"" Height=""80""><TextBlock Text=""{{x:Bind Title}}"" FontSize=""24"" /></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80""><TextBlock Text=""Live binding from page"" FontSize=""24"" /></Grid>";

		var opened = await client.OpenAsync(Document(client, bound), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token);
		Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_Renders_a_safe_root_static_xBind_function()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var appBin = AppContext.BaseDirectory;
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"), timeout.Token, host, appBin);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""80""><TextBlock Text=""{{x:Bind local:LiveBindingHelpers.Wrap(Title)}}"" FontSize=""24"" /></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""80""><TextBlock Text=""[Live binding from page]"" FontSize=""24"" /></Grid>";

		var opened = await client.OpenAsync(Document(client, bound), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token);
		Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_materializes_xDataType_template_items_from_the_design_page_instance()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var appBin = AppContext.BaseDirectory;
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"), timeout.Token, host, appBin);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage""
      xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120"">
  <ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Name}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView>
</Grid>";
		var unbound = bound.Replace(" x:Class=\"ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage\"", "", StringComparison.Ordinal);

		var populated = await client.OpenAsync(Document(client, bound), timeout.Token);
		Assert.True(populated.Accepted, populated.Error);
		var empty = await client.UpdateAsync(Document(client, unbound, version: 2), timeout.Token);
		Assert.True(empty.Accepted, empty.Error);
		Assert.NotEqual(empty.Render!.Data, populated.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_renders_template_member_values_not_just_item_containers()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var xaml = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Name}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var alternate = xaml.Replace("LiveBindingPage", "AlternateLiveBindingPage", StringComparison.Ordinal);

		var first = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(first.Accepted, first.Error);
		var second = await client.UpdateAsync(Document(client, alternate, version: 2), timeout.Token);
		Assert.True(second.Accepted, second.Error);
		Assert.NotEqual(first.Render!.Data, second.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_renders_template_xBind_function_after_materialization()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Shout(Name)}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""TEMPLATE ITEM ONE!"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""TEMPLATE ITEM TWO!"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_renders_static_template_xBind_function_after_materialization()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind local:LiveBindingHelpers.Wrap(Name)}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""[Template item one]"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""[Template item two]"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_renders_nested_template_xBind_function_arguments()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Shout(Shout(Name))}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""TEMPLATE ITEM ONE!!"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""TEMPLATE ITEM TWO!!"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_renders_uno_style_template_member_function()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Name.ToUpper()}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""TEMPLATE ITEM ONE"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""TEMPLATE ITEM TWO"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_renders_uno_style_template_static_format_function()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" xmlns:sys=""using:System"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind sys:String.Format('Formatted {{0}}', Name)}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""Formatted Template item one"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""Formatted Template item two"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_applies_template_xBind_converter_from_real_uno_resources()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><Grid.Resources><local:TemplatePrefixConverter x:Key=""prefix""/></Grid.Resources><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Name.ToUpper(), Converter={{StaticResource prefix}}}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""converter:TEMPLATE ITEM ONE"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""converter:TEMPLATE ITEM TWO"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_applies_template_xBind_target_null_value()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var bound = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock Text=""{{x:Bind Nothing(), TargetNullValue='(no value)'}}"" FontSize=""18"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var literal = $@"<Grid xmlns=""{Ns}"" xmlns:x=""{XNs}"" Width=""320"" Height=""120""><ListView Height=""120""><ListViewItem><TextBlock Text=""(no value)"" FontSize=""18"" /></ListViewItem><ListViewItem><TextBlock Text=""(no value)"" FontSize=""18"" /></ListViewItem></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, bound), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var expected = await client.UpdateAsync(Document(client, literal, version: 2), timeout.Token); Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, opened.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_writes_template_BindBack_to_the_item_setter()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)); var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"), Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var xaml = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.MutableBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}""><ListView.ItemTemplate><DataTemplate x:DataType=""local:MutableBindingItem""><StackPanel><TextBox Text=""{{x:Bind Name, Mode=TwoWay, BindBack=SetName}}""/><TextBlock Text=""{{x:Bind Name}}"" FontSize=""18""/></StackPanel></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var expectedXaml = xaml.Replace("MutableBindingPage", "MutableBindingPageAfter", StringComparison.Ordinal);
		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token); Assert.True(opened.Accepted, opened.Error);
		var edited = await client.SetPropertyAsync(opened.Version, "__od_xbind_0", "Text", "after", timeout.Token);
		Assert.True(edited.Accepted, edited.Error);
		var expected = await client.UpdateAsync(Document(client, expectedXaml, version: edited.Version + 1), timeout.Token);
		Assert.True(expected.Accepted, expected.Error);
		Assert.Equal(expected.Render!.Data, edited.Render!.Data);
	}

	[Fact]
	public async Task ChildHost_exposes_a_materialized_template_automation_marker()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var host = HostDll();
		using var client = await UnoDesignClient.StartAsync(Path.ChangeExtension(host, "runtimeconfig.json"),
			Path.ChangeExtension(host, "deps.json"), timeout.Token, host, AppContext.BaseDirectory);
		var xaml = $@"<Grid x:Class=""ICSharpCode.WinUIXamlDesigner.UnoHost.Tests.LiveBindingPage"" xmlns=""{Ns}"" xmlns:x=""{XNs}"" xmlns:local=""using:ICSharpCode.WinUIXamlDesigner.UnoHost.Tests"" xmlns:automation=""using:Microsoft.UI.Xaml.Automation"" Width=""320"" Height=""120""><ListView ItemsSource=""{{x:Bind Items}}"" Height=""120""><ListView.ItemTemplate><DataTemplate x:DataType=""local:LiveBindingItem""><TextBlock automation:AutomationProperties.AutomationId=""od-template-probe"" Text=""{{x:Bind Name}}"" /></DataTemplate></ListView.ItemTemplate></ListView></Grid>";
		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		Assert.Contains(Flatten(opened.Tree!), node => node.Properties.Any(property => property.Name == "AutomationId" && property.Value == "od-template-probe"));

		static IEnumerable<DesignerElementNode> Flatten(DesignerElementNode node)
			=> new[] { node }.Concat(node.Children.SelectMany(Flatten));
	}







	/// <summary>
	/// A named size preset is not Auto: its height is part of the requested viewport even when
	/// the page itself has only one short TextBlock. This suite can target either the Uno child or
	/// the Microsoft WinUI child (see <see cref="HostDll"/>), so it guards their shared DDP path.
	/// </summary>
	[Fact]
	public async Task ChildHost_FixedViewportPreservesWidthAndHeight()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var viewport = new DesignerViewport { Width = 1280, Height = 720, Dpi = 1.0, IsFixedSize = true };

		var opened = await client.OpenAsync(Document(client, Fixture("Short page")), viewport, timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		Assert.NotNull(opened.Render);
		Assert.Equal(1280, opened.Render!.Width);
		Assert.Equal(720, opened.Render.Height);
	}

	[Fact]
	public async Task ChildHost_PublishesMeasuredGridTracksInTheSnapshot()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var xaml = $"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}" x:Name="root" Width="300" Height="120">
		    <Grid.RowDefinitions>
		        <RowDefinition Height="40" />
		        <RowDefinition Height="*" />
		        <RowDefinition Height="20" />
		    </Grid.RowDefinitions>
		    <Grid.ColumnDefinitions>
		        <ColumnDefinition Width="80" />
		        <ColumnDefinition Width="*" />
		        <ColumnDefinition Width="50" />
		    </Grid.ColumnDefinitions>
		</Grid>
		""";

		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var tracks = Assert.IsType<DesignerGridGuides>(opened.Tree!.GridTracks);
		Assert.Collection(tracks.RowTracks,
			row => { Assert.Equal(0, row.Offset); Assert.Equal(40, row.Size); },
			row => { Assert.Equal(40, row.Offset); Assert.Equal(60, row.Size); },
			row => { Assert.Equal(100, row.Offset); Assert.Equal(20, row.Size); });
		Assert.Collection(tracks.ColumnTracks,
			column => { Assert.Equal(0, column.Offset); Assert.Equal(80, column.Size); },
			// The root is measured to the 320px presenter viewport in the headless host; this
			// deliberately asserts the resolved 190px star column, not source arithmetic based
			// on the document's Width attribute.
			column => { Assert.Equal(80, column.Offset); Assert.Equal(190, column.Size); },
			column => { Assert.Equal(270, column.Offset); Assert.Equal(50, column.Size); });
	}

	[Fact]
	public async Task ChildHost_DesignDataChangesOnlyThePreviewAndPreservesTheSourceSnapshot()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var blank = $"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}">
		    <ListView x:Name="items" />
		</Grid>
		""";
		var designData = $"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}"
		      xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
		      xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
		      mc:Ignorable="d" d:DesignWidth="410" d:DesignHeight="125">
		    <ListView x:Name="items" d:DesignData="3;Alpha,Beta,Gamma" />
		</Grid>
		""";

		var emptyPreview = await client.OpenAsync(Document(client, blank), timeout.Token);
		Assert.True(emptyPreview.Accepted, emptyPreview.Error);
		var preview = await client.UpdateAsync(Document(client, designData, version: 2), timeout.Token);
		Assert.True(preview.Accepted, preview.Error);
		Assert.NotNull(preview.Render);
		Assert.Equal(410, preview.Render!.Width);
		Assert.Equal(125, preview.Render.Height);
		// Placeholder items are injected into the child-only XDocument, so they must alter the
		// raster but never become an authored source edit.
		Assert.NotEqual(emptyPreview.Render!.Data, preview.Render.Data);
		var flushed = await client.FlushAsync(2, timeout.Token);
		var source = Assert.Single(flushed.Files).Text;
		Assert.Contains("d:DesignData=\"3;Alpha,Beta,Gamma\"", source, StringComparison.Ordinal);
		Assert.Contains("d:DesignWidth=\"410\"", source, StringComparison.Ordinal);
		Assert.DoesNotContain("<String", source, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_NonVisualRootDiagnosticRetainsThePrimarySourceFile()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var xaml = $"<ResourceDictionary xmlns=\"{Ns}\" xmlns:x=\"{XNs}\"/>";

		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		var diagnostic = Assert.Single(opened.Diagnostics);
		Assert.Equal("MainPage.xaml", diagnostic.FileName);
		Assert.Contains("no visual root", diagnostic.Message, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task ChildHost_MalformedXamlReportsASourceDiagnosticWithoutTerminatingTheSession()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var malformed = $"<Grid xmlns=\"{Ns}\" xmlns:x=\"{XNs}\"><TextBlock";

		var failed = await client.OpenAsync(Document(client, malformed), timeout.Token);

		Assert.False(failed.Accepted);
		var diagnostic = Assert.Single(failed.Diagnostics);
		Assert.Equal("MainPage.xaml", diagnostic.FileName);
		Assert.False(string.IsNullOrWhiteSpace(diagnostic.Message));
		Assert.True(diagnostic.Line >= 0);
		Assert.True(diagnostic.EndColumn == 0 || diagnostic.EndColumn > diagnostic.Column);
		Assert.True(client.IsAlive);
	}

	[Theory]
	[InlineData(0, 0, 320, 1.0)]
	[InlineData(23, 17, 320, 1.0)]
	[InlineData(23, 17, 1280, 1.0)]
	[InlineData(23, 17, 320, 2.0)]
	[InlineData(0, 0, 1280, 1.0, true)]
	[InlineData(0, 0, 1280, 2.0, true)]
	public async Task ChildHost_GeometryMatchesRasterPixels(int translateX, int translateY, int designWidth, double dpi, bool settingsCard = false, string? galleryTarget = null)
	{
		// SettingsCard comes from the CommunityToolkit settings controls, which only an app output
		// directory supplies (--appbin); without one the type cannot resolve and the load is rejected.
		if (settingsCard && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OD_GEOMETRY_APP_BIN")))
			Assert.Skip("Set OD_GEOMETRY_APP_BIN to an app output directory containing CommunityToolkit.WinUI.Controls.SettingsControls.");
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var xaml = $"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}" Background="White" Width="{designWidth}" Height="240">
		    <Canvas>
		        <Border x:Name="marker" Canvas.Left="110" Canvas.Top="70" Width="60" Height="40" Background="#FFFF00FF">
		            <Border.RenderTransform><TranslateTransform X="{translateX}" Y="{translateY}"/></Border.RenderTransform>
		        </Border>
		    </Canvas>
		</Grid>
		""";
		if (settingsCard) xaml = $"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}" xmlns:toolkit="using:CommunityToolkit.WinUI.Controls" Background="White" Width="{designWidth}" Height="753">
		    <ScrollView Margin="0,62,0,0">
		        <Border Padding="36,0">
		            <StackPanel MaxWidth="1064" Spacing="4">
		                <Border Height="274"/>
		                <toolkit:SettingsCard Header="Manage samples" Description="Clear your recent or favorite samples">
		                    <StackPanel Orientation="Horizontal" Spacing="8">
		                        <Button MinWidth="120" Content="Clear recents"/>
		                        <Button x:Name="marker" MinWidth="120" Content="Remove favorites" Background="#FFFF00FF" BorderThickness="0" CornerRadius="0"/>
		                    </StackPanel>
		                </toolkit:SettingsCard>
		            </StackPanel>
		        </Border>
		    </ScrollView>
		</Grid>
		""";
		if (galleryTarget != null) {
			var path = Environment.GetEnvironmentVariable("OD_GEOMETRY_GALLERY_PAGE");
			Assert.True(File.Exists(path), "Set OD_GEOMETRY_GALLERY_PAGE to SettingsPage.xaml.");
			var xml = System.Xml.Linq.XDocument.Load(path!);
			if (Environment.GetEnvironmentVariable("OD_GEOMETRY_NO_TRANSITIONS") == "1")
				foreach (var transition in xml.Descendants().Where(e => e.Name.LocalName.EndsWith(".ChildrenTransitions", StringComparison.Ordinal)).ToArray()) transition.Remove();
			var target = xml.Descendants().Single(e => (string?)e.Attribute(System.Xml.Linq.XName.Get("Name", XNs)) == galleryTarget);
			target.SetAttributeValue("Background", "#FFFF00FF");
			target.SetAttributeValue("BorderBrush", "#FFFF00FF");
			target.SetAttributeValue("CornerRadius", "0");
			xaml = xml.ToString();
		}
		var document = Document(client, xaml);
		client.SetViewport(designWidth, 240, dpi);
		var state = await client.OpenAsync(document, timeout.Token);
		Assert.True(state.Accepted, state.Error);
		Assert.NotNull(state.Render);
		var frame = state.Render!;
		var pixels = DesignerFrameCodec.DecodeBgra32(frame);
		var left = frame.Width; var top = frame.Height; var right = -1; var bottom = -1;
		for (var y = 0; y < frame.Height; y++)
			for (var x = 0; x < frame.Width; x++) {
				var i = (y * frame.Width + x) * 4;
				if (pixels[i] > 240 && pixels[i + 1] < 15 && pixels[i + 2] > 240 && pixels[i + 3] > 240) {
					left = Math.Min(left, x); top = Math.Min(top, y);
					right = Math.Max(right, x); bottom = Math.Max(bottom, y);
				}
			}
		Assert.True(right >= left, "Rendered frame contains no magenta marker.");
		var node = FindByName(state.Tree!, galleryTarget ?? "marker")!;
		var error = Math.Max(Math.Max(Math.Abs(node.X * dpi - left), Math.Abs(node.Y * dpi - top)),
			Math.Max(Math.Abs((node.X + node.Width) * dpi - right - 1), Math.Abs((node.Y + node.Height) * dpi - bottom - 1)));
		Assert.True(error <= 1, $"Frame={frame.Width}x{frame.Height}; raster=({left},{top},{right + 1},{bottom + 1}); tree=({node.X},{node.Y},{node.X + node.Width},{node.Y + node.Height}); max edge error={error}");
		var hit = await client.HitTestAsync(1, (left + right + 1) / (2 * dpi), (top + bottom + 1) / (2 * dpi), timeout.Token);
		Assert.Contains(galleryTarget ?? "marker", hit.Chain);
	}

	[Fact(Explicit = true)]
	public async Task GallerySettings_ButtonsMatchRasterPixels()
	{
		foreach (var target in new[] { "ClearRecentBtn", "UnfavoriteBtn" })
			foreach (var dpi in new[] { 1.0, 2.0 })
				await ChildHost_GeometryMatchesRasterPixels(0, 0, 1280, dpi, galleryTarget: target);
	}

	[Fact]
	public async Task ToolboxMeasurementUsesCanvasResourcesWithoutChangingTheDocument()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var xaml = $"<Canvas xmlns=\"{Ns}\" xmlns:x=\"{XNs}\" x:Name=\"target\" Width=\"320\" Height=\"200\"><Canvas.Resources><Style TargetType=\"Button\"><Setter Property=\"MinWidth\" Value=\"137\" /></Style></Canvas.Resources><TextBlock x:Name=\"marker\" Text=\"existing\" /></Canvas>";
		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);
		var size = await client.MeasureToolboxAsync("target", $"<Button xmlns=\"{Ns}\" Content=\"Button\" />", timeout.Token);
		Assert.NotNull(size);
		Assert.True(size.Width >= 137 && size.Height > 0, $"Canvas style was not applied: {size.Width}x{size.Height}");
		var flushed = await client.FlushAsync(1, timeout.Token);
		Assert.Contains(flushed.Files, file => file.Text == xaml);
		var hit = await client.HitTestAsync(1, 1, 1, timeout.Token);
		Assert.DoesNotContain("Button", hit.Chain);
	}

	[Fact]
	public async Task ChildHost_PublishesMeasuredCanvasPositionInsets()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var xaml = $"""
		<Canvas xmlns="{Ns}" xmlns:x="{XNs}" Width="320" Height="200">
		    <Border x:Name="marker" Canvas.Left="110" Canvas.Top="70" Width="60" Height="40" />
		</Canvas>
		""";
		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);

		Assert.True(opened.Accepted, opened.Error);
		var insets = FindByName(opened.Tree!, "marker")!.LayoutInsets;
		Assert.NotNull(insets);
		Assert.Equal("CanvasPosition", insets!.Kind);
		Assert.Equal(110, insets.Left, 3);
		Assert.Equal(70, insets.Top, 3);
		Assert.Equal(150, insets.Right, 3);
		Assert.Equal(90, insets.Bottom, 3);
	}

	[Fact]
	public async Task ChildHost_HandshakesAndOpensUpdatesFlushesASession()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		Assert.True(client.IsAlive);
		Assert.NotEqual(Environment.ProcessId, client.ProcessId);
		Assert.IsAssignableFrom<IDesignHostEventBinding>(client);
		Assert.IsAssignableFrom<IDesignHostBounds>(client);
		Assert.IsAssignableFrom<IDesignHostHitTesting>(client);

		var opened = await client.OpenAsync(Document(client, Fixture("Hello")), timeout.Token);
		Assert.True(opened.Accepted);
		Assert.NotNull(opened.Tree);
		Assert.NotNull(opened.Render);
		Assert.False(string.IsNullOrEmpty(opened.Render!.Data));
		var hit = await client.HitTestAsync(1, 4, 4, timeout.Token);
		Assert.NotNull(hit);

		var updated = await client.UpdateAsync(Document(client, Fixture("Updated"), 2), timeout.Token);
		Assert.True(updated.Accepted);
		Assert.NotNull(updated.Tree);
		Assert.NotNull(updated.Render);
		// The rendered frame carries no reliable monotonic sequence on this backend (Sequence
		// is not populated by the Uno child) - a changed document produces a different
		// compressed frame, which is the useful proxy that a fresh render actually happened.
		Assert.NotEqual(opened.Render.Data, updated.Render!.Data);

		var flushed = await client.FlushAsync(2, timeout.Token);
		var document = Assert.Single(flushed.Files);
		Assert.Contains("Updated", document.Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_SupportsElementMutationRpcs()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Document(client, Fixture("Hello")), timeout.Token);
		Assert.True(opened.Accepted);

		var edited = await client.SetPropertyAsync(1, "greeting", "Text", "Edited", timeout.Token);
		Assert.True(edited.Accepted);
		Assert.NotNull(edited.Render);
		Assert.NotEqual(opened.Render!.Data, edited.Render!.Data);

		var badProperty = await client.SetPropertyAsync(1, "doesNotExist", "Text", "x", timeout.Token);
		Assert.False(badProperty.Accepted);
		Assert.False(string.IsNullOrEmpty(badProperty.Error));

		var resized = await client.SetBoundsAsync(1, "greeting", 0, 0, 150, 40, timeout.Token);
		Assert.True(resized.Accepted);

		var eventBound = await client.SetEventAsync(1, "greeting", "PointerPressed", "greeting_PointerPressed", timeout.Token);
		Assert.True(eventBound.Accepted);

		var badEvent = await client.SetEventAsync(1, "greeting", "NotARealEvent", "handler", timeout.Token);
		Assert.False(badEvent.Accepted);

		var itemXaml = $"""<Button xmlns="{Ns}" xmlns:x="{XNs}" x:Name="tempButton" Content="Temp"/>""";
		var added = await client.AddElementAsync(1, "root", new DesignerToolboxItemInfo { Template = itemXaml }, "tempButton", 10, 10, cancellationToken: timeout.Token);
		Assert.True(added.Accepted);

		var deleted = await client.DeleteElementsAsync(1, new[] { "tempButton" }, timeout.Token);
		Assert.True(deleted.Accepted);

		var deleteMissing = await client.DeleteElementsAsync(1, new[] { "tempButton" }, timeout.Token);
		Assert.False(deleteMissing.Accepted);
		Assert.False(string.IsNullOrEmpty(deleteMissing.Error));

		var renamed = await client.RenameAsync(1, "greeting", "greeting2", timeout.Token);
		Assert.True(renamed.Accepted);

		var staleNameLookup = await client.SetPropertyAsync(1, "greeting", "Text", "y", timeout.Token);
		Assert.False(staleNameLookup.Accepted);

		var newNameLookup = await client.SetPropertyAsync(1, "greeting2", "Text", "y", timeout.Token);
		Assert.True(newNameLookup.Accepted);
	}

	/// <summary>
	/// Tree nodes must report whether they are actually ON SCREEN, because the AddIn positions
	/// overlays (tab-order badges today) from each node's X/Y. A hidden element still reports the
	/// coordinates it WOULD occupy, so an overlay drawn for one lands on top of whatever IS
	/// showing there - and for a tab control, every tab's content occupies the same rect. The
	/// WinForms surface shipped exactly that bug in its always-on outlines and name tags, where it
	/// read as "the designer renders the wrong tab" and cost hours before anyone checked which
	/// LAYER the wrong pixels came from. See DesignerElementNode.IsVisible.
	///
	/// WinUI has no WPF-style UIElement.IsVisible, so the host folds Visibility up the visual tree
	/// itself; a collapsed element stays IN that tree (collapsing is not removal), which is exactly
	/// why its children would otherwise be reported as on screen.
	/// </summary>
	[Fact]
	public async Task Tree_ReportsWhetherEachElementIsActuallyOnScreen()
	{
		var xaml = $"""
			<Grid xmlns="{Ns}" xmlns:x="{XNs}" x:Name="root">
			    <StackPanel x:Name="shownPanel">
			        <TextBlock x:Name="shownChild" Text="visible"/>
			    </StackPanel>
			    <StackPanel x:Name="collapsedPanel" Visibility="Collapsed">
			        <TextBlock x:Name="hiddenChild" Text="hidden"/>
			    </StackPanel>
			</Grid>
			""";

		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(opened.Accepted);
		Assert.NotNull(opened.Tree);

		Assert.True(FindByName(opened.Tree!, "shownPanel")!.IsVisible);
		Assert.True(FindByName(opened.Tree!, "shownChild")!.IsVisible);

		// The collapsed container...
		Assert.False(FindByName(opened.Tree!, "collapsedPanel")!.IsVisible);
		// ...and its child, whose OWN Visibility is Visible - the case that only an ancestor walk
		// catches, and the one that produced phantom overlays.
		Assert.False(FindByName(opened.Tree!, "hiddenChild")!.IsVisible);
	}

	static DesignerElementNode? FindByName(DesignerElementNode node, string name)
	{
		if (node.Name == name)
			return node;
		foreach (var child in node.Children)
		{
			if (FindByName(child, name) is { } found)
				return found;
		}
		return null;
	}

	[Fact]
	public async Task StaleMutations_AreRejectedAndCannotOverwriteNewerSource()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var client = await StartAsync(timeout.Token);
		Assert.True((await client.OpenAsync(Document(client, Fixture("Hello")), timeout.Token)).Accepted);

		var updated = await client.UpdateAsync(Document(client, Fixture("Newer"), 2), timeout.Token);
		Assert.True(updated.Accepted, updated.Error);
		var staleUpdate = await client.UpdateAsync(Document(client, Fixture("Older"), 1), timeout.Token);
		Assert.False(staleUpdate.Accepted);
		Assert.Contains("Stale base version", staleUpdate.Error, StringComparison.Ordinal);

		// DDP's baseVersion is source authority, not merely a render hint. A delayed edit
		// from version 1 must be rejected after session/update has accepted version 2.
		foreach (var (name, stale) in new (string, DesignerSessionState)[] {
			("set-property", await client.SetPropertyAsync(1, "greeting", "Text", "Clobbered", timeout.Token)),
			("set-bounds", await client.SetBoundsAsync(1, "greeting", 0, 0, 11, 22, timeout.Token)),
			("delete-elements", await client.DeleteElementsAsync(1, new[] { "greeting" }, timeout.Token)),
			("rename", await client.RenameAsync(1, "greeting", "clobbered", timeout.Token)),
			("theme", await client.SetThemeAsync(1, "Dark", timeout.Token)),
			("go-to-state", await client.GoToStateAsync(1, "CommonStates", "Normal", timeout.Token)),
		})
		{
			Assert.False(stale.Accepted, $"design/{name} accepted a stale base version");
			Assert.Contains("Stale base version", stale.Error, StringComparison.Ordinal);
		}

		var flushed = await client.FlushAsync(2, timeout.Token);
		var text = Assert.Single(flushed.Files).Text;
		Assert.Contains("Newer", text, StringComparison.Ordinal);
		Assert.DoesNotContain("Clobbered", text, StringComparison.Ordinal);
		Assert.DoesNotContain("clobbered", text, StringComparison.Ordinal);
		Assert.Contains("x:Name=\"greeting\"", text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ChildHost_SupportsIndependentLifetimes()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var first = await StartAsync(timeout.Token);
		var second = await StartAsync(timeout.Token);
		try {
			Assert.NotEqual(first.ProcessId, second.ProcessId);
			Assert.NotEqual(first.SessionId, second.SessionId);

			Assert.True((await first.OpenAsync(Document(first, Fixture("First")), timeout.Token)).Accepted);
			Assert.True((await second.OpenAsync(Document(second, Fixture("Second")), timeout.Token)).Accepted);

			var firstPid = first.ProcessId;
			first.Dispose();
			await WaitForExitAsync(firstPid, timeout.Token);

			Assert.True(second.IsAlive);
			var flushed = await second.FlushAsync(1, timeout.Token);
			Assert.Contains(flushed.Files, item => item.Text.Contains("Second", StringComparison.Ordinal));
		} finally {
			first.Dispose();
			second.Dispose();
		}
	}

	[Fact]
	public async Task SharedHost_UsesOneUnoApplicationAndKeepsDocumentsIsolated()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		var first = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll());
		var second = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll());
		try {
			Assert.Equal(first.ProcessId, second.ProcessId);
			Assert.Equal(first.SessionId, second.SessionId);
			Assert.NotEqual(first.DocumentId, second.DocumentId);
			var firstOpened = await first.OpenAsync(Document(first, Fixture("First")), timeout.Token);
			Assert.True(firstOpened.Accepted);
			Assert.True((await second.OpenAsync(Document(second, Fixture("Second")), timeout.Token)).Accepted);
			var edited = await first.SetPropertyAsync(1, "greeting", "Text", "First edited", timeout.Token);
			Assert.True(edited.Accepted);
			Assert.NotEqual(firstOpened.Render!.Data, edited.Render!.Data);
			Assert.Contains("First", (await first.FlushAsync(1, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
			var sibling = (await second.FlushAsync(1, timeout.Token)).Files.Single().Text;
			Assert.Contains("Second", sibling, StringComparison.Ordinal);
			Assert.DoesNotContain("First edited", sibling, StringComparison.Ordinal);
			first.Dispose();
			Assert.True(second.IsAlive);
			Assert.Contains("Second", (await second.FlushAsync(1, timeout.Token)).Files.Single().Text, StringComparison.Ordinal);
		} finally {
			first.Dispose();
			second.Dispose();
		}
	}

	[Fact]
	public async Task SharedHost_RecoversEveryOpenDocumentAfterTheChildExits()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var first = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll());
		using var second = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll());
		var recoveryViewport = new DesignerViewport { Width = 517, Height = 293, Dpi = 1.5 };
		var firstOpened = await first.OpenAsync(Document(first, Fixture("First")), recoveryViewport, timeout.Token);
		Assert.True(firstOpened.Accepted, firstOpened.Error);
		Assert.Equal(775, firstOpened.Render!.Width);
		Assert.True((await second.OpenAsync(Document(second, Fixture("Second")), timeout.Token)).Accepted);
		var failedProcessId = first.ProcessId;

		first.TerminateHost();
		await WaitUntilAsync(() => first.RecoveryCount > 0 && second.RecoveryCount > 0
			&& first.IsAlive && second.IsAlive && first.ProcessId != failedProcessId, timeout.Token);

		Assert.Equal(first.ProcessId, second.ProcessId);
		Assert.NotEqual(failedProcessId, first.ProcessId);
		// Document(first, ...) initializes the legacy mutable viewport to 320×240. The update
		// must nevertheless keep using the explicit 517×293 viewport recorded before the crash.
		var afterRecovery = await first.UpdateAsync(Document(first, Fixture("First recovered"), version: 2), timeout.Token);
		Assert.True(afterRecovery.Accepted, afterRecovery.Error);
		Assert.Equal(775, afterRecovery.Render!.Width);
		Assert.Contains("First", Assert.Single((await first.FlushAsync(2, timeout.Token)).Files).Text, StringComparison.Ordinal);
		var sibling = Assert.Single((await second.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.Contains("Second", sibling, StringComparison.Ordinal);
		Assert.DoesNotContain("First", sibling, StringComparison.Ordinal);
	}

	[Fact]
	public async Task SharedHost_AppBinDocumentReplaysForcedVisualStateAfterTheChildExits()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		// Use this built test application as the designed app output.  It gives the launch the
		// same --appbin shape as a real project (including a runtimeconfig/deps pair), rather than
		// exercising recovery only with the host's fallback dependency context.
		using var client = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll(), AppContext.BaseDirectory);
		var xaml = $"""
		<Grid xmlns="{Ns}" xmlns:x="{XNs}" x:Name="root">
		    <VisualStateManager.VisualStateGroups>
		        <VisualStateGroup x:Name="PreviewStates">
		            <VisualState x:Name="BluePreview" />
		        </VisualStateGroup>
		    </VisualStateManager.VisualStateGroups>
		</Grid>
		""";
		var opened = await client.OpenAsync(Document(client, xaml), timeout.Token);
		Assert.True(opened.Accepted, opened.Error);

		var forced = await client.GoToStateAsync(opened.Version, "PreviewStates", "BluePreview", timeout.Token);
		Assert.True(forced.Accepted, forced.Error);
		Assert.Contains(forced.VisualStateGroups, group => group.Name == "PreviewStates" && group.CurrentState == "BluePreview");

		DesignerSessionState? recovered = null;
		client.Recovered += (_, state) => recovered = state;
		var failedProcessId = client.ProcessId;
		client.TerminateHost();
		await WaitUntilAsync(() => client.RecoveryCount > 0 && client.IsAlive && client.ProcessId != failedProcessId && recovered != null, timeout.Token);

		Assert.NotNull(recovered);
		Assert.True(recovered!.Accepted, recovered.Error);
		Assert.Contains(recovered.VisualStateGroups, group => group.Name == "PreviewStates" && group.CurrentState == "BluePreview");
	}

	[Fact]
	public async Task SharedHost_RecoveryKeepsTheLastAcceptedSnapshotAfterARejectedUpdate()
	{
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
		using var first = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll());
		using var second = await UnoDesignClient.AcquireSharedAsync("", "", timeout.Token, HostDll());
		Assert.True((await first.OpenAsync(Document(first, Fixture("Initial")), timeout.Token)).Accepted);
		Assert.True((await first.UpdateAsync(Document(first, Fixture("Newer"), 2), timeout.Token)).Accepted);
		var stale = await first.UpdateAsync(Document(first, Fixture("Older"), 1), timeout.Token);
		Assert.False(stale.Accepted);
		Assert.True((await second.OpenAsync(Document(second, Fixture("Sibling")), timeout.Token)).Accepted);
		var failedProcessId = first.ProcessId;

		first.TerminateHost();
		await WaitUntilAsync(() => first.RecoveryCount > 0 && second.RecoveryCount > 0
			&& first.IsAlive && second.IsAlive && first.ProcessId != failedProcessId, timeout.Token);

		// session/open establishes a fresh child-side version sequence; the recovered source,
		// rather than the new session's initial version number, is the authority under test.
		var recovered = Assert.Single((await first.FlushAsync(1, timeout.Token)).Files).Text;
		Assert.Contains("Newer", recovered, StringComparison.Ordinal);
		Assert.DoesNotContain("Older", recovered, StringComparison.Ordinal);
		Assert.Contains("Sibling", Assert.Single((await second.FlushAsync(1, timeout.Token)).Files).Text,
			StringComparison.Ordinal);
	}

	static async Task WaitForExitAsync(int processId, CancellationToken cancellationToken)
	{
		while (true) {
			try {
				if (System.Diagnostics.Process.GetProcessById(processId).HasExited) return;
			} catch (ArgumentException) { return; }
			await Task.Delay(25, cancellationToken);
		}
	}

	static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
	{
		using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		wait.CancelAfter(TimeSpan.FromSeconds(30));
		while (!condition())
			await Task.Delay(25, wait.Token);
	}
}

public sealed class LiveBindingPage
{
	public string Title => "Live binding from page";
	public string Shout(string value) => value.ToUpperInvariant() + "!";
	public IReadOnlyList<LiveBindingItem> Items { get; } = [new("Template item one"), new("Template item two")];
}

public sealed record LiveBindingItem(string Name)
{
	public string Shout(string value) => value.ToUpperInvariant() + "!";
	public string? Nothing() => null;
}

public sealed class AlternateLiveBindingPage
{
	public IReadOnlyList<LiveBindingItem> Items { get; } = [new("Other row alpha"), new("Other row beta")];
}

public static class LiveBindingHelpers
{
	public static string Wrap(string value) => "[" + value + "]";
}

public sealed class MutableBindingPage
{
	public IReadOnlyList<MutableBindingItem> Items { get; } = [new MutableBindingItem("before")];
}

public sealed class MutableBindingPageAfter
{
	public IReadOnlyList<MutableBindingItem> Items { get; } = [new MutableBindingItem("after")];
}

public sealed class MutableBindingItem : System.ComponentModel.INotifyPropertyChanged
{
	string name;
	public MutableBindingItem(string value) => name = value;
	public string Name { get => name; set { name = value; PropertyChanged?.Invoke(this, new(nameof(Name))); } }
	public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
	public void SetName(string value) => Name = value;
}

public sealed class TemplatePrefixConverter : Microsoft.UI.Xaml.Data.IValueConverter
{
	public object Convert(object value, Type targetType, object parameter, string language) => "converter:" + value;
	public object ConvertBack(object value, Type targetType, object parameter, string language) => value;
}
