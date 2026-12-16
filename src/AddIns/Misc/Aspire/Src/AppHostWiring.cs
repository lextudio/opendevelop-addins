using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ICSharpCode.Aspire
{
	/// <summary>Recognizes an AppHost project from its project file.</summary>
	public static class AppHostProject
	{
		static readonly Regex Marker = new(@"<PackageReference[^>]*\bInclude\s*=\s*""Aspire\.Hosting\.AppHost""|\bAspire\.AppHost\.Sdk\b|<IsAspireHost>\s*true\s*</IsAspireHost>",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		static readonly Regex PathBased = new(@"<PackageReference[^>]*\bInclude\s*=\s*""Aspire\.Hosting\.Dotnet""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		public static bool IsAppHost(string projectFileText) => Marker.IsMatch(projectFileText);

		/// <summary>Whether the AppHost names its projects by path (<c>AddDotnetProject</c>, Aspire.Hosting.Dotnet). An older one
		/// uses <c>AddProject&lt;Projects.X&gt;</c>, which needs a project reference.</summary>
		public static bool UsesProjectPaths(string projectFileText) => PathBased.IsMatch(projectFileText);

		public static bool IsAppHostFile(string projectPath)
		{
			try {
				return File.Exists(projectPath) && IsAppHost(File.ReadAllText(projectPath));
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return false;
			}
		}

		/// <summary>The source file that builds the application model: the one that calls <c>DistributedApplication.CreateBuilder</c>.</summary>
		public static string? FindProgram(string projectPath)
		{
			var directory = Path.GetDirectoryName(projectPath)!;
			return new[] { "AppHost.cs", "Program.cs" }.Select(n => Path.Combine(directory, n)).Concat(Directory.EnumerateFiles(directory, "*.cs"))
				.FirstOrDefault(f => File.Exists(f) && File.ReadAllText(f).Contains("DistributedApplication.CreateBuilder", StringComparison.Ordinal));
		}
	}

	/// <summary>Adds projects to the source of an AppHost, without touching anything else in the file.</summary>
	public static class AppHostWiring
	{
		static readonly Regex Build = new(@"^[ \t]*[^/\r\n]*?\b(?<builder>[A-Za-z_]\w*)\s*\.\s*Build\s*\(\s*\)", RegexOptions.Multiline | RegexOptions.CultureInvariant);
		static readonly HashSet<string> Keywords = new(StringComparer.Ordinal) {
			"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal", "default",
			"delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
			"implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object", "operator", "out", "override",
			"params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
			"struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort", "using", "virtual", "void",
			"volatile", "while", "args",
		};

		/// <summary>Whether the AppHost source already names <paramref name="projectPath"/>.</summary>
		public static bool Mentions(string source, string projectPath)
		{
			var name = Path.GetFileNameWithoutExtension(projectPath);
			return Regex.IsMatch(source, @"(?<![\w.-])" + Regex.Escape(Path.GetFileName(projectPath)) + "\"", RegexOptions.IgnoreCase)
				|| Regex.IsMatch(source, @"\bProjects\s*\.\s*" + Regex.Escape(MetadataName(name)) + @"\s*>");
		}

		/// <summary>The class the Aspire build makes for a referenced project: <c>Shop.Api</c> is <c>Projects.Shop_Api</c>.</summary>
		public static string MetadataName(string projectName)
		{
			var name = Regex.Replace(projectName, @"\W", "_");
			return char.IsDigit(name[0]) ? "_" + name : name;
		}

		/// <summary>A resource name Aspire accepts: ASCII letters, digits and single hyphens, starting with a letter, at most 64 characters.
		/// The solution's name in front is dropped (<c>Shop.Api</c> in <c>Shop</c> is <c>api</c>).</summary>
		public static string ResourceName(string projectName, string solutionName, ICollection<string> taken)
		{
			var text = projectName.Length > solutionName.Length + 1 && projectName.StartsWith(solutionName, StringComparison.OrdinalIgnoreCase) && projectName[solutionName.Length] is '.' or '-' or '_'
				? projectName[(solutionName.Length + 1)..] : projectName;
			text = Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
			if (text.Length == 0 || !char.IsAsciiLetter(text[0]))
				text = ("app-" + text).Trim('-');
			text = text[..Math.Min(text.Length, 60)].TrimEnd('-');
			var name = text;
			for (int i = 2; taken.Contains(name, StringComparer.OrdinalIgnoreCase); i++)
				name = text + "-" + i;
			return name;
		}

		/// <summary>
		/// <paramref name="source"/> with one statement for each of <paramref name="projects"/> before the statement that builds the
		/// application. Projects it already names are left out; the same text comes back when nothing is new.
		/// </summary>
		public static string AddProjects(string source, string programPath, IEnumerable<string> projects, string solutionName, bool usePaths)
		{
			var build = Build.Match(source);
			if (!build.Success)
				throw new AspireException($"{Path.GetFileName(programPath)} has no builder.Build() call, so the projects were not added. Add them by hand.");
			var builder = build.Groups["builder"].Value;
			var taken = Regex.Matches(source, @"\bAdd\w+(?:<[^>]*>)?\(\s*""([^""]+)""").Select(m => m.Groups[1].Value).ToList();
			var newline = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
			var indent = Regex.Match(build.Value, @"^[ \t]*").Value;
			var added = new StringBuilder();
			foreach (var project in projects.Where(p => !Mentions(source, p))) {
				var projectName = Path.GetFileNameWithoutExtension(project);
				var resource = ResourceName(projectName, solutionName, taken);
				taken.Add(resource);
				var variable = Variable(resource, source + added);
				added.Append(indent).Append("var ").Append(variable).Append(" = ").Append(builder);
				if (usePaths) {
					var relative = Path.GetRelativePath(Path.GetDirectoryName(programPath)!, project).Replace('\\', '/');
					added.Append(".AddDotnetProject(\"").Append(resource).Append("\", \"").Append(relative).Append("\");");
				} else {
					added.Append(".AddProject<Projects.").Append(MetadataName(projectName)).Append(">(\"").Append(resource).Append("\");");
				}
				added.Append(newline);
			}
			return added.Length == 0 ? source : source.Insert(build.Index, added + newline);
		}

		static string Variable(string resource, string source)
		{
			var parts = resource.Split('-', StringSplitOptions.RemoveEmptyEntries);
			var text = parts[0] + string.Concat(parts.Skip(1).Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
			if (Keywords.Contains(text) || IsUsed(text))
				text += "Project";
			var name = text;
			for (int i = 2; IsUsed(name); i++)
				name = text + i;
			return name;

			bool IsUsed(string n) => Regex.IsMatch(source, @"(?<![\w""./-])" + n + @"(?![\w""./-])");
		}
	}

	/// <summary>The checks of the New Aspire App form; null means the input is fine.</summary>
	public static class NewAppRequest
	{
		static readonly Regex NamePattern = new("^[A-Za-z][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);

		public static string? Validate(string parent, string name)
		{
			if (parent.Length == 0 || !Path.IsPathFullyQualified(parent))
				return "Choose a folder, as a full path, to create the app in.";
			if (!NamePattern.IsMatch(name))
				return "A name starts with a letter and has letters, digits, '_', '.' and '-'.";
			var folder = Path.Combine(parent, name);
			return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() ? $"The folder {folder} is not empty." : null;
		}
	}
}
