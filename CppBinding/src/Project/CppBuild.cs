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
	/// <summary>Builds a C++ project with the MSBuild of the C++ build tools.</summary>
	static class CppBuild
	{
		public static async Task<bool> RunAsync(CppProject project, CppBuildTools tools, ProjectBuildOptions options, IBuildFeedbackSink feedbackSink, CancellationToken cancellationToken)
		{
			string projectFile = project.FileName;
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
			foreach (string argument in Arguments(projectFile, project.ParentSolution.FileName, options))
				start.ArgumentList.Add(argument);

			// The setup's component id is not reported by every installation that has it, so look for the file itself.
			string clr = project.GetEvaluatedProperty("CLRSupport");
			if (!string.IsNullOrEmpty(clr) && !clr.Equals("false", StringComparison.OrdinalIgnoreCase)) {
				string compiler = project.GetEvaluatedProperty("VCToolsInstallDir");
				string folder = options.Platform.Equals("Win32", StringComparison.OrdinalIgnoreCase) ? "x86" : options.Platform.ToLowerInvariant();
				if (!string.IsNullOrEmpty(compiler) && !File.Exists(Path.Combine(compiler, "lib", folder, "msvcmrt.lib"))) {
					feedbackSink.ReportError(new BuildError(projectFile, SD.ResourceService.GetString("ICSharpCode.CppBinding.CliSupportNotFound")));
					return false;
				}
				start.ArgumentList.Add("-restore"); // Its .NET references come from the project.assets.json of a restore.
			}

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
