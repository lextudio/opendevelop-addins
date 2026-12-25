// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// Opens the one Stride session of this process (see stride-game-studio.md). A session is a process-wide singleton of Stride's,
// as in its Game Studio: one game at a time.

#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

using Stride.Assets.Editor;
using Stride.Core.Assets;
using Stride.Core.Assets.Editor.Services;
using Stride.Core.Assets.Editor.ViewModels;
using Stride.Core.Diagnostics;
using Stride.Core.Presentation.ViewModels;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>A game that stays closed because the user answered a question of Stride's with no.</summary>
	sealed class StrideGameDeclinedException(string message) : Exception(message);

	static class StrideEditorHost
	{
		static readonly SemaphoreSlim gate = new(1, 1);
		static readonly string addinDirectory = Path.GetDirectoryName(typeof(StrideEditorHost).Assembly.Location) ?? "";
		static WpfDispatcherService? dispatcher;
		static SessionViewModel? session;
		static string? openSessionPath;
		// The games whose question was answered with no: not every scene of such a game asks again
		static readonly Dictionary<string, string> declined = new(StringComparer.OrdinalIgnoreCase);

		/// <summary>The version of the Stride the add-in is built from, such as 4.5.12-beta.</summary>
		public static string StrideVersion { get; } =
			(typeof(PackageSession).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

		// Before any type of Stride's editor loads: its module initializers load further assemblies and native libraries.
		static StrideEditorHost()
		{
			// Stride writes caches and logs beside the program by default, where the IDE must not write. It reads this once.
			AppContext.SetData("Stride.WritableDirectory", Path.Combine(PropertyService.ConfigDirectory, "Stride"));

			// What Stride only writes to its own log belongs in the IDE's log too.
			GlobalLogger.GlobalMessageLogged += message => Log(message);

			// Stride works on threads of its own (asset build, shader compilation, the game). An exception that escapes one of them
			// ends the IDE, and the runtime's own message can be lost: record the cause.
			AppDomain.CurrentDomain.UnhandledException += (_, e) => {
				LoggingService.Fatal("[Stride] unhandled exception on a background thread (the IDE ends): " + e.ExceptionObject);
				Console.Error.WriteLine("[Stride] UNHANDLED: " + e.ExceptionObject);
				Console.Error.Flush();
			};

			AssemblyLoadContext.Default.Resolving += (context, name) => {
				var candidate = Path.Combine(addinDirectory, name.Name + ".dll");
				if (!File.Exists(candidate))
					return null;
				// This handler also sees requests that have nothing to do with Stride, such as those of the .NET SDK's MSBuild and
				// NuGet targets: a file of the same name and another version would break them.
				if (name.Version != null && AssemblyName.GetAssemblyName(candidate).Version != name.Version)
					return null;
				return context.LoadFromAssemblyPath(candidate);
			};
			// Stride is built with newer NuGet libraries than the IDE. One process has one copy of a library, and it is the IDE's.
			AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
				if (e.RequestingAssembly is not { IsDynamic: false } requesting || Path.GetDirectoryName(requesting.Location) != addinDirectory)
					return null;
				var hostCopy = Path.Combine(AppContext.BaseDirectory, new AssemblyName(e.Name).Name + ".dll");
				return File.Exists(hostCopy) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(hostCopy) : null;
			};
		}

		/// <summary>
		/// Opens the session of a package, or returns it when it is open. Throws <see cref="NotSupportedException"/> when another
		/// package is open, and <see cref="StrideGameDeclinedException"/> when the user answered a question of Stride's with no, now or
		/// before; <paramref name="askAgain"/> then asks again.
		/// </summary>
		public static async Task<SessionViewModel> OpenSessionAsync(string sdpkgPath, System.Windows.Threading.Dispatcher uiDispatcher, bool askAgain)
		{
			// Several documents of one game can open at the same time, when the IDE restores a solution
			await gate.WaitAsync();
			try {
				if (session != null) {
					if (string.Equals(openSessionPath, sdpkgPath, StringComparison.OrdinalIgnoreCase))
						return session;
					throw new NotSupportedException(
						$"Another Stride game is already open ('{openSessionPath}'). Stride can edit one game at a time in a process.");
				}
				if (!askAgain && declined.TryGetValue(sdpkgPath, out var reason))
					throw new StrideGameDeclinedException(reason);
				session = await await uiDispatcher.InvokeAsync(() => OpenNewSessionAsync(sdpkgPath, uiDispatcher));
				openSessionPath = sdpkgPath;
				return session;
			} finally {
				gate.Release();
			}
		}

		static async Task<SessionViewModel> OpenNewSessionAsync(string sdpkgPath, System.Windows.Threading.Dispatcher uiDispatcher)
		{
			if (dispatcher == null) {
				PackageSessionPublicHelper.FindAndSetMSBuildVersion(Path.GetDirectoryName(sdpkgPath)!);
				VSProjectHelper.BuildRunner = StrideBuildRunner.RunAsync;
				// Registers the assets, plugins and editors of Stride's own layers
				RuntimeHelpers.RunModuleConstructor(typeof(StrideEditorPlugin).Module.ModuleHandle);
				// Each editor of Stride's registers these two itself; without them a scene is an asset of no particular kind
				AssetsPlugin.RegisterPlugin(typeof(StrideDefaultAssetsPlugin));
				AssetsPlugin.RegisterPlugin(typeof(StrideEditorPlugin));
				AssetsPlugin.DiscoverPlugins();
				// The add-in shows no asset thumbnails
				foreach (var plugin in AssetsPlugin.RegisteredPlugins.OfType<StrideEditorPlugin>())
					plugin.EnableThumbnailService = false;
				dispatcher = new WpfDispatcherService(uiDispatcher);
			}

			var dialogs = new AddinDialogService();
			var plugins = new StridePluginHost(dispatcher);
			var services = new ViewModelServiceProvider([dispatcher, dialogs, plugins, new WpfClipboardService(), new WpfGameViewportService()]);
			var result = new PackageSessionResult();
			SessionViewModel? opened;
			try {
				opened = await SessionViewModel.OpenSessionAsync(sdpkgPath, result, new StrideMainViewModel(services), services);
			} finally {
				foreach (var message in result.Messages.Where(message => message.Type >= LogMessageType.Warning))
					Log(message);
			}
			// Stride also hands out a session whose game it did not upgrade, with none of its assets in it
			if (opened != null && opened.LocalPackages.Any(package => package.Package.State != PackageState.AssetsReady)) {
				opened.Destroy();
				opened = null;
			}
			if (opened == null) {
				plugins.Dispose();
				if (dialogs.DeclinedWith is { } button) {
					var reason = dialogs.Upgrades == false
						? "This game was made with an older version of Stride, and it was not upgraded. No file of it was changed. The project tree, code, "
							+ $"build and run go on working. Its scenes and prefabs can be opened here once it is upgraded to Stride {StrideVersion}."
						: $"The game was not opened, because Stride's question was answered with \"{button}\".";
					declined[sdpkgPath] = reason;
					throw new StrideGameDeclinedException(reason);
				}
				throw new InvalidOperationException($"Stride could not open '{sdpkgPath}'." + Environment.NewLine
					+ string.Join(Environment.NewLine, result.Messages.Where(message => message.IsError()).Take(10)));
			}

			// The services of the session that the scene editor needs: the asset builder, the game settings
			plugins.InitializeSession(opened);
			opened.PluginsInitialized();
			declined.Remove(sdpkgPath);
			if (dialogs.Upgrades == true)
				ShowUpgradeReport(opened);
			return opened;
		}

		/// <summary>Opens what Stride wrote about an upgrade: what it did, and what is left to do by hand.</summary>
		static void ShowUpgradeReport(SessionViewModel opened)
		{
			var reports = opened.LocalPackages
				.Select(package => package.Package.Container)
				.OfType<SolutionProject>()
				.Select(project => UpgradeReportWriter.GetPath(UpgradeReportWriter.FindOwner(project.FullPath)))
				.Distinct()
				.Where(File.Exists);
			foreach (var report in reports)
				SD.FileService.OpenFile(FileName.Create(report), false);
		}

		static void Log(ILogMessage message)
		{
			var text = "[Stride] " + message;
			if (message is LogMessage { Exception: { } exception })
				text += " | " + exception;
			if (message.IsError())
				LoggingService.Error(text);
			else if (message.Type == LogMessageType.Warning)
				LoggingService.Warn(text);
		}
	}
}
