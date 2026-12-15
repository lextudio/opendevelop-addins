using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ICSharpCode.AwsLambda
{
	/// <summary>What "Deploy to Lambda" will run, shown to the user before it starts.</summary>
	public sealed record DeployPlan(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, IReadOnlyList<string> Warnings)
	{
		public string CommandLine => System.IO.Path.GetFileName(Executable) + " " + string.Join(' ', Arguments);
	}

	public static class DeployPlanner
	{
		/// <summary>Frameworks of the managed .NET runtimes (read 2026-12-15, docs/design.md section 2). A project outside the list only gets a warning.</summary>
		static readonly string[] LambdaFrameworks = { "net8.0", "net10.0" };

		/// <summary>A function name made of the project's name: letters and digits, hyphens for anything else, at most 64 characters.</summary>
		public static string SuggestFunctionName(string projectName)
		{
			var sb = new StringBuilder();
			foreach (var c in projectName) {
				if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
					sb.Append(c);
				else if (sb.Length > 0 && sb[^1] != '-')
					sb.Append('-');
			}
			var name = sb.ToString().Trim('-');
			if (name.Length == 0)
				name = "function";
			return name.Length > 64 ? name[..64].TrimEnd('-') : name;
		}

		/// <param name="dotnetPath">The dotnet executable that runs <c>dotnet lambda</c> (Amazon.Lambda.Tools, a global tool).</param>
		public static DeployPlan Create(string dotnetPath, string projectDirectory, IReadOnlyList<string> targetFrameworks, string region, string function, string roleName)
		{
			var arguments = AwsCommands.Deploy(function, region, roleName);
			var warnings = new List<string>();
			if (targetFrameworks.Count == 0)
				warnings.Add("The project declares no target framework.");
			else if (!targetFrameworks.Any(tf => LambdaFrameworks.Contains(tf, StringComparer.OrdinalIgnoreCase)))
				warnings.Add($"The project targets {string.Join(", ", targetFrameworks)}; the managed Lambda runtimes listed are {string.Join(" and ", LambdaFrameworks)}.");
			warnings.Add("Needs the Amazon.Lambda.Tools global tool: dotnet tool install -g Amazon.Lambda.Tools");
			return new DeployPlan(dotnetPath, arguments, projectDirectory, warnings);
		}
	}
}
