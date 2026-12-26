// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace ICSharpCode.CppBinding.Project
{
	/// <summary>The platforms of a C++ project, which has no Any CPU: the platform most solutions build for.</summary>
	static class CppPlatforms
	{
		/// <summary>The platforms the project file declares with its ProjectConfiguration items.</summary>
		public static IReadOnlyList<string> Read(XDocument project)
			=> project.Descendants().Where(e => e.Name.LocalName == "ProjectConfiguration")
				.Select(e => ((string)e.Attribute("Include") ?? "").Split('|')).Where(parts => parts.Length == 2)
				.Select(parts => parts[1]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

		/// <summary>The platform to build when <paramref name="wanted"/> is asked for; null when the project declares none.</summary>
		public static string Choose(IReadOnlyList<string> platforms, string wanted)
		{
			string Own(string name) => platforms.FirstOrDefault(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
			return Own(wanted)
				?? (wanted.Equals("x86", StringComparison.OrdinalIgnoreCase) ? Own("Win32") : null)
				?? Own("x64") ?? platforms.FirstOrDefault();
		}
	}
}
