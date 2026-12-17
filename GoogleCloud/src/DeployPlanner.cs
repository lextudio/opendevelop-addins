using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>What "Deploy to Cloud Run" will run, shown to the user before it starts.</summary>
	public sealed record DeployPlan(string Executable, IReadOnlyList<string> Arguments, string WorkingDirectory, IReadOnlyList<string> Warnings)
	{
		/// <summary>The command as the terminal will run it (every value was validated, so no quoting is needed).</summary>
		public string CommandLine => System.IO.Path.GetFileName(Executable) + " " + string.Join(' ', Arguments);
	}

	public static class DeployPlanner
	{
		/// <summary>
		/// Frameworks the Cloud Run buildpack builders list as supported (google-24: .NET 8 and 10, read 2026-12-11, docs/design.md
		/// section 3). A project outside this list only gets a warning, because Google changes the list.
		/// </summary>
		static readonly string[] BuildpackFrameworks = { "net8.0", "net10.0" };

		/// <summary>A Cloud Run service name made of the project's name: lowercase, hyphens for anything else, starting with a letter.</summary>
		public static string SuggestServiceName(string projectName)
		{
			var sb = new StringBuilder();
			foreach (var c in projectName.ToLowerInvariant()) {
				var ok = c is >= 'a' and <= 'z' || c is >= '0' and <= '9';
				if (ok)
					sb.Append(c);
				else if (sb.Length > 0 && sb[^1] != '-')
					sb.Append('-');
			}
			var name = sb.ToString().Trim('-');
			if (name.Length == 0 || !char.IsAsciiLetter(name[0]))
				name = "app-" + name;
			name = name.Trim('-');
			if (name.Length > 49)
				name = name[..49].TrimEnd('-');
			return name;
		}

		public static DeployPlan Create(string gcloudPath, string projectDirectory, IReadOnlyList<string> targetFrameworks,
			string cloudProject, string region, string serviceName)
		{
			if (!GcloudCommands.IsValidServiceName(serviceName))
				throw new GcloudException($"'{serviceName}' is not a valid Cloud Run service name: use lowercase letters, digits and hyphens, start with a letter, at most 49 characters.");
			if (!GcloudCommands.IsValidRegion(region))
				throw new GcloudException($"'{region}' does not look like a Google Cloud region such as us-central1.");
			var warnings = new List<string>();
			if (targetFrameworks.Count == 0)
				warnings.Add("The project declares no target framework.");
			else if (!targetFrameworks.Any(tf => BuildpackFrameworks.Contains(tf, StringComparer.OrdinalIgnoreCase)))
				warnings.Add($"The project targets {string.Join(", ", targetFrameworks)}; the Cloud Run builder lists {string.Join(" and ", BuildpackFrameworks)}. "
					+ "Check the runtime support page before deploying.");
			return new DeployPlan(gcloudPath, GcloudCommands.Deploy(cloudProject, region, serviceName), projectDirectory, warnings);
		}
	}
}
