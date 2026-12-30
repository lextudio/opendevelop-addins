// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ICSharpCode.CppBinding.Clangd;
using ICSharpCode.SharpDevelop;

namespace ICSharpCode.CppBinding.Project
{
	/// <summary>Visual Studio or its Build Tools with the C++ compiler: what a .vcxproj needs to be evaluated and built.</summary>
	sealed class CppBuildTools
	{
		/// <summary>
		/// The folder the user selected in Tools > Options > .NET SDK, empty for the newest: the setting of VisualStudioBuildTools in the IDE.
		/// Read by its name, because this add-in also runs in IDEs without that class; there it is always empty.
		/// </summary>
		const string SelectedInstallationKey = "VisualStudioBuildTools.Installation";

		static CppBuildTools found;

		CppBuildTools(string installation, string targets, string msBuild)
		{
			MSBuild = msBuild;
			// With VCTargetsPath alone the .NET SDK's MSBuild evaluates the project without an error, but with an empty
			// VCToolsInstallDir and a broken IncludePath. With these three it gets the same values as the MSBuild of the C++ tools.
			Properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
				["VCTargetsPath"] = targets + Path.DirectorySeparatorChar,
				["VsInstallRoot"] = installation,
				["VSInstallDir"] = installation + Path.DirectorySeparatorChar,
			};
		}

		/// <summary>The MSBuild.exe that builds C++ projects; the .NET SDK's cannot run the C++ tasks.</summary>
		public string MSBuild { get; }

		/// <summary>What the .NET SDK's MSBuild must be told to evaluate a C++ project.</summary>
		public IReadOnlyDictionary<string, string> Properties { get; }

		/// <summary>The installation the user selected, which no other replaces, or the newest one; null when there is none. The newest is
		/// looked for again until there is one, and when the one that was found has been removed or lost its C++ part, so that neither
		/// needs a restart.</summary>
		public static CppBuildTools Find()
		{
			string selected = SD.PropertyService.Get(SelectedInstallationKey, string.Empty);
			if (!string.IsNullOrEmpty(selected))
				return FromInstallation(selected);
			// The field is read once: another thread may set it.
			var tools = found;
			if (tools != null)
				tools = FromInstallation(tools.Properties["VsInstallRoot"]);
			return found = tools ?? VisualStudioInstallations.Find().Select(FromInstallation).FirstOrDefault(candidate => candidate != null);
		}

		/// <summary>Why there are no tools: the folder the user selected has no MSBuild.exe, or the C++ part has to be installed.</summary>
		public static string DescribeMissing()
		{
			string selected = SD.PropertyService.Get(SelectedInstallationKey, string.Empty);
			// An IDE with that setting has this text too.
			return !string.IsNullOrEmpty(selected) && MSBuildIn(selected) == null
				? string.Format(SD.ResourceService.GetString("Build.VisualStudio.NoMSBuild"), selected)
				: SD.ResourceService.GetString("ICSharpCode.CppBinding.BuildToolsNotFound");
		}

		internal static string MSBuildIn(string installation)
		{
			string bin = Path.Combine(installation, "MSBuild", "Current", "Bin");
			return new[] { Path.Combine(bin, RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64", "MSBuild.exe"), Path.Combine(bin, "MSBuild.exe") }
				.FirstOrDefault(File.Exists);
		}

		internal static CppBuildTools FromInstallation(string installation)
		{
			installation = installation.TrimEnd('\\', '/');
			if (!Directory.Exists(Path.Combine(installation, "VC", "Tools", "MSVC")))
				return null;
			string root = Path.Combine(installation, "MSBuild", "Microsoft", "VC");
			string targets = !Directory.Exists(root) ? null : Directory.GetDirectories(root, "v*")
				.Where(folder => File.Exists(Path.Combine(folder, "Microsoft.Cpp.Default.props")))
				.OrderByDescending(folder => int.TryParse(Path.GetFileName(folder).AsSpan(1), out int version) ? version : 0)
				.FirstOrDefault();
			string msBuild = MSBuildIn(installation);
			return targets == null || msBuild == null ? null : new CppBuildTools(installation, targets, msBuild);
		}
	}
}
