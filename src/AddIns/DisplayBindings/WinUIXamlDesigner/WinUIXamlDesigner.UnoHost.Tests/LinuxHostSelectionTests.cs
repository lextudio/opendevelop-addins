using ICSharpCode.WinUIXamlDesigner.UnoHost;
using Xunit;

namespace ICSharpCode.WinUIXamlDesigner.UnoHost.Tests;

/// <summary>
/// The Linux backend decision, tested on every OS. A native Wayland runtime needs a Linux machine with
/// an Uno 7.2+ designed app and sway; these tests pin the part that must never regress regardless:
/// a registered Wayland host is returned as-is, never replaced by UseX11.
/// </summary>
public sealed class LinuxHostSelectionTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void RegisteredPrivateWaylandIsNeverReplacedByUseX11(bool x11Available)
		=> Assert.Equal<LinuxHostSelection.Backend?>(
			LinuxHostSelection.Backend.PrivateWayland, LinuxHostSelection.Select(true, x11Available));

	[Fact]
	public void X11IsSelectedOnlyWithoutAPrivateCompositorAndOnlyWhenItIsReachable()
	{
		Assert.Equal<LinuxHostSelection.Backend?>(LinuxHostSelection.Backend.X11, LinuxHostSelection.Select(false, true));
		Assert.Null(LinuxHostSelection.Select(false, false));
	}

	[Theory]
	[InlineData(true, true, true)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	[InlineData(false, false, false)]
	public void ARegisteredWaylandHostStaysWaylandOnlyWhileItsCompositorRuns(bool registered, bool compositorRunning, bool expected)
		=> Assert.Equal(expected, LinuxHostSelection.UsesPrivateWayland(registered, compositorRunning));

	[Theory]
	[InlineData("wayland-0", null, null)]
	[InlineData("", "3", null)]
	[InlineData(null, "", "wayland")]
	[InlineData(null, null, "Wayland")]
	public void WaylandSessionIsRecognisedFromAnyEnvironmentSignal(string? display, string? socket, string? sessionType)
		=> Assert.True(LinuxHostSelection.IsWaylandSession(display, socket, sessionType));

	[Theory]
	[InlineData(null, null, null)]
	[InlineData("", "", "")]
	[InlineData(null, null, "x11")]
	public void X11SessionIsNotMistakenForWayland(string? display, string? socket, string? sessionType)
		=> Assert.False(LinuxHostSelection.IsWaylandSession(display, socket, sessionType));
}
