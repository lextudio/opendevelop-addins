// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OpenDevelop.PythonBinding
{
	/// <summary>Where an interpreter was found.</summary>
	public enum PythonEnvironmentKind
	{
		/// <summary>A virtual environment (<c>.venv</c> or <c>venv</c>) in the project's or file's folder or above.</summary>
		Local,
		/// <summary>The virtual environment the IDE was started in (<c>VIRTUAL_ENV</c>).</summary>
		Active,
		/// <summary>A conda environment.</summary>
		Conda,
		/// <summary>A Python that pyenv installed.</summary>
		Pyenv,
		/// <summary>A Python that uv installed (<c>uv python install</c>).</summary>
		Uv,
		/// <summary>A Python registered under PEP 514 (Windows).</summary>
		Registered,
		/// <summary>A Python on the PATH or in the usual folders.</summary>
		System,
	}

	/// <summary>One Python interpreter the IDE can run, debug and check code with.</summary>
	/// <param name="Python">The interpreter's full path.</param>
	/// <param name="Kind">Where it was found.</param>
	/// <param name="Name">A short name: the environment's folder, or the interpreter's file name.</param>
	/// <param name="Version">Its version when the files around it say so without running it; null otherwise.</param>
	/// <param name="Prefix">The environment's folder (the one holding <c>pyvenv.cfg</c> or <c>conda-meta</c>); null for a system Python.</param>
	public sealed record PythonEnvironment(string Python, PythonEnvironmentKind Kind, string Name, string? Version, string? Prefix)
	{
		/// <summary>What a list shows: <c>.venv (3.12.4) – local</c>.</summary>
		public string DisplayName => Name + (Version != null ? " (" + Version + ")" : "") + " – " + Kind switch {
			PythonEnvironmentKind.Local => "virtual environment",
			PythonEnvironmentKind.Active => "active virtual environment",
			PythonEnvironmentKind.Conda => "conda",
			PythonEnvironmentKind.Pyenv => "pyenv",
			PythonEnvironmentKind.Uv => "uv",
			PythonEnvironmentKind.Registered => "installed",
			_ => "system",
		};

		/// <summary>Whether it is a virtual environment of its own, which packages can be installed into without touching others.</summary>
		public bool IsVirtual => Kind is PythonEnvironmentKind.Local or PythonEnvironmentKind.Active
			|| Prefix != null && File.Exists(Path.Combine(Prefix, "pyvenv.cfg"));
	}

	/// <summary>
	/// Finds the Python interpreters on this machine without running them: virtual environments beside the code, the active one,
	/// conda, pyenv and uv environments, PEP 514 registrations on Windows, and the Python on the PATH. The IDE designs this itself
	/// rather than following one tool, so that every source counts the same.
	/// </summary>
	public static class PythonEnvironments
	{
		/// <summary>The folder names a virtual environment beside the code usually has; the first found is the default.</summary>
		public static readonly IReadOnlyList<string> LocalNames = [".venv", "venv"];

		/// <summary>The machine's inputs to <see cref="Discover(string?, Sources)"/>, so tests can give their own.</summary>
		public sealed record Sources(string Home, IReadOnlyList<string> PathFolders, bool IsWindows)
		{
			public string? VirtualEnv { get; init; }
			public string? CondaPrefix { get; init; }
			public string? PyenvRoot { get; init; }
			public string? UvPythonDirectory { get; init; }
			/// <summary>PEP 514 registrations: (display name, version, interpreter).</summary>
			public IReadOnlyList<(string Name, string? Version, string Python)> Registered { get; init; } = [];

			public static Sources FromMachine()
			{
				string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
				string? Variable(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value && Path.IsPathFullyQualified(value) ? value : null;
				bool windows = OperatingSystem.IsWindows();
				return new Sources(home, ToolLocator.SearchFolders().ToArray(), windows) {
					VirtualEnv = Variable("VIRTUAL_ENV"),
					CondaPrefix = Variable("CONDA_PREFIX"),
					PyenvRoot = Variable("PYENV_ROOT"),
					UvPythonDirectory = Variable("UV_PYTHON_INSTALL_DIR")
						?? (windows && Variable("APPDATA") is { } appData ? Path.Combine(appData, "uv", "python") : null),
					Registered = OperatingSystem.IsWindows() ? WindowsRegistry.Read() : [],
				};
			}
		}

		/// <summary>The interpreters for code in <paramref name="folder"/> (or none in particular), the nearest local environment first.</summary>
		public static IReadOnlyList<PythonEnvironment> Discover(string? folder) => Discover(folder, Sources.FromMachine());

		public static IReadOnlyList<PythonEnvironment> Discover(string? folder, Sources sources)
		{
			var found = new List<PythonEnvironment>();
			var seen = new HashSet<string>(sources.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
			void Add(PythonEnvironment? environment)
			{
				if (environment != null && seen.Add(Path.GetFullPath(environment.Python)))
					found.Add(environment);
			}

			for (string? current = folder != null ? Path.GetFullPath(folder) : null; current != null; current = Path.GetDirectoryName(current))
				foreach (string name in LocalNames)
					Add(FromPrefix(Path.Combine(current, name), PythonEnvironmentKind.Local, sources.IsWindows));
			if (sources.VirtualEnv != null)
				Add(FromPrefix(sources.VirtualEnv, PythonEnvironmentKind.Active, sources.IsWindows));

			foreach (string prefix in CondaPrefixes(sources))
				Add(FromPrefix(prefix, PythonEnvironmentKind.Conda, sources.IsWindows));
			foreach (string version in Children(Path.Combine(sources.PyenvRoot ?? Path.Combine(sources.Home, ".pyenv"), "versions")).OrderByDescending(VersionKey))
				Add(FromPrefix(version, PythonEnvironmentKind.Pyenv, sources.IsWindows));
			string uv = sources.UvPythonDirectory ?? Path.Combine(sources.Home, ".local", "share", "uv", "python");
			foreach (string install in Children(uv).OrderByDescending(VersionKey))
				Add(FromPrefix(install, PythonEnvironmentKind.Uv, sources.IsWindows));
			foreach (var (name, version, python) in sources.Registered)
				if (File.Exists(python))
					Add(new PythonEnvironment(python, PythonEnvironmentKind.Registered, name, version, Path.GetDirectoryName(python)));
			foreach (string folderOnPath in sources.PathFolders)
				foreach (string name in sources.IsWindows ? new[] { "python.exe" } : new[] { "python3", "python" }) {
					string python = Path.Combine(folderOnPath, name);
					// The Microsoft Store's python.exe in WindowsApps only offers to install Python.
					if (File.Exists(python) && !python.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
						Add(new PythonEnvironment(python, PythonEnvironmentKind.System, name, VersionIn(Path.GetFileName(ResolveLink(python))), null));
				}
			return found;
		}

		/// <summary>The interpreter inside an environment folder, or null when it has none.</summary>
		public static string? InterpreterIn(string prefix, bool isWindows)
		{
			string[] candidates = isWindows
				? [Path.Combine(prefix, "Scripts", "python.exe"), Path.Combine(prefix, "python.exe")]
				: [Path.Combine(prefix, "bin", "python"), Path.Combine(prefix, "bin", "python3")];
			return candidates.FirstOrDefault(File.Exists);
		}

		static PythonEnvironment? FromPrefix(string prefix, PythonEnvironmentKind kind, bool isWindows)
		{
			if (!Directory.Exists(prefix) || InterpreterIn(prefix, isWindows) is not { } python)
				return null;
			return new PythonEnvironment(python, kind, Path.GetFileName(prefix.TrimEnd('/', '\\')), VersionOf(prefix), prefix);
		}

		/// <summary>The version the environment's files give: <c>pyvenv.cfg</c>, conda's package records, or the folder's name.</summary>
		public static string? VersionOf(string prefix)
		{
			string config = Path.Combine(prefix, "pyvenv.cfg");
			if (File.Exists(config)) {
				foreach (string line in File.ReadLines(config)) {
					int equals = line.IndexOf('=');
					if (equals > 0 && line[..equals].Trim() is "version" or "version_info" && VersionIn(line[(equals + 1)..]) is { } version)
						return version;
				}
			}
			string condaMeta = Path.Combine(prefix, "conda-meta");
			if (Directory.Exists(condaMeta)) {
				var match = Directory.EnumerateFiles(condaMeta, "python-*.json")
					.Select(file => Regex.Match(Path.GetFileName(file), @"^python-(\d+\.\d+(?:\.\d+)?)-")).FirstOrDefault(m => m.Success);
				if (match != null)
					return match.Groups[1].Value;
			}
			return VersionIn(Path.GetFileName(prefix.TrimEnd('/', '\\')));
		}

		static string? VersionIn(string text) => Regex.Match(text, @"(?<![\d.])(\d+\.\d+(?:\.\d+)?)") is { Success: true } m ? m.Groups[1].Value : null;

		static Version VersionKey(string folder)
			=> VersionIn(Path.GetFileName(folder)) is { } text && Version.TryParse(text, out var version) ? version : new Version(0, 0);

		static IEnumerable<string> CondaPrefixes(Sources sources)
		{
			if (sources.CondaPrefix != null)
				yield return sources.CondaPrefix;
			// conda records every environment it creates here, wherever it lives.
			string recorded = Path.Combine(sources.Home, ".conda", "environments.txt");
			if (File.Exists(recorded))
				foreach (string line in File.ReadLines(recorded))
					if (line.Trim() is { Length: > 0 } prefix && Path.IsPathFullyQualified(prefix))
						yield return prefix;
			foreach (string distribution in new[] { "miniconda3", "anaconda3", "miniforge3", "mambaforge", "micromamba" }) {
				string root = Path.Combine(sources.Home, distribution);
				yield return root;
				foreach (string environment in Children(Path.Combine(root, "envs")))
					yield return environment;
			}
		}

		static IEnumerable<string> Children(string folder)
		{
			try {
				return Directory.Exists(folder) ? Directory.GetDirectories(folder).OrderBy(d => d, StringComparer.Ordinal).ToArray() : [];
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				return [];
			}
		}

		static string ResolveLink(string path)
		{
			try {
				return File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
			} catch (IOException) {
				return path;
			}
		}

		static class WindowsRegistry
		{
			// PEP 514: Software\Python\<company>\<tag>\InstallPath, with ExecutablePath or the folder's python.exe.
			[System.Runtime.Versioning.SupportedOSPlatform("windows")]
			internal static IReadOnlyList<(string, string?, string)> Read()
			{
				var found = new List<(string, string?, string)>();
				foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine }) {
					try {
						using var python = hive.OpenSubKey(@"Software\Python");
						if (python == null)
							continue;
						foreach (string company in python.GetSubKeyNames()) {
							// PyLauncher registers the py launcher, not an interpreter.
							if (company == "PyLauncher")
								continue;
							using var companyKey = python.OpenSubKey(company);
							foreach (string tag in companyKey?.GetSubKeyNames() ?? []) {
								using var tagKey = companyKey!.OpenSubKey(tag);
								using var install = tagKey?.OpenSubKey("InstallPath");
								string? executable = install?.GetValue("ExecutablePath") as string
									?? (install?.GetValue(null) is string folder ? Path.Combine(folder, "python.exe") : null);
								if (executable != null)
									found.Add((tagKey!.GetValue("DisplayName") as string ?? company + " " + tag, tagKey.GetValue("SysVersion") as string ?? VersionIn(tag), executable));
							}
						}
					} catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) {
					}
				}
				return found;
			}
		}
	}
}
