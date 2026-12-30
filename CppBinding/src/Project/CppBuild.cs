// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.AvalonEdit.Highlighting;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;

namespace ICSharpCode.CppBinding.Project
{
	/// <summary>Builds a C++ project, or a .NET project that refers to one, with the MSBuild of the C++ build tools.</summary>
	static class CppBuild
	{
		public static async Task<bool> RunAsync(CppProject project, CppBuildTools tools, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, CancellationToken cancellationToken)
		{
			string projectFile = project.FileName;
			var arguments = Arguments(projectFile, project.ParentSolution.FileName, options).ToList();

			// The setup's component id is not reported by every installation that has it, so look for the file itself.
			string clr = project.GetEvaluatedProperty("CLRSupport");
			if (!string.IsNullOrEmpty(clr) && !clr.Equals("false", StringComparison.OrdinalIgnoreCase)) {
				string compiler = project.GetEvaluatedProperty("VCToolsInstallDir");
				string folder = options.Platform.Equals("Win32", StringComparison.OrdinalIgnoreCase) ? "x86" : options.Platform.ToLowerInvariant();
				if (!string.IsNullOrEmpty(compiler) && !File.Exists(Path.Combine(compiler, "lib", folder, "msvcmrt.lib"))) {
					feedbackSink.ReportError(new BuildError(projectFile, SD.ResourceService.GetString("ICSharpCode.CppBinding.CliSupportNotFound")));
					return false;
				}
				arguments.Add("-restore"); // Its .NET references come from the project.assets.json of a restore.
			}
			return await StartAsync(projectFile, tools, arguments, feedbackSink, cancellationToken).ConfigureAwait(false);
		}

		/// <param name="platform">The platform the C++ project is built for.</param>
		public static async Task<bool> RunDependentAsync(IProject project, string platform, CppBuildTools tools, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, CancellationToken cancellationToken)
		{
			// A restore evaluates the projects it reaches with its own properties only. Without a platform the C++ project is one for
			// Win32, for which the .NET SDK has no apphost pack (NETSDK1145).
			if (options.Target != BuildTarget.Clean
				&& !await StartAsync(project.FileName, tools, DependentArguments(project.FileName, "Restore", options, platform), feedbackSink, cancellationToken).ConfigureAwait(false))
				return false;
			// The build itself reads each project's platform from the table of the solution's configurations.
			return await StartAsync(project.FileName, tools, DependentArguments(project.FileName, options.Target.TargetName, options, options.Platform), feedbackSink, cancellationToken).ConfigureAwait(false);
		}

		static async Task<bool> StartAsync(string projectFile, CppBuildTools tools, IEnumerable<string> arguments, IBuildFeedbackSink feedbackSink, CancellationToken cancellationToken)
		{
			string directory = Path.GetDirectoryName(projectFile);
			var start = new ProcessStartInfo(tools.MSBuild) {
				WorkingDirectory = directory,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = ProcessRunner.OemEncoding,
				StandardErrorEncoding = ProcessRunner.OemEncoding,
			};
			// The IDE points its own MSBuild and dotnet at the .NET SDK with these; MSBuild.exe finds its own files.
			foreach (string name in start.Environment.Keys.Where(IsOfTheDotNetSdk).ToList())
				start.Environment.Remove(name);
			foreach (string argument in arguments)
				start.ArgumentList.Add(argument);

			feedbackSink.ReportMessage(new RichText(tools.MSBuild));
			int errors = 0;
			void Report(string line)
			{
				if (line == null)
					return;
				feedbackSink.ReportMessage(new RichText(line));
				if (CppDiagnostic.Read(line) is not { } diagnostic)
					return;
				if (!diagnostic.IsWarning)
					Interlocked.Increment(ref errors);
				string file = diagnostic.File == null ? projectFile : Path.GetFullPath(diagnostic.File, directory);
				feedbackSink.ReportError(new BuildError(file, diagnostic.Line, diagnostic.Column, diagnostic.Code, diagnostic.Text) { IsWarning = diagnostic.IsWarning });
			}

			try {
				using var process = new Process { StartInfo = start };
				process.OutputDataReceived += (_, e) => Report(e.Data);
				process.ErrorDataReceived += (_, e) => Report(e.Data);
				process.Start();
				process.BeginOutputReadLine();
				process.BeginErrorReadLine();
				try {
					await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
				} catch (OperationCanceledException) {
					try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
					return false;
				}
				if (process.ExitCode != 0 && errors == 0)
					feedbackSink.ReportError(new BuildError(projectFile, "MSBuild.exe: exit code " + process.ExitCode));
				return process.ExitCode == 0;
			} catch (Win32Exception ex) {
				feedbackSink.ReportError(new BuildError(projectFile, tools.MSBuild + ": " + ex.Message));
				return false;
			}
		}

		static IEnumerable<string> DependentArguments(string projectFile, string target, ProjectBuildOptions options, string platform)
		{
			yield return projectFile;
			yield return "-nologo";
			yield return "-verbosity:minimal";
			yield return "-maxCpuCount";
			yield return "-nodeReuse:false";
			yield return "-target:" + target;
			// As the IDE builds every .NET project: only this one, the projects it refers to are built already.
			yield return "-property:BuildingInsideVisualStudio=true";
			yield return "-property:UseHostCompilerIfAvailable=false";
			yield return "-property:Configuration=" + options.Configuration;
			if (!string.IsNullOrEmpty(platform) && platform != "AnyCPU")
				yield return "-property:Platform=" + platform;
			// The folder and name of the solution, and the configuration of each project in it.
			foreach (var property in options.Properties)
				yield return property.Key == SolutionConfigurationContents.PropertyName ? SolutionConfigurationContents.ToArgument(property.Value) : "-property:" + property.Key + "=" + property.Value;
		}

		static bool IsOfTheDotNetSdk(string variable)
			=> variable.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
				|| variable.StartsWith("DOTNET_ROOT", StringComparison.OrdinalIgnoreCase)
				|| variable.Equals("DOTNET_HOST_PATH", StringComparison.OrdinalIgnoreCase);

		static IEnumerable<string> Arguments(string projectFile, string solutionFile, ProjectBuildOptions options)
		{
			yield return projectFile;
			yield return "-nologo";
			yield return "-verbosity:minimal";
			yield return "-maxCpuCount";
			yield return "-nodeReuse:false";
			yield return "-target:" + options.Target.TargetName;
			// The IDE builds the referenced projects first, each on its own.
			yield return "-property:BuildProjectReferences=false";
			yield return "-property:Configuration=" + options.Configuration;
			yield return "-property:Platform=" + options.Platform;
			// Output folders are below $(SolutionDir) by default.
			yield return "-property:SolutionDir=" + Path.GetDirectoryName(solutionFile) + Path.DirectorySeparatorChar;
			yield return "-property:SolutionPath=" + solutionFile;
			yield return "-property:SolutionName=" + Path.GetFileNameWithoutExtension(solutionFile);
			yield return "-property:SolutionFileName=" + Path.GetFileName(solutionFile);
			yield return "-property:SolutionExt=" + Path.GetExtension(solutionFile);
		}
	}
}
