using System;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace AddInScout
{
	/// <summary>AddIn Scout, written against OpenDevelop.Extensibility: a Tools menu command showing the AddInTree.</summary>
	[Contribution]
	public sealed class AddInScoutExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AddInScout", new Version(1, 0), "Satguru P Srivastava", "AddInScout",
				"Display AddIn Information"),
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static HostContribution ShowAddInScout { get; } = HostContribution.MenuCommand(typeof(AddInScoutCommand),
			"AddIn Scout", CommandPlacement.KnownPlacements.ToolsMenu);
	}
}
