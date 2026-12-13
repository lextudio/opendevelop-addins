using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Languages;
using OpenDevelop.Extensibility.Workspaces;

namespace ICSharpCode.WinUIXamlDesigner
{
	/// <summary>
	/// Registers this addin's XAML language servers through the new API's language servers, one per runtime it designs:
	/// Microsoft's profile-aware WinUiXaml.LanguageServer for Microsoft WinUI and Uno. Both are WinUI markup, but each
	/// runtime implements Microsoft.UI.Xaml with its own assemblies, so each has its own server reading only those; the
	/// IDE routes each .xaml file to the server of its runtime (<see cref="LanguageServerRegistration.XamlRuntime"/>). The
	/// servers run on the .NET SDK chosen in Options. Also registers the XAML source editor's Toolbox for WinUI/Uno files.
	/// </summary>
	static class RegisterXamlLanguageServersCommand
	{
		public static void RegisterToolbox()
		{
			// The XAML source editor's Toolbox for WinUI/Uno files (see XamlDialectRegistry).
			XamlDialectRegistry.RegisterBuiltInToolsContent(XamlDialectKeys.WinUI, () => WinUIXamlToolbox.Instance.ToolboxControl);
			XamlDialectRegistry.RegisterBuiltInToolsContent(XamlDialectKeys.Uno, () => WinUIXamlToolbox.Instance.ToolboxControl);
		}

		public static async Task RegisterServersAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var log = ExtensionLog.For(typeof(RegisterXamlLanguageServersCommand).Assembly);
			DotNetSdkSnapshot sdk = await extensibility.Workspaces().GetDotNetSdkAsync(cancellationToken);
			if (sdk == null) {
				log.Warn("WinUIXamlDesigner: no .NET SDK; WinUI and Uno XAML have no language service.");
				return;
			}
			foreach (var (runtime, folder, framework) in new[] {
				("MicrosoftWinUI", "WinUIXamlLanguageServer", "winui"),
				("Uno", "UnoXamlLanguageServer", "uno"),
			}) {
				string server = FindServer(folder, "WinUiXaml.LanguageServer.dll");
				if (server == null) {
					log.Warn($"WinUIXamlDesigner: WinUiXaml.LanguageServer.dll is not deployed (LanguageServices/{folder} beside the add-in); {runtime} XAML has no language service.");
					continue;
				}
				await extensibility.Languages().RegisterLanguageServerAsync(
					new LanguageServerRegistration("xaml", new[] { ".xaml" }, sdk.DotNetPath, new[] { "exec", server, "--framework", framework }) {
						XamlRuntime = runtime,
						WorkingDirectory = Path.GetDirectoryName(server),
					}, cancellationToken);
			}
		}

		// Deployed inside this add-in's folder (LanguageServices/<folder>/); the IDE-wide AddIns/LanguageServices location
		// is the fallback for a checkout that still deploys them there.
		static string FindServer(string folder, string assembly)
		{
			var addInDirectory = Path.GetDirectoryName(typeof(RegisterXamlLanguageServersCommand).Assembly.Location);
			var local = string.IsNullOrEmpty(addInDirectory) ? null : Path.Combine(addInDirectory, "LanguageServices", folder, assembly);
			return local != null && File.Exists(local) ? local : XamlLanguageServers.FindDeployedServer(folder, assembly);
		}
	}
}
