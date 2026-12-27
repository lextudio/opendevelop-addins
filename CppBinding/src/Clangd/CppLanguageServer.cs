// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ICSharpCode.CppBinding.Project;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Languages;

namespace ICSharpCode.CppBinding.Clangd
{
	/// <summary>Starts serving C and C++ files from clangd when the IDE starts.</summary>
	[Contribution]
	public sealed class CppLanguageServerStartup : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Load the C++ language server") {
			RunAtStartup = true,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> CppLanguageServer.RegisterAsync(Extensibility, cancellationToken);
	}

	/// <summary>
	/// Serves the C and C++ files through clangd, as the open solution's .vcxproj projects compile them: the IDE's LSP
	/// client starts it, and this class keeps the compile commands it reads current. Those live in a folder of this IDE
	/// process under the temporary folder, never in the user's source tree, together with clangd's background index.
	/// </summary>
	static class CppLanguageServer
	{
		static readonly TraceSource Log = ExtensionLog.For(typeof(CppLanguageServer).Assembly);
		static CompileCommandsUpdater updater;

		public static async Task RegisterAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			string clangd = await Task.Run(ClangdLocator.Find, cancellationToken);
			if (clangd == null) {
				const string message = "No clangd: C and C++ files get no language server. Install Visual Studio's \"C++ Clang tools for Windows\" or LLVM.";
				Log.Info(message);
				await SD.MainThread.InvokeAsync(() => MissingClangdNotice.Start(message));
				return;
			}
			string directory = PrepareDirectory();
			await extensibility.Languages().RegisterLanguageServerAsync(
				new LanguageServerRegistration("cpp", CppBindingExtension.SourceExtensions, clangd, new[] {
					// clangd keeps reading this file and reloads it when the updater rewrites it.
					"--compile-commands-dir=" + directory,
					"--log=error",
				}), cancellationToken);
			Log.Info("C and C++ files are served by " + clangd + ", with compile commands in " + directory);
			await SD.MainThread.InvokeAsync(() => {
				updater ??= new CompileCommandsUpdater(directory);
				updater.Start();
			});
		}

		/// <summary>This process's folder, with an empty database: clangd ignores a folder that does not exist when it starts.</summary>
		static string PrepareDirectory()
		{
			string root = Path.Combine(Path.GetTempPath(), "OpenDevelop", "clangd");
			DeleteFoldersOfEndedProcesses(root);
			string directory = Path.Combine(root, Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
			ClangdCompileCommands.Write(directory, Array.Empty<CompileSettings>());
			return directory;
		}

		static void DeleteFoldersOfEndedProcesses(string root)
		{
			if (!Directory.Exists(root))
				return;
			foreach (string folder in Directory.EnumerateDirectories(root)) {
				if (!int.TryParse(Path.GetFileName(folder), out int processId) || processId == Environment.ProcessId || IsRunning(processId))
					continue;
				try {
					Directory.Delete(folder, recursive: true);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
					// Still in use; the next start tries again.
				}
			}

			static bool IsRunning(int processId)
			{
				try {
					using var process = Process.GetProcessById(processId);
					return !process.HasExited;
				} catch (ArgumentException) {
					return false;
				} catch (InvalidOperationException) {
					return false;
				}
			}
		}

		/// <summary>Rewrites the database when the solution, its active configuration or a C++ project's files change.</summary>
		sealed class CompileCommandsUpdater
		{
			readonly string directory;
			ISolution solution;
			bool started;
			bool scheduled;

			public CompileCommandsUpdater(string directory) => this.directory = directory;

			public void Start()
			{
				if (started)
					return;
				started = true;
				SD.ProjectService.CurrentSolutionChanged += (_, e) => Attach(e.NewValue);
				SD.ProjectService.ProjectItemAdded += (_, e) => { if (e.Project is CppProject) Schedule(); };
				SD.ProjectService.ProjectItemRemoved += (_, e) => { if (e.Project is CppProject) Schedule(); };
				Attach(SD.ProjectService.CurrentSolution);
			}

			void Attach(ISolution newSolution)
			{
				if (solution != null) {
					solution.ActiveConfigurationChanged -= OnChanged;
					solution.Projects.CollectionChanged -= OnProjectsChanged;
				}
				solution = newSolution;
				if (solution != null) {
					solution.ActiveConfigurationChanged += OnChanged;
					solution.Projects.CollectionChanged += OnProjectsChanged;
				}
				Schedule();
			}

			void OnChanged(object sender, EventArgs e) => Schedule();
			void OnProjectsChanged(IReadOnlyCollection<IProject> removed, IReadOnlyCollection<IProject> added) => Schedule();

			// After the change that asked for it has finished: a new configuration reaches the projects after the
			// solution's event, and adding several files raises one event each.
			void Schedule()
			{
				if (scheduled)
					return;
				scheduled = true;
				SD.MainThread.InvokeAsyncAndForget(() => {
					scheduled = false;
					Update();
				}, DispatcherPriority.Background);
			}

			void Update()
			{
				try {
					var files = solution?.Projects.OfType<CppProject>().SelectMany(CompileSettingsOf).ToArray() ?? Array.Empty<CompileSettings>();
					if (ClangdCompileCommands.Write(directory, files))
						Log.Info($"C++ compile commands for {files.Length} file(s) written to {directory}.");
				} catch (Exception ex) {
					// Runs on the main thread from the dispatcher: a project that fails to evaluate must not take the IDE down.
					Log.Warn("The C++ compile commands could not be written.", ex);
				}
			}

			static IEnumerable<CompileSettings> CompileSettingsOf(CppProject project)
			{
				string projectDirectory = project.Directory.ToString();
				string platform = project.GetEvaluatedProperty("Platform") ?? "";
				string systemIncludes = (project.GetEvaluatedProperty("IncludePath") ?? "") + ";" + (project.GetEvaluatedProperty("ExternalIncludePath") ?? "");
				var metadata = new[] {
					"PreprocessorDefinitions", "UndefinePreprocessorDefinitions", "AdditionalIncludeDirectories", "ForcedIncludeFiles",
					"LanguageStandard", "LanguageStandard_C", "RuntimeLibrary", "CompileAs", "CompileAsManaged",
				}.ToDictionary(name => name, name => project.GetEvaluatedItems(ItemType.ClCompile.ItemName, name)
					.GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
					.ToDictionary(group => group.Key, group => group.First().Value, StringComparer.OrdinalIgnoreCase));
				string Value(string name, string file) => metadata[name].TryGetValue(file, out string value) ? value ?? "" : "";
				return metadata["PreprocessorDefinitions"].Keys.Select(file => new CompileSettings(file, projectDirectory) {
					Platform = platform,
					PreprocessorDefinitions = Value("PreprocessorDefinitions", file),
					UndefinePreprocessorDefinitions = Value("UndefinePreprocessorDefinitions", file),
					AdditionalIncludeDirectories = Value("AdditionalIncludeDirectories", file),
					SystemIncludeDirectories = systemIncludes,
					ForcedIncludeFiles = Value("ForcedIncludeFiles", file),
					LanguageStandard = Value("LanguageStandard", file),
					LanguageStandardC = Value("LanguageStandard_C", file),
					RuntimeLibrary = Value("RuntimeLibrary", file),
					CompileAs = Value("CompileAs", file),
					CompileAsManaged = Value("CompileAsManaged", file),
				}).ToArray();
			}
		}
	}
}
