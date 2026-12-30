// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace ICSharpCode.CppBinding.Clangd
{
	/// <summary>The installations of Visual Studio and its Build Tools, as vswhere lists them.</summary>
	static class VisualStudioInstallations
	{
		/// <summary>Their folders, releases before previews, newest first; <paramref name="filter"/> are further arguments of vswhere.</summary>
		public static IEnumerable<string> Find(params string[] filter)
			=> List(filter).Concat(List(filter.Prepend("-prerelease"))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

		static IEnumerable<string> List(IEnumerable<string> filter)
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
			foreach (string argument in new[] { "-all", "-sort", "-products", "*", "-property", "installationPath" }.Concat(filter))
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
