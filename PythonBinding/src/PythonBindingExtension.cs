// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using OpenDevelop.Extensibility;

namespace OpenDevelop.PythonBinding
{
	[Contribution]
	public sealed class PythonBindingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.PythonBinding", new Version(1, 0), "OpenDevelop", "Python Binding",
				"Python completion, checks, navigation and formatting from Astral's ty language server, when ty is installed."),
		};
	}
}
