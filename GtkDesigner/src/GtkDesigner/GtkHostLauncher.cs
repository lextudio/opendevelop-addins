using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Surface;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// Prepares the GTK design host's process (Designer.HostLauncher): the GTK 4 runtime must be on the machine, and the
/// child finds it through its own library search path - the user's PATH and dyld variables are never touched.
/// </summary>
public sealed class GtkHostLauncher : DesignerHostLauncher
{
	string? gtkBin;

	public override void Prepare(string hostDll)
	{
		if (OperatingSystem.IsWindows() && (gtkBin = GtkRuntimeLocator.FindWindowsBinDirectory()) == null)
			throw new GtkRuntimeMissingException(GtkText.Get("Runtime.NotFound", "The GTK 4 runtime (libgtk-4-1.dll) was not found, so the GTK designer cannot start.") + "\n\n"
				+ GtkRuntimeLocator.InstallInstructions());
		if (OperatingSystem.IsMacOS()) {
			var warning = GtkRuntimeLocator.PrepareMacOsLibraries(Path.GetDirectoryName(hostDll)!);
			if (warning.Length > 0)
				throw new GtkRuntimeMissingException(warning);
		}
	}

	public override void ConfigureProcess(ProcessStartInfo startInfo)
	{
		// The menus and property names that the host sends are shown in the language of the IDE.
		startInfo.Environment[GtkText.LanguageVariable] = SD.ResourceService.Language;
		// Gir.Core resolves libgtk-4-1.dll and its dependencies through the normal DLL search, so the located GTK bin
		// folder goes first on the child's PATH.
		if (OperatingSystem.IsWindows() && gtkBin != null)
			Prepend(startInfo, "PATH", gtkBin);
		if (OperatingSystem.IsMacOS()) {
			// Homebrew marks gtk4 and libadwaita keg-only (macOS ships GTK3), so their dylibs land in
			// <prefix>/opt/<formula>/lib and are never linked into <prefix>/lib: the opt directories are named explicitly.
			// DYLD_FALLBACK_LIBRARY_PATH is set too because libadwaita loads gtk4's own dependencies through the fallback.
			var directories = new List<string>();
			foreach (var prefix in new[] { "/opt/homebrew", "/usr/local" })
				foreach (var candidate in new[] { "lib", "opt/gtk4/lib", "opt/libadwaita/lib", "opt/glib/lib", "opt/pango/lib", "opt/cairo/lib" }) {
					var full = Path.Combine(prefix, candidate);
					if (Directory.Exists(full) && !directories.Contains(full)) directories.Add(full);
				}
			if (directories.Count > 0) {
				var libraries = string.Join(Path.PathSeparator, directories);
				Prepend(startInfo, "DYLD_LIBRARY_PATH", libraries);
				Prepend(startInfo, "DYLD_FALLBACK_LIBRARY_PATH", libraries);
			}
			// The host is a background process: no Dock icon, no menu bar.
			startInfo.Environment["LSUIElement"] = "1";
			startInfo.Environment["LSBackgroundOnly"] = "1";
		}
	}

	/// <summary>Off Windows there is no pre-check (GTK comes from the system loader paths), so the child's own
	/// DllNotFoundException is what reveals a missing runtime.</summary>
	public override Exception? DescribeStartFailure(Exception exception)
	{
		var text = exception.ToString();
		return text.Contains("DllNotFoundException", StringComparison.Ordinal) && text.Contains("gtk", StringComparison.OrdinalIgnoreCase)
			? new GtkRuntimeMissingException(GtkText.Get("Runtime.NotLoaded", "The GTK 4 runtime could not be loaded, so the GTK designer cannot start.") + "\n\n"
				+ GtkRuntimeLocator.InstallInstructions() + "\n\n" + GtkText.Get("Runtime.HostOutput", "Message of the design host:") + "\n" + exception.Message)
			: null;
	}

	static void Prepend(ProcessStartInfo startInfo, string name, string value)
	{
		var existing = startInfo.Environment.TryGetValue(name, out var current) ? current : null;
		startInfo.Environment[name] = string.IsNullOrEmpty(existing) ? value : value + Path.PathSeparator + existing;
	}
}
