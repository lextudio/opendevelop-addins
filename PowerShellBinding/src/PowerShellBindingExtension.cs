// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using OpenDevelop.Extensibility;

namespace OpenDevelop.PowerShellBinding
{
	[Contribution]
	public sealed class PowerShellBindingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.PowerShellBinding", new Version(1, 0), "OpenDevelop", "PowerShell Binding",
				"PowerShell completion, checks, navigation and formatting from PowerShell Editor Services, which this add-in ships; "
				+ "needs PowerShell " + PwshVersion.MinimumText + " or later installed."),
		};
	}
}
