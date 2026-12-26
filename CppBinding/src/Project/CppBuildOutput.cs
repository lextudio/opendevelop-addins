// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Globalization;
using System.Text.RegularExpressions;

namespace ICSharpCode.CppBinding.Project
{
	/// <summary>An error or a warning of cl, link or MSBuild. Line and column are 0 where the tool names none.</summary>
	sealed record CppDiagnostic(string File, int Line, int Column, bool IsWarning, string Code, string Text)
	{
		// main.cpp(5,10): error C2065: ...      main.cpp(5): error C2065: ...      main.obj : error LNK2019: ...
		// LINK : fatal error LNK1104: ...       cl : command line error D8016: ... each may end with [project file]
		static readonly Regex Diagnostic = new(
			@"^\s*(?:\d+>)?(?<file>.+?)(?:\((?<line>\d+)(?:,(?<column>\d+))?\))?\s*:\s*(?:fatal |command line )*\s*(?<kind>error|warning)\s+(?<code>[A-Z]+\d+)\s*:\s*(?<text>.*?)(?:\s*\[[^\[\]]+\])?$",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>Reads one line of the build's output; null when it is no diagnostic. The file is as printed, or null for a tool's name.</summary>
		public static CppDiagnostic Read(string line)
		{
			var match = Diagnostic.Match(line);
			if (!match.Success)
				return null;
			string file = match.Groups["file"].Value.Trim();
			static int Number(Group group) => int.TryParse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : 0;
			return new CppDiagnostic(System.IO.Path.HasExtension(file) ? file : null, Number(match.Groups["line"]), Number(match.Groups["column"]),
				match.Groups["kind"].Value.StartsWith('w') || match.Groups["kind"].Value.StartsWith('W'), match.Groups["code"].Value, match.Groups["text"].Value);
		}
	}
}
