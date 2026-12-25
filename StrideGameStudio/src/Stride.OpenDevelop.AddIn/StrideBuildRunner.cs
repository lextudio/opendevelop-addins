// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Sdk;

using Stride.Core.Diagnostics;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>
	/// Restores and builds a game's projects for Stride, as the IDE builds: in a dotnet process of the SDK chosen in the options.
	/// The IDE's own MSBuild, the only one Stride could use in this process, cannot run the SDK's tasks.
	/// </summary>
	static class StrideBuildRunner
	{
		static readonly Regex errorLine = new(@"(^|:\s)error\s+\w*\s*:", RegexOptions.CultureInvariant);

		public static async Task<bool> RunAsync(string projectPath, string targets, IReadOnlyDictionary<string, string> globalProperties, ILogger logger)
		{
			// A restricted workspace runs none of its own targets
			WorkspaceTrust.ThrowIfDenied(TrustCapability.ExecuteBuild);

			var project = SD.ProjectService.AllProjects.FirstOrDefault(p => string.Equals(p.FileName, projectPath, StringComparison.OrdinalIgnoreCase));
			var choice = DotNetSdkService.ResolveSdkForProject(project);
			if (choice == null) {
				logger.Error("No .NET SDK is installed that can build this game. Install one, or select one in the .NET SDK options.");
				return false;
			}

			var start = new ProcessStartInfo(choice.Sdk.DotnetExecutablePath) {
				WorkingDirectory = Path.GetDirectoryName(projectPath)!,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8,
			};
			// The variables that tie this process to the SDK the IDE started with
			foreach (var name in start.Environment.Keys.Where(IsOfSdk).ToList())
				start.Environment.Remove(name);
			foreach (var variable in DotNetSdkService.GetEnvironmentVariablesFor(choice.Sdk, choice.Version)) {
				if (variable.Key is "DOTNET_ROOT" or "DOTNET_HOST_PATH")
					start.Environment[variable.Key] = variable.Value;
			}
			// The error lines below are read in English
			start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
			start.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";

			start.ArgumentList.Add("msbuild");
			start.ArgumentList.Add(projectPath);
			start.ArgumentList.Add("-nologo");
			start.ArgumentList.Add("-verbosity:quiet");
			start.ArgumentList.Add("-nodeReuse:false");
			start.ArgumentList.Add("-target:" + targets);
			foreach (var property in globalProperties)
				start.ArgumentList.Add("-property:" + property.Key + "=" + Escape(property.Value));

			LoggingService.Info($"[Stride] {targets} of {projectPath} with {choice.Sdk.DotnetExecutablePath} (SDK {choice.Version})");
			using var process = Process.Start(start)!;
			var errors = new HashSet<string>();
			await Task.WhenAll(ReadAsync(process.StandardOutput), ReadAsync(process.StandardError), process.WaitForExitAsync());
			if (process.ExitCode != 0 && errors.Count == 0)
				logger.Error($"The {targets} target of {projectPath} failed with exit code {process.ExitCode}.");
			return process.ExitCode == 0;

			async Task ReadAsync(StreamReader reader)
			{
				while (await reader.ReadLineAsync() is { } line) {
					if (!errorLine.IsMatch(line))
						continue;
					lock (errors) {
						// MSBuild repeats an error for each target framework
						if (errors.Add(line.Trim()))
							logger.Error(line.Trim());
					}
				}
			}
		}

		static bool IsOfSdk(string name)
			=> name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
				|| name.ToUpperInvariant() is "DOTNET_ROOT" or "DOTNET_ROOT(X86)" or "DOTNET_HOST_PATH" or "DOTNET_MULTILEVEL_LOOKUP";

		// The characters that separate values on MSBuild's command line
		static string Escape(string value) => value.Replace("%", "%25").Replace(";", "%3B").Replace(",", "%2C");
	}
}
