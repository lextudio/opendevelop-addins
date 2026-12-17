using System;
using OpenDevelop.Extensibility;

namespace AddInScout
{
	/// <summary>AddIn Scout, written against OpenDevelop.Extensibility: its Tools menu command (AddInScoutCommand) shows the AddInTree.</summary>
	[Contribution]
	public sealed class AddInScoutExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.AddInScout", new Version(1, 0), "Satguru P Srivastava", "AddInScout",
				"Display AddIn Information"),
			RequiresInProcessHosting = true,
		};
	}
}
