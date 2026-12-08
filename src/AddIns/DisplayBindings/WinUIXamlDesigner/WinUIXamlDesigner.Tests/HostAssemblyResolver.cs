using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace WinUIXamlDesigner.Tests;

/// <summary>
/// Resolves the IDE's assemblies from the installed OpenDevelop the project compiled against (its folder, then its
/// AddIns tree), so the tests run the add-in against exactly that installation without copying it. OPENDEVELOP_APP_PATH
/// (the application executable) overrides the folder recorded at build time.
/// </summary>
static class HostAssemblyResolver
{
	[ModuleInitializer]
	internal static void Install()
	{
		var appPath = Environment.GetEnvironmentVariable("OPENDEVELOP_APP_PATH");
		var hostBin = !string.IsNullOrEmpty(appPath)
			? Path.GetDirectoryName(appPath)
			: typeof(HostAssemblyResolver).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
				.FirstOrDefault(a => a.Key == "OpenDevelopHostBin")?.Value;
		if (string.IsNullOrEmpty(hostBin) || !Directory.Exists(hostBin))
			return;
		var addIns = Path.Combine(hostBin, "AddIns");
		AssemblyLoadContext.Default.Resolving += (context, name) => {
			var file = name.Name + ".dll";
			var path = Path.Combine(hostBin, file);
			if (!File.Exists(path) && Directory.Exists(addIns))
				path = Directory.EnumerateFiles(addIns, file, SearchOption.AllDirectories).FirstOrDefault() ?? "";
			return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
		};
	}
}
