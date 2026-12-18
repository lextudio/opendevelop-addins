// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ICSharpCode.CppBinding.Clangd
{
	/// <summary>
	/// Finds clangd.exe: Visual Studio's own (its "C++ Clang tools for Windows" component), else one on PATH, else the
	/// LLVM installer's. The add-in ships none.
	/// </summary>
	static class ClangdLocator
	{
		const string ClangComponent = "Microsoft.VisualStudio.Component.VC.Llvm.Clang";

		public static string Find()
			=> Candidates().FirstOrDefault(File.Exists);

		static IEnumerable<string> Candidates()
		{
			// Visual Studio keeps a native build per host architecture; the one in Llvm\bin is 32-bit.
			string host = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "ARM64" : "x64";
			foreach (string installation in VisualStudioInstallations()) {
				string llvm = Path.Combine(installation, "VC", "Tools", "Llvm");
				yield return Path.Combine(llvm, host, "bin", "clangd.exe");
				yield return Path.Combine(llvm, "bin", "clangd.exe");
			}
			foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)) {
				string candidate;
				try {
					candidate = Path.Combine(directory.Trim().Trim('"'), "clangd.exe");
				} catch (ArgumentException) {
					continue;
				}
				yield return candidate;
			}
			string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
			if (!string.IsNullOrEmpty(programFiles))
				yield return Path.Combine(programFiles, "LLVM", "bin", "clangd.exe");
		}

		/// <summary>The installations with the Clang component, newest first, as vswhere lists them.</summary>
		static IEnumerable<string> VisualStudioInstallations()
		{
			string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
			string vswhere = string.IsNullOrEmpty(programFilesX86) ? null : Path.Combine(programFilesX86, "Microsoft Visual Studio", "Installer", "vswhere.exe");
			if (vswhere == null || !File.Exists(vswhere))
				return Array.Empty<string>();
			var start = new ProcessStartInfo(vswhere) {
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				CreateNoWindow = true,
			};
			foreach (string argument in new[] { "-all", "-prerelease", "-sort", "-products", "*", "-requires", ClangComponent, "-property", "installationPath" })
				start.ArgumentList.Add(argument);
			try {
				using var process = Process.Start(start);
				if (process == null)
					return Array.Empty<string>();
				process.ErrorDataReceived += (_, _) => { };
				process.BeginErrorReadLine();
				var output = process.StandardOutput.ReadToEndAsync();
				if (!process.WaitForExit(10000) || !output.Wait(10000)) {
					try { process.Kill(); } catch (InvalidOperationException) { }
					return Array.Empty<string>();
				}
				return output.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) {
				return Array.Empty<string>();
			}
		}
	}
}
