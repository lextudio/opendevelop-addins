// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.FirefoxDebugger
{
	/// <summary>
	/// Turns a <c>"type": "firefox"</c> launch configuration into a session of firefox-debugadapter, the DAP server of VS Code's
	/// Debugger for Firefox. The adapter starts the browser itself (a temporary profile and <c>-no-remote</c>, so it runs
	/// beside a browser the user has open) and closes it when the session stops.
	/// </summary>
	public static class FirefoxLaunch
	{
		/// <summary>The launch.json type this add-in debugs.</summary>
		public const string Type = "firefox";

		/// <summary>How long the adapter waits for the browser to open its debugger port, unless the configuration says.</summary>
		public const int StartTimeoutSeconds = 30;

		/// <summary>The adapter's entry point inside its payload folder.</summary>
		public const string AdapterScript = "adapter.bundle.js";

		/// <summary>The files whose breakpoints the adapter gets: scripts, their sources behind source maps, and pages.</summary>
		public static readonly IReadOnlyList<string> BreakpointExtensions =
			[".js", ".mjs", ".cjs", ".jsx", ".ts", ".mts", ".cts", ".tsx", ".html", ".htm", ".vue", ".svelte"];

		/// <summary>
		/// The adapter session for the configuration. <paramref name="browserExecutable"/> is used unless the configuration names
		/// its own <c>firefoxExecutable</c>; <paramref name="port"/> is the browser's debugger port unless it names a <c>port</c>.
		/// <see cref="InvalidOperationException"/>, saying what to do, when a piece is missing.
		/// </summary>
		public static DebugAdapterLaunch Create(DebugConfigurationContext context, string payloadFolder, string? nodeExecutable,
			string? browserExecutable, int port)
		{
			ArgumentNullException.ThrowIfNull(context);
			if (!string.Equals(context.Request, "launch", StringComparison.OrdinalIgnoreCase))
				throw new InvalidOperationException("Only \"request\": \"launch\" configurations can be debugged in Firefox for now; '" + context.Name
					+ "' asks for \"" + context.Request + "\".");
			string script = Path.Combine(Path.GetFullPath(payloadFolder), AdapterScript);
			if (!File.Exists(script))
				throw new InvalidOperationException("The Firefox debug adapter is missing from the add-in (" + script + ").");
			if (string.IsNullOrEmpty(nodeExecutable) || !File.Exists(nodeExecutable))
				throw new InvalidOperationException("Debugging in Firefox runs the Firefox debug adapter with Node.js, and Node was not found. Install it, or name it in the "
					+ NodeLocator.OverrideVariable + " environment variable.");
			var settings = AdapterConfiguration(context, browserExecutable, port);
			return new DebugAdapterLaunch(context.Name, Path.GetFullPath(nodeExecutable), [script], settings.ToJsonString()) {
				AdapterId = Type,
				WorkingDirectory = Path.GetDirectoryName(script),
				BreakpointExtensions = BreakpointExtensions,
			};
		}

		/// <summary>
		/// The arguments of the adapter's <c>launch</c> request: the whole configuration as VS Code sends it (the IDE has
		/// expanded its variables), <c>file</c> as a full path, <c>webRoot</c> as a full path for a <c>url</c> (the workspace
		/// folder when it is not set) and left out for a <c>file</c>, and the browser, port and start timeout chosen here where the
		/// configuration names none.
		/// </summary>
		public static JsonObject AdapterConfiguration(DebugConfigurationContext context, string? browserExecutable, int port)
		{
			ArgumentNullException.ThrowIfNull(context);
			var settings = JsonNode.Parse(context.Configuration) as JsonObject
				?? throw new InvalidOperationException("The configuration '" + context.Name + "' is not a JSON object.");
			string root = context.WorkspaceFolder;
			// The adapter reads these from its launch arguments, as VS Code sends them: without "request" it attaches.
			settings["name"] = context.Name;
			settings["type"] = Type;
			settings["request"] = "launch";
			string? url = Text(settings, "url"), file = Text(settings, "file");
			if (url == null && file == null)
				throw new InvalidOperationException("The configuration '" + context.Name + "' needs a \"url\" or a \"file\".");
			if (file != null)
				settings["file"] = Path.GetFullPath(file, root);
			// The web root maps a page's URLs to files; a file page's scripts are files already, and the adapter refuses a
			// webRoot without a url.
			if (url == null)
				settings.Remove("webRoot");
			else
				settings["webRoot"] = Text(settings, "webRoot") is { } webRoot ? Path.GetFullPath(webRoot, root) : root;
			if (Text(settings, "firefoxExecutable") == null) {
				if (string.IsNullOrEmpty(browserExecutable))
					throw new InvalidOperationException("No Firefox-family browser (Firefox, Firefox Developer Edition, Firefox Nightly, Zen or LibreWolf) was found. Install one, "
						+ "or name one in the configuration's \"firefoxExecutable\" or in the " + FirefoxExecutableLocator.OverrideVariable + " environment variable.");
				settings["firefoxExecutable"] = browserExecutable;
			}
			if (settings["port"] is not JsonValue)
				settings["port"] = port;
			// Seconds the adapter waits for the browser's debugger port; its own default, 5, is about what a fresh profile of Zen
			// takes to start (3.8 s measured).
			if (settings["timeout"] is not JsonValue)
				settings["timeout"] = StartTimeoutSeconds;
			return settings;
		}

		static string? Text(JsonObject settings, string property)
			=> settings[property] is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() is { Length: > 0 } text ? text : null;
	}

	/// <summary>Locates an already-installed Firefox, or a browser built on it, without downloading one.</summary>
	public static class FirefoxExecutableLocator
	{
		/// <summary>The environment variable that names the browser to use, ahead of the installed ones.</summary>
		public const string OverrideVariable = "FIREFOX_PATH";

		/// <summary>
		/// The browser FIREFOX_PATH names, else the first installed Firefox, Firefox Developer Edition, Firefox Nightly, Zen or
		/// LibreWolf; null when none is found.
		/// </summary>
		public static string? FindInstalled() => Candidates().FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) is { } found
			? Path.GetFullPath(found) : null;

		/// <summary>Where it looks, in order.</summary>
		public static IEnumerable<string?> Candidates()
		{
			yield return Environment.GetEnvironmentVariable(OverrideVariable);
			if (OperatingSystem.IsWindows()) {
				foreach (var root in new[] {
					Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
					Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
					Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) }) {
					if (string.IsNullOrEmpty(root))
						continue;
					yield return Path.Combine(root, "Mozilla Firefox", "firefox.exe");
					yield return Path.Combine(root, "Firefox Developer Edition", "firefox.exe");
					yield return Path.Combine(root, "Firefox Nightly", "firefox.exe");
					yield return Path.Combine(root, "Zen Browser", "zen.exe");
					yield return Path.Combine(root, "LibreWolf", "librewolf.exe");
				}
			} else if (OperatingSystem.IsMacOS()) {
				yield return "/Applications/Firefox.app/Contents/MacOS/firefox";
				yield return "/Applications/Firefox Developer Edition.app/Contents/MacOS/firefox";
				yield return "/Applications/Firefox Nightly.app/Contents/MacOS/firefox";
				yield return "/Applications/Zen.app/Contents/MacOS/zen";
				yield return "/Applications/LibreWolf.app/Contents/MacOS/librewolf";
			} else {
				foreach (var name in new[] { "firefox", "firefox-esr", "firefox-developer-edition", "firefox-nightly", "zen-browser", "librewolf" })
					yield return "/usr/bin/" + name;
				yield return "/snap/bin/firefox";
			}
		}
	}

	/// <summary>
	/// Finds Node.js the way the IDE's own Node support does: the <c>OD_NODE_BIN</c> override, then PATH, then the usual install
	/// folders (Homebrew, nvm's newest version, Volta, the Windows installer). The first match wins.
	/// </summary>
	public static class NodeLocator
	{
		public const string OverrideVariable = "OD_NODE_BIN";

		public static string? FindNode()
		{
			string? configured = Environment.GetEnvironmentVariable(OverrideVariable);
			if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
				return Path.GetFullPath(configured);
			string name = OperatingSystem.IsWindows() ? "node.exe" : "node";
			foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
				if (directory.Length > 0 && Path.IsPathFullyQualified(directory) && File.Exists(Path.Combine(directory, name)))
					return Path.Combine(directory, name);
			}
			return InstallFolders().Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
		}

		static IEnumerable<string> InstallFolders()
		{
			string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			if (OperatingSystem.IsWindows()) {
				yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs");
			} else {
				yield return "/opt/homebrew/bin";
				yield return "/usr/local/bin";
				yield return "/usr/bin";
			}
			if (string.IsNullOrEmpty(home))
				yield break;
			string nvm = Path.Combine(home, ".nvm", "versions", "node");
			if (Directory.Exists(nvm)) {
				foreach (string version in Directory.GetDirectories(nvm).OrderByDescending(v => Version.TryParse(Path.GetFileName(v).TrimStart('v'), out var parsed) ? parsed : new Version()))
					yield return Path.Combine(version, "bin");
			}
			yield return Path.Combine(home, ".volta", "bin");
		}
	}
}
