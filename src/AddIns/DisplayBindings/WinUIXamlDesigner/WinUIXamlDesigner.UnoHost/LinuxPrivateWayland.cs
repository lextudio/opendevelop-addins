#if !__IOS__ && !__ANDROID__
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Xaml;
using Uno.UI.Hosting;

namespace ICSharpCode.WinUIXamlDesigner.UnoHost
{
	/// <summary>
	/// The whole Linux desktop display path of the Uno host: private native Wayland with its own headless
	/// compositor when the designed app provides one, and X11/XWayland otherwise. This file is the only
	/// definition of <c>LinuxDisplay</c>, so the platform guard and the partial's members cannot drift apart.
	/// </summary>
	static partial class LinuxDisplay
	{
		static Process? compositor;
		static string? runtimeDirectory;
		static string? previousRuntime, previousDisplay, previousSocket;
		[DllImport("libc", SetLastError = true)] static extern int setenv(string name, string value, int overwrite);
		[DllImport("libc", SetLastError = true)] static extern int unsetenv(string name);
		public static bool UsingPrivateWayland { get; private set; }
		public static bool TryingPrivateWayland => compositor != null;
		// Set only after Uno.UI.Runtime.Wayland's UseWayland accepted the builder. HostSelected must
		// not infer the backend from the built host's type name: if that name changed, a registered
		// Wayland host would be mistaken for X11, its compositor killed, and the parent would never
		// learn that Wayland failed (design/backend would answer "other").
		static bool waylandRegistered;

		public static IUnoPlatformHostBuilder Configure(IUnoPlatformHostBuilder builder)
		{
			if (Environment.GetEnvironmentVariable("OD_UNO_FORCE_X11") != "1"
			    && LinuxHostSelection.IsWaylandSession(
			        Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
			        Environment.GetEnvironmentVariable("WAYLAND_SOCKET"),
			        Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"))
			    && FindWaylandRegistration() is { } useWayland && StartPrivateCompositor()) {
				try {
					builder = (IUnoPlatformHostBuilder)useWayland.Invoke(null, new object[] { builder })!;
					waylandRegistered = true;
					Console.Error.WriteLine("design-host: registered native Wayland with an isolated headless compositor; X11 is the fallback.");
				} catch (Exception e) {
					Console.Error.WriteLine("design-host: native Wayland registration failed: " + e.GetBaseException().Message);
					StopPrivateCompositor();
				}
			}
			return LinuxHostSelection.Select(waylandRegistered, HasX11()) switch {
				LinuxHostSelection.Backend.PrivateWayland => builder,
				LinuxHostSelection.Backend.X11 => builder.UseX11(),
				_ => throw new InvalidOperationException("Uno designer could not start a private native Wayland compositor or connect to X11. Install sway for native Wayland, or enable XWayland and set DISPLAY, then reopen the designer.")
			};
		}

		static MethodInfo? FindWaylandRegistration()
		{
			try {
				// A 7.2 project's dependency graph provides this assembly. Older Uno hosts have no
				// Wayland backend, so their ordinary X11 path stays independent of this optional DLL.
				var assembly = Assembly.Load("Uno.UI.Runtime.Wayland");
				return assembly.GetType("Uno.UI.Hosting.HostBuilder")?.GetMethod("UseWayland", new[] { typeof(IUnoPlatformHostBuilder) });
			} catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException or TypeLoadException) {
				return null;
			}
		}

		static bool StartPrivateCompositor()
		{
			previousRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
			previousDisplay = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
			previousSocket = Environment.GetEnvironmentVariable("WAYLAND_SOCKET");
			try {
				runtimeDirectory = Path.Combine(Path.GetTempPath(), "od-uno-wayland-" + Guid.NewGuid().ToString("N"));
				Directory.CreateDirectory(runtimeDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
				var config = Path.Combine(runtimeDirectory, "sway.conf");
				File.WriteAllText(config, "output HEADLESS-1 resolution 1280x800\nseat seat0 fallback true\n");
				var start = new ProcessStartInfo("/bin/sh") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
				// The watcher also terminates sway if the design child is killed without running its exit handlers.
				start.ArgumentList.Add("-c");
				start.ArgumentList.Add("sway --unsupported-gpu -c \"$1\" & child=$!; trap 'kill $child 2>/dev/null; rm -rf -- \"${1%/*}\"' EXIT HUP INT TERM; while kill -0 \"$2\" 2>/dev/null && kill -0 \"$child\" 2>/dev/null; do sleep 1; done; kill \"$child\" 2>/dev/null; wait \"$child\" 2>/dev/null");
				start.ArgumentList.Add("od-uno-sway");
				start.ArgumentList.Add(config);
				start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
				start.Environment["XDG_RUNTIME_DIR"] = runtimeDirectory;
				start.Environment["WLR_BACKENDS"] = "headless";
				start.Environment["WLR_RENDERER"] = "pixman";
				start.Environment["WLR_LIBINPUT_NO_DEVICES"] = "1";
				start.Environment.Remove("WAYLAND_DISPLAY");
				start.Environment.Remove("WAYLAND_SOCKET");
				start.Environment.Remove("DISPLAY");
				start.Environment.Remove("SWAYSOCK");
				compositor = Process.Start(start) ?? throw new InvalidOperationException("Could not start the compositor.");
				compositor.OutputDataReceived += (_, _) => { };
				compositor.ErrorDataReceived += (_, _) => { };
				compositor.BeginOutputReadLine();
				compositor.BeginErrorReadLine();
				for (int attempt = 0; attempt < 50 && !compositor.HasExited; attempt++) {
					var socket = Directory.EnumerateFiles(runtimeDirectory, "wayland-*")
						.FirstOrDefault(path => !path.EndsWith(".lock", StringComparison.Ordinal));
					if (socket != null) {
						SetEnvironment("XDG_RUNTIME_DIR", runtimeDirectory);
						SetEnvironment("WAYLAND_DISPLAY", Path.GetFileName(socket));
						SetEnvironment("WAYLAND_SOCKET", null);
						AppDomain.CurrentDomain.ProcessExit += (_, _) => StopPrivateCompositor();
						return true;
					}
					Thread.Sleep(100);
				}
			} catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) {
				Console.Error.WriteLine("design-host: private Wayland compositor unavailable: " + e.Message);
			}
			StopPrivateCompositor();
			return false;
		}

		public static void HostSelected(object host)
		{
			UsingPrivateWayland = LinuxHostSelection.UsesPrivateWayland(waylandRegistered, compositor != null);
			Console.Error.WriteLine("design-host: selected " + host.GetType().FullName + (UsingPrivateWayland ? " (private Wayland)" : ""));
			if (!UsingPrivateWayland && compositor != null) StopPrivateCompositor();
		}

		public static void Abort() => StopPrivateCompositor();

		static void StopPrivateCompositor()
		{
			waylandRegistered = false;
			SetEnvironment("XDG_RUNTIME_DIR", previousRuntime);
			SetEnvironment("WAYLAND_DISPLAY", previousDisplay);
			SetEnvironment("WAYLAND_SOCKET", previousSocket);
			if (compositor != null) {
				try { if (!compositor.HasExited) compositor.Kill(entireProcessTree: true); compositor.WaitForExit(2000); } catch (InvalidOperationException) { }
				compositor.Dispose();
				compositor = null;
			}
			if (runtimeDirectory != null) {
				try { Directory.Delete(runtimeDirectory, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
				runtimeDirectory = null;
			}
		}

		static void SetEnvironment(string name, string? value)
		{
			// libwayland reads libc's environment, which is distinct from .NET's cached view.
			Environment.SetEnvironmentVariable(name, value);
			if (value == null) unsetenv(name); else setenv(name, value, 1);
		}

		[DllImport("libX11.so.6")] static extern int XInitThreads();
		[DllImport("libX11.so.6")] static extern nint XOpenDisplay(nint name);
		[DllImport("libX11.so.6")] static extern int XCloseDisplay(nint display);
		[DllImport("libX11.so.6")] static extern int XUnmapWindow(nint display, nint window);
		[DllImport("libX11.so.6")] static extern int XFlush(nint display);

		public static bool HasX11()
		{
			try {
				XInitThreads();
				var display = XOpenDisplay(0);
				if (display == 0) return false;
				XCloseDisplay(display);
				return true;
			} catch (DllNotFoundException) { return false; }
		}

		public static void HideX11(Window window)
		{
			// XWayland's compositor may ignore requests to move the window offscreen. Unmapping
			// the actual X11 top-level keeps the Uno tree alive and RenderTargetBitmap usable.
			// One display connection lives as long as the window: a once-a-second watchdog must not
			// open and close an X connection forever. Dispatcher timers and Closed run on the UI
			// thread, so the connection is only touched from one thread.
			var display = XOpenDisplay(0);
			if (display == 0) return;
			void Unmap() {
				if (Uno.UI.Xaml.WindowHelper.GetNativeWindow(window) is not Uno.UI.NativeElementHosting.X11NativeWindow native
				    || native.WindowId == IntPtr.Zero) return;
				XUnmapWindow(display, native.WindowId);
				XFlush(display);
			}
			// Keep watching for the designer's lifetime: the native window can be remapped or
			// recreated later (theme/DPI change, a new top-level), and a watchdog that stopped after
			// the first ten seconds would let that window appear on the user's desktop. Poll fast
			// while the window is being created, then once a second; XUnmapWindow on an already
			// unmapped window is a no-op.
			var timer = window.DispatcherQueue.CreateTimer();
			timer.Interval = TimeSpan.FromMilliseconds(100);
			int ticks = 0;
			timer.Tick += (_, _) => {
				Unmap();
				if (++ticks == 100) timer.Interval = TimeSpan.FromSeconds(1);
			};
			window.Closed += (_, _) => { timer.Stop(); XCloseDisplay(display); };
			Unmap();
			timer.Start();
		}
	}
}
#endif
