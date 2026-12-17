using System;

namespace ICSharpCode.WinUIXamlDesigner.UnoHost
{
	/// <summary>
	/// Chooses the Uno desktop host backend on Linux. Deliberately free of Uno types so the decision
	/// - above all "never call UseX11 after a Wayland host was registered" - is unit-tested on every OS,
	/// not only where a native Wayland runtime and a compositor are available.
	/// </summary>
	static class LinuxHostSelection
	{
		public enum Backend
		{
			PrivateWayland,
			X11
		}

		/// <summary>The environment says the user is on a Wayland desktop. The designer still renders
		/// through its own private headless compositor; this only decides whether to try.</summary>
		public static bool IsWaylandSession(string? waylandDisplay, string? waylandSocket, string? sessionType)
			=> !string.IsNullOrEmpty(waylandDisplay)
			   || !string.IsNullOrEmpty(waylandSocket)
			   || string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase);

		/// <summary>Null when neither backend can run. A registered Wayland host always wins: UseX11
		/// replaces the host factory, so calling it afterwards would discard Wayland and leave
		/// <c>HostSelected</c> to stop the compositor that was just started.</summary>
		public static Backend? Select(bool privateWaylandRegistered, bool x11Available)
			=> privateWaylandRegistered ? Backend.PrivateWayland
			: x11Available ? Backend.X11
			: null;

		/// <summary>The host built after <c>UseWayland</c> succeeded renders through the private
		/// compositor, so it must be reported as native Wayland and the compositor must stay alive.
		/// The registration result is tracked explicitly rather than guessed from the host type name:
		/// a renamed host type would otherwise stop the compositor while the Wayland host keeps
		/// running, and <c>design/backend</c> would answer "other", so the parent would never fall
		/// back to X11.</summary>
		public static bool UsesPrivateWayland(bool waylandRegistered, bool compositorRunning)
			=> waylandRegistered && compositorRunning;
	}
}
