// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>
	/// Runs the active script, saved first, in the IDE's terminal with the PowerShell that serves the language, in the script's
	/// folder (<see cref="ScriptRunner"/>, as Ctrl+F5 does in a folder workspace). Running a script that is still running shows its tab instead of starting it twice (the terminal's session key);
	/// once it has ended, the next run opens a new tab.
	/// </summary>
	[Contribution]
	public sealed class RunScriptCommand : Command
	{
		/// <summary>Scripts only: a module or data file cannot be run by itself.</summary>
		internal static ActivationConstraint ScriptActive { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)\.ps1$");

		public override CommandConfiguration CommandConfiguration => new("Run PowerShell Script") {
			ItemId = "RunPowerShellScript",
			Placements = [
				CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(ScriptActive),
				CommandPlacement.KnownPlacements.DebugMenu.WithVisibleWhen(ScriptActive),
			],
			EnabledWhen = ScriptActive,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? path = await context.GetActiveDocumentPathAsync(cancellationToken);
			if (path == null || !path.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
				return;
			await Extensibility.Shell().StartFileAsync(path, debug: false, cancellationToken);
		}
	}

	/// <summary>
	/// Runs and debugs scripts for the IDE: F5 and Ctrl+F5 of a folder workspace, and the two commands of this add-in. The IDE
	/// has saved the script and gives it the launch profile of <c>&lt;name&gt;.run.json</c> beside it; a script without one gets the
	/// arguments of Options.
	/// </summary>
	[Contribution]
	public sealed class ScriptRunner : FileRunner
	{
		public override FileRunnerConfiguration FileRunnerConfiguration => new(".ps1");

		public override async Task StartAsync(FileRunContext context, CancellationToken cancellationToken)
		{
			var settings = await PowerShellSettings.ReadAsync(Extensibility, cancellationToken);
			string scriptArguments = context.Arguments ?? settings.ScriptArguments;
			if (context.Debug) {
				await DebugScriptCommand.DebugAsync(Extensibility, context.FilePath, scriptArguments, context.WorkingDirectory, Path.GetFileName(context.FilePath),
					settings, cancellationToken, context.Environment);
				return;
			}
			string? shell = PwshLocator.Locate(settings.Executable);
			if (shell == null) {
				await Extensibility.Shell().ShowPromptAsync(PowerShellLanguage.MissingServerMessage + " " + PowerShellLanguage.HelpUrl,
					PromptOptions.OK, cancellationToken);
				return;
			}
			await Extensibility.Shell().OpenTerminalAsync(ScriptRun.Request(shell, context, scriptArguments), cancellationToken);
		}
	}

	/// <summary>The terminal program for a script: the user's own PowerShell session, profile included, in the script's folder.</summary>
	public static class ScriptRun
	{
		/// <summary>
		/// Without arguments -File, so the path needs no escaping. With them -Command, so they are read as PowerShell reads
		/// them (quotes, -Switch, @(1, 2)), as Debug PowerShell Script passes them; the script's exit code is the program's.
		/// </summary>
		public static IReadOnlyList<string> Arguments(string script, string? scriptArguments = null)
			=> string.IsNullOrWhiteSpace(scriptArguments)
				? ["-NoLogo", "-File", script]
				: ["-NoLogo", "-Command", "& " + EditorServicesLaunch.Quote(script) + " " + scriptArguments.Trim() + "; exit $LASTEXITCODE"];

		/// <summary>The terminal tab that runs the script of <paramref name="context"/>, in its folder and with its variables.</summary>
		public static TerminalRequest Request(string shell, FileRunContext context, string? scriptArguments)
			=> new(shell, Arguments(context.FilePath, scriptArguments), context.WorkingDirectory, Title(context.FilePath), SessionKey(context.FilePath)) {
				Environment = context.Environment,
			};

		public static string WorkingDirectory(string script) => Path.GetDirectoryName(script)!;

		public static string Title(string script) => Path.GetFileName(script);

		public static string SessionKey(string script) => "powershell:run:" + script;
	}
}
