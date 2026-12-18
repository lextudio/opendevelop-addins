// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using OpenDevelop.Extensibility;

namespace OpenDevelop.FirefoxDebugger
{
	[Contribution]
	public sealed class FirefoxDebuggerExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.FirefoxDebugger", new Version(1, 0), "OpenDevelop", "Firefox Debugger",
				"Debugs pages in Firefox, Firefox Developer Edition, Nightly, Zen or LibreWolf from \"type\": \"firefox\" launch.json configurations."),
		};
	}
}
