using System;
using System.Reflection;
using ICSharpCode.SharpDevelop;
using ICSharpCode.Core;
namespace ICSharpCode.WinUIXamlDesigner;
public sealed class RegisterDevFlowActionsCommand
{
	/// <summary>
	/// Selects which WinUI runtime host backs the designer: <c>uno</c> (out-of-process Uno
	/// child), <c>microsoft</c> (out-of-process Windows App SDK child), <c>surface</c> (the
	/// upstream WinUI Surface renderer behind a provisioned, version-matched host; the default for
	/// Microsoft WinUI projects, see SurfaceDesignRuntimeHostBootstrap), or unset for that default.
	/// (The in-process ProGPU host is gone: its XAML compiler packages were
	/// removed upstream, and <c>progpu</c> is now an unrecognized value.) Without it the registry
	/// simply prefers whichever factory registered last
	/// and silently falls back, which makes "which backend did this test actually exercise?"
	/// depend on whether the Uno child binary happens to be deployed - fine at runtime, useless
	/// for a test that means to pin one backend. Follows the repo's existing OD_TEST_MODE /
	/// UNO_DESIGN_DPI environment-override convention.
	/// </summary>
	public const string RuntimeSelectionVariable = "OD_WINUI_RUNTIME";

	/// <summary>The persisted counterpart of <see cref="RuntimeSelectionVariable"/> (a string property: <c>uno</c>, <c>microsoft</c> or
	/// <c>surface</c>), used when the variable is not set.</summary>
	public const string RuntimePreferenceProperty = "WinUIXamlDesigner.Runtime";
	/// <summary>The Microsoft WinUI default. There is no fallback from the Surface host to another host: when it cannot be used the designer
	/// reports why (see <see cref="WinUIRuntimeSelection.HostsToRegister"/>).</summary>
	public const string DefaultRuntimePreference = WinUIRuntimeSelection.DefaultRuntime;

	const string UnoBootstrap =
		"ICSharpCode.WinUIXamlDesigner.UnoDesignHost.UnoDesignRuntimeHostBootstrap, ICSharpCode.WinUIXamlDesigner.UnoDesignHost";
	const string MicrosoftWinUIBootstrap =
		"ICSharpCode.WinUIXamlDesigner.UnoDesignHost.MicrosoftWinUIDesignRuntimeHostBootstrap, ICSharpCode.WinUIXamlDesigner.UnoDesignHost";
	const string SurfaceBootstrap =
		"ICSharpCode.WinUIXamlDesigner.UnoDesignHost.SurfaceDesignRuntimeHostBootstrap, ICSharpCode.WinUIXamlDesigner.UnoDesignHost";

	public void Run()
	{
		// The environment variable wins (tests pin a backend with it); otherwise the stored preference, then the default.
		// Same values, read once at start-up.
		var selection = WinUIRuntimeSelection.Resolve(
			Environment.GetEnvironmentVariable(RuntimeSelectionVariable),
			SD.PropertyService.Get(RuntimePreferenceProperty, DefaultRuntimePreference),
			out var unrecognized);
		if (unrecognized != null) {
			LoggingService.Warn(
				$"Ignoring unrecognized {RuntimeSelectionVariable}='{unrecognized}' (expected 'microsoft', 'surface' or 'uno'); using '{selection}'.");
		}

		// Each factory accepts only documents of its own runtime family (Uno projects the Uno host, Microsoft WinUI projects the Surface or the
		// Microsoft host), so a process-wide preference can never route an Uno project to a Microsoft host. Which hosts are registered, and in
		// what order, is WinUIRuntimeSelection.HostsToRegister: the default (surface) registers no Microsoft host, so a Surface host that
		// cannot be used is reported, never silently replaced.
		foreach (var host in WinUIRuntimeSelection.HostsToRegister(selection.ToLowerInvariant())) {
			Register(host switch {
				"surface" => SurfaceBootstrap,
				"microsoft" => MicrosoftWinUIBootstrap,
				_ => UnoBootstrap
			});
		}
	}

	static void Register(string bootstrapTypeName)
	{
		var type = Type.GetType(bootstrapTypeName, throwOnError: false) ?? LoadBesideAddIn(bootstrapTypeName);
		if (type == null) {
			LoggingService.Warn($"WinUI designer runtime bootstrap not found: {bootstrapTypeName}");
			return;
		}
		type.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
	}

	/// <summary>The bootstraps live in ICSharpCode.WinUIXamlDesigner.UnoDesignHost.dll beside this add-in's assembly, which
	/// <see cref="Type.GetType(string, bool)"/> does not probe when the add-in is installed outside the application folder.</summary>
	static Type LoadBesideAddIn(string assemblyQualifiedTypeName)
	{
		var comma = assemblyQualifiedTypeName.IndexOf(',');
		var directory = System.IO.Path.GetDirectoryName(typeof(RegisterDevFlowActionsCommand).Assembly.Location);
		if (comma < 0 || string.IsNullOrEmpty(directory))
			return null;
		var path = System.IO.Path.Combine(directory, assemblyQualifiedTypeName.Substring(comma + 1).Trim() + ".dll");
		if (!System.IO.File.Exists(path))
			return null;
		var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(RegisterDevFlowActionsCommand).Assembly)
			?? System.Runtime.Loader.AssemblyLoadContext.Default;
		return context.LoadFromAssemblyPath(path).GetType(assemblyQualifiedTypeName.Substring(0, comma).Trim(), throwOnError: false);
	}
}
