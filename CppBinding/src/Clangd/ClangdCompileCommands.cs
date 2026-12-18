// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ICSharpCode.CppBinding.Clangd
{
	/// <summary>
	/// What clangd needs to know to read one ClCompile item as MSVC compiles it: its file and the evaluated settings of its
	/// project's active configuration. Lists are MSBuild's semicolon-separated values, as the project evaluates them.
	/// </summary>
	sealed record CompileSettings(string File, string ProjectDirectory)
	{
		/// <summary>The project's <c>Platform</c>: <c>Win32</c>, <c>x64</c>, <c>ARM64</c>, ...</summary>
		public string Platform { get; init; } = "";
		public string PreprocessorDefinitions { get; init; } = "";
		public string UndefinePreprocessorDefinitions { get; init; } = "";
		public string AdditionalIncludeDirectories { get; init; } = "";
		/// <summary>The project's <c>IncludePath</c> and <c>ExternalIncludePath</c>: the toolset's and the SDK's headers.</summary>
		public string SystemIncludeDirectories { get; init; } = "";
		public string ForcedIncludeFiles { get; init; } = "";
		/// <summary><c>LanguageStandard</c>: <c>stdcpp14</c>, <c>stdcpp17</c>, <c>stdcpp20</c>, <c>stdcpplatest</c>.</summary>
		public string LanguageStandard { get; init; } = "";
		/// <summary><c>LanguageStandard_C</c>: <c>stdc11</c>, <c>stdc17</c>.</summary>
		public string LanguageStandardC { get; init; } = "";
		/// <summary><c>RuntimeLibrary</c>: <c>MultiThreadedDebugDLL</c> and the like, which decide <c>_DEBUG</c>, <c>_DLL</c> and <c>_MT</c>.</summary>
		public string RuntimeLibrary { get; init; } = "";
		/// <summary><c>CompileAs</c>: <c>CompileAsC</c>, <c>CompileAsCpp</c> or the default (by extension).</summary>
		public string CompileAs { get; init; } = "";
		/// <summary><c>CompileAsManaged</c>: <c>true</c>, <c>NetCore</c>, ... for C++/CLI; empty or <c>false</c> for native code.</summary>
		public string CompileAsManaged { get; init; } = "";
	}

	/// <summary>
	/// Writes the <c>compile_commands.json</c> clangd reads (its <c>--compile-commands-dir</c>), with clang-cl command lines
	/// that give each file the macros, include folders and language its project compiles it with, so that clangd's
	/// inactive regions, completion and diagnostics match what cl.exe sees.
	/// </summary>
	static class ClangdCompileCommands
	{
		public const string FileName = "compile_commands.json";

		static readonly Dictionary<string, string> Targets = new(StringComparer.OrdinalIgnoreCase) {
			["Win32"] = "i686-pc-windows-msvc",
			["x86"] = "i686-pc-windows-msvc",
			["x64"] = "x86_64-pc-windows-msvc",
			["ARM64"] = "aarch64-pc-windows-msvc",
		};

		static readonly Dictionary<string, string> CppStandards = new(StringComparer.OrdinalIgnoreCase) {
			["stdcpp14"] = "/std:c++14",
			["stdcpp17"] = "/std:c++17",
			["stdcpp20"] = "/std:c++20",
			["stdcpplatest"] = "/std:c++latest",
		};

		static readonly Dictionary<string, string> CStandards = new(StringComparer.OrdinalIgnoreCase) {
			["stdc11"] = "/std:c11",
			["stdc17"] = "/std:c17",
		};

		static readonly Dictionary<string, string> RuntimeLibraries = new(StringComparer.OrdinalIgnoreCase) {
			["MultiThreaded"] = "/MT",
			["MultiThreadedDebug"] = "/MTd",
			["MultiThreadedDLL"] = "/MD",
			["MultiThreadedDebugDLL"] = "/MDd",
		};

		/// <summary>The clang-cl command line for one file; clangd takes the driver mode from its first word.</summary>
		public static IReadOnlyList<string> CreateArguments(CompileSettings settings)
		{
			var arguments = new List<string> { "clang-cl" };
			if (Targets.TryGetValue(settings.Platform.Trim(), out string target))
				arguments.Add("--target=" + target);

			bool isC = settings.CompileAs.Equals("CompileAsC", StringComparison.OrdinalIgnoreCase)
				|| (!settings.CompileAs.Equals("CompileAsCpp", StringComparison.OrdinalIgnoreCase)
				    && Path.GetExtension(settings.File).Equals(".c", StringComparison.OrdinalIgnoreCase));
			if (settings.CompileAs.Equals("CompileAsC", StringComparison.OrdinalIgnoreCase))
				arguments.Add("/TC");
			else if (settings.CompileAs.Equals("CompileAsCpp", StringComparison.OrdinalIgnoreCase))
				arguments.Add("/TP");
			var standards = isC ? CStandards : CppStandards;
			if (standards.TryGetValue((isC ? settings.LanguageStandardC : settings.LanguageStandard).Trim(), out string standard))
				arguments.Add(standard);
			if (RuntimeLibraries.TryGetValue(settings.RuntimeLibrary.Trim(), out string runtime))
				arguments.Add(runtime);

			// clang-cl cannot compile C++/CLI, but it can see the code as cl /clr does: these are the macros that /clr
			// defines, so the managed branches of #ifdef _MANAGED and the like are the active ones.
			string managed = settings.CompileAsManaged.Trim();
			if (managed.Length > 0 && !managed.Equals("false", StringComparison.OrdinalIgnoreCase))
				arguments.AddRange(new[] { "/D__cplusplus_cli=200406", "/D_MANAGED=1", "/D_M_CEE=001" });

			arguments.AddRange(Split(settings.PreprocessorDefinitions).Select(name => "/D" + name));
			arguments.AddRange(Split(settings.UndefinePreprocessorDefinitions).Select(name => "/U" + name));
			arguments.AddRange(Split(settings.AdditionalIncludeDirectories).Select(directory => "/I" + FullPath(settings.ProjectDirectory, directory)));
			// System headers: clangd then does not warn about them, as cl does not.
			arguments.AddRange(Split(settings.SystemIncludeDirectories).Select(directory => "/imsvc" + FullPath(settings.ProjectDirectory, directory)));
			arguments.AddRange(Split(settings.ForcedIncludeFiles).Select(file => "/FI" + FullPath(settings.ProjectDirectory, file)));
			arguments.Add("/c");
			arguments.Add(settings.File);
			return arguments;
		}

		/// <summary>The database for these files, as JSON.</summary>
		public static string ToJson(IEnumerable<CompileSettings> files)
		{
			var entries = files.Select(settings => new {
				directory = settings.ProjectDirectory,
				file = settings.File,
				arguments = CreateArguments(settings),
			});
			// Not HTML-safe escaping: the file is only read by clangd, and "/std:c++20" stays readable.
			return JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
		}

		/// <summary>
		/// Writes the database into <paramref name="directory"/> unless it already holds the same: clangd reloads the file
		/// when it changes, and reads it whole, so it is replaced in one move rather than written in place.
		/// </summary>
		/// <returns>Whether the file changed.</returns>
		public static bool Write(string directory, IEnumerable<CompileSettings> files)
		{
			string json = ToJson(files);
			string path = Path.Combine(directory, FileName);
			if (File.Exists(path) && File.ReadAllText(path, Encoding.UTF8) == json)
				return false;
			Directory.CreateDirectory(directory);
			string temporary = path + ".tmp";
			File.WriteAllText(temporary, json, new UTF8Encoding(false));
			File.Move(temporary, path, overwrite: true);
			return true;
		}

		/// <summary>The values of an MSBuild list, without empty ones, repeats or MSBuild's unexpanded <c>%(...)</c>.</summary>
		static IEnumerable<string> Split(string list)
			=> (list ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Where(value => !value.StartsWith("%(", StringComparison.Ordinal))
				.Distinct(StringComparer.OrdinalIgnoreCase);

		static string FullPath(string projectDirectory, string path)
		{
			path = path.Trim('"');
			return Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(projectDirectory, path));
		}
	}
}
