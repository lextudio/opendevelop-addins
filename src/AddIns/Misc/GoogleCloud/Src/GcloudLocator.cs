using System;
using System.Collections.Generic;
using System.IO;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>
	/// Finds the user's gcloud: OD_GCLOUD, then PATH, then the usual install locations. The IDE is often started from the
	/// desktop, where PATH lacks the user's shell additions, so the install locations matter. The locations are the ones
	/// the installers are known to use; they have not been confirmed on a machine with gcloud installed (docs/design.md, Phase 0).
	/// </summary>
	public static class GcloudLocator
	{
		public const string OverrideVariable = "OD_GCLOUD";

		public static string? Locate() => Locate(
			OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable, File.Exists);

		public static string? Locate(bool isWindows, string home, Func<string, string?> getEnvironmentVariable, Func<string, bool> fileExists)
		{
			var overridePath = getEnvironmentVariable(OverrideVariable);
			if (!string.IsNullOrWhiteSpace(overridePath))
				return fileExists(overridePath) ? overridePath : null;
			var name = isWindows ? "gcloud.cmd" : "gcloud";
			var separator = isWindows ? ';' : ':';
			foreach (var dir in (getEnvironmentVariable("PATH") ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
				var candidate = Path.Combine(dir, name);
				if (fileExists(candidate))
					return candidate;
			}
			foreach (var candidate in KnownLocations(isWindows, home, getEnvironmentVariable))
				if (fileExists(candidate))
					return candidate;
			return null;
		}

		static IEnumerable<string> KnownLocations(bool isWindows, string home, Func<string, string?> env)
		{
			if (isWindows) {
				foreach (var root in new[] { env("LOCALAPPDATA"), env("ProgramFiles"), env("ProgramFiles(x86)") })
					if (!string.IsNullOrEmpty(root))
						yield return Path.Combine(root, "Google", "Cloud SDK", "google-cloud-sdk", "bin", "gcloud.cmd");
				yield break;
			}
			yield return Path.Combine(home, "google-cloud-sdk", "bin", "gcloud");
			yield return "/usr/local/bin/gcloud";
			yield return "/opt/homebrew/bin/gcloud";
			yield return "/opt/homebrew/share/google-cloud-sdk/bin/gcloud";
			yield return "/usr/local/share/google-cloud-sdk/bin/gcloud";
			yield return "/usr/lib/google-cloud-sdk/bin/gcloud";
			yield return "/snap/bin/gcloud";
		}

		/// <summary>Where <c>gcloud auth application-default login</c> writes its file; only its existence is ever tested.</summary>
		public static AdcState DetectAdc() => DetectAdc(
			OperatingSystem.IsWindows(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable, File.Exists);

		public static AdcState DetectAdc(bool isWindows, string home, Func<string, string?> env, Func<string, bool> fileExists)
		{
			var configDirectory = env("CLOUDSDK_CONFIG");
			if (string.IsNullOrWhiteSpace(configDirectory))
				configDirectory = isWindows
					? Path.Combine(env("APPDATA") ?? Path.Combine(home, "AppData", "Roaming"), "gcloud")
					: Path.Combine(home, ".config", "gcloud");
			var file = Path.Combine(configDirectory, "application_default_credentials.json");
			return new AdcState(fileExists(file), !string.IsNullOrWhiteSpace(env("GOOGLE_APPLICATION_CREDENTIALS")), file);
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
		public const string Url = "https://opendevelop.net/manual/google-cloud";

		/// <summary>Starts the default browser on <see cref="Url"/>. The address is a constant; nothing the user typed reaches the shell.</summary>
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
