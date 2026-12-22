using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.ContainerManager
{
	enum ContainerWindow
	{
		Containers,
		Images,
		Volumes,
		Networks,
		Engine,
		Details,
	}

	/// <summary>
	/// A tool window of the Container Manager: one Remote UI view (Views/&lt;Window&gt;View.xaml) over the data all of them share. It
	/// runs the container CLI (or the WSL SDK) here, in the add-in host.
	/// </summary>
	public abstract class ContainerToolWindow : ToolWindow
	{
		ContainersData? data;
		bool shown;

		internal abstract ContainerWindow Window { get; }

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			data ??= ContainersData.Acquire(Extensibility);
			data.SetVisible(Window, shown);
			var control = new RemoteUserControl(data, ContainerXaml.Load(Window + "View.xaml"));
			control.ResourceDictionaries.AddXamlString(ContainerXaml.Load("SharedStyles.xaml"));
			return Task.FromResult(control);
		}

		public override Task OnShowAsync(CancellationToken cancellationToken)
		{
			shown = true;
			data?.SetVisible(Window, true);
			return Task.CompletedTask;
		}

		public override Task OnHideAsync(CancellationToken cancellationToken)
		{
			shown = false;
			data?.SetVisible(Window, false);
			return Task.CompletedTask;
		}

		public override void Dispose()
		{
			if (data != null) {
				data.SetVisible(Window, false);
				data = null;
				ContainersData.Release();
			}
			base.Dispose();
		}
	}

	/// <summary>The containers with their CPU and memory use, and what can be done with them.</summary>
	[Contribution]
	public sealed class ContainersToolWindow : ContainerToolWindow
	{
		internal override ContainerWindow Window => ContainerWindow.Containers;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Containers") {
			Placement = ToolWindowPlacement.Bottom,
			Icon = ImageMoniker.Custom("Icons.16x16.Container"),
		};
	}

	// The other windows stay closed in the IDE until Tools > Container Manager or the View menu shows them.

	[Contribution]
	public sealed class ImagesToolWindow : ContainerToolWindow
	{
		internal override ContainerWindow Window => ContainerWindow.Images;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Container Images") {
			Placement = ToolWindowPlacement.DockedTo(typeof(ContainersToolWindow).GUID),
			DockDirection = ToolWindowDockDirection.Bottom,
			AllowAutoCreation = false,
			Icon = ImageMoniker.Custom("Icons.16x16.Image"),
		};
	}

	[Contribution]
	public sealed class VolumesToolWindow : ContainerToolWindow
	{
		internal override ContainerWindow Window => ContainerWindow.Volumes;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Container Volumes") {
			Placement = ToolWindowPlacement.DockedTo(typeof(ContainersToolWindow).GUID),
			DockDirection = ToolWindowDockDirection.Bottom,
			AllowAutoCreation = false,
			Icon = ImageMoniker.Custom("Icons.16x16.Database"),
		};
	}

	[Contribution]
	public sealed class NetworksToolWindow : ContainerToolWindow
	{
		internal override ContainerWindow Window => ContainerWindow.Networks;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Container Networks") {
			Placement = ToolWindowPlacement.DockedTo(typeof(ContainersToolWindow).GUID),
			DockDirection = ToolWindowDockDirection.Bottom,
			AllowAutoCreation = false,
			Icon = ImageMoniker.Custom("Icons.16x16.NETWORK"),
		};
	}

	/// <summary>
	/// The container engine of this computer: its version, service, host and disk usage. OpenWharf's layout puts it in the center,
	/// beside the open files; in the IDE it docks with the lists.
	/// </summary>
	[Contribution]
	public sealed class EngineToolWindow : ContainerToolWindow
	{
		internal override ContainerWindow Window => ContainerWindow.Engine;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Container Engine") {
			Placement = ToolWindowPlacement.DockedTo(typeof(ContainersToolWindow).GUID),
			DockDirection = ToolWindowDockDirection.Bottom,
			AllowAutoCreation = false,
			Icon = ImageMoniker.Custom("Icons.16x16.LocalServer"),
		};
	}

	/// <summary>Describes what is selected in whichever of the lists has the selection.</summary>
	[Contribution]
	public sealed class ContainerDetailsToolWindow : ContainerToolWindow
	{
		internal override ContainerWindow Window => ContainerWindow.Details;

		public override ToolWindowConfiguration ToolWindowConfiguration => new("Container Details") {
			Placement = ToolWindowPlacement.Right,
			AllowAutoCreation = false,
			Icon = ImageMoniker.Custom("Icons.16x16.ShowDetailsPane"),
		};
	}
}
