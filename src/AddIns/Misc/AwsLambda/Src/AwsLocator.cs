using System;
using System.Collections.Generic;
using System.IO;

namespace ICSharpCode.AwsLambda
{
	/// <summary>
	/// Finds the user's aws: OD_AWS, then PATH, then the usual install locations (the IDE is often started from the desktop, where
	/// PATH lacks the user's shell additions). The locations are the ones the installers are known to use; not confirmed on a
	/// machine with aws installed.
	/// </summary>
	public static class AwsLocator
	{
		public const string OverrideVariable = "OD_AWS";

		public static string? Locate() => Locate(
			OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable, File.Exists);

		public static string? Locate(bool isWindows, string home, Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists)
		{
			var overridePath = getEnvironmentVariable(OverrideVariable);
			if (!string.IsNullOrWhiteSpace(overridePath))
				return fileExists(overridePath) ? overridePath : null;
			var name = isWindows ? "aws.exe" : "aws";
			var separator = isWindows ? ';' : ':';
			foreach (var dir in (getEnvironmentVariable("PATH") ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				var candidate = Path.Combine(dir, name);
				if (fileExists(candidate))
					return candidate;
			}
			foreach (var candidate in KnownLocations(isWindows, getEnvironmentVariable))
				if (fileExists(candidate))
					return candidate;
			return null;
		}

		static IEnumerable<string> KnownLocations(bool isWindows, Func<string, string?> env)
		{
			if (isWindows) {
				foreach (var root in new[] { env("ProgramFiles"), env("ProgramFiles(x86)") })
					if (!string.IsNullOrEmpty(root))
						yield return Path.Combine(root, "Amazon", "AWSCLIV2", "aws.exe");
				yield break;
			}
			yield return "/usr/local/bin/aws";
			yield return "/opt/homebrew/bin/aws";
			yield return "/usr/local/aws-cli/aws";
			yield return "/usr/bin/aws";
			yield return "/snap/bin/aws";
		}
	}

	/// <summary>What the options page says about a chosen path and about what the automatic search finds.</summary>
	public static class ToolPathHint
	{
		public static string Describe(string chosen, string? found)
		{
			if (!string.IsNullOrWhiteSpace(chosen))
				return File.Exists(chosen.Trim()) ? "This file will be used." : "This file does not exist; the window will report the tool as not found.";
			return found != null ? "Found automatically: " + found : "Not found automatically.";
		}
	}

	/// <summary>The add-in's page in the OpenDevelop manual, opened in the user's browser.</summary>
	public static class HelpLink
	{
		public const string Url = "https://opendevelop.net/manual/aws-lambda";

		public static void Open()
		{
			try {
				System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Url) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) {
				throw new InvalidOperationException("Could not open the browser. The documentation is at " + Url, ex);
			}
		}
	}
}
