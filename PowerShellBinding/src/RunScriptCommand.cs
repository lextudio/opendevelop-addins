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
	/// folder. Running a script that is still running shows its tab instead of starting it twice (the terminal's session key);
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
			var settings = await PowerShellSettings.ReadAsync(Extensibility, cancellationToken);
			string? shell = PwshLocator.Locate(settings.Executable);
			if (shell == null) {
				await Extensibility.Shell().ShowPromptAsync(PowerShellLanguage.MissingServerMessage + " " + PowerShellLanguage.HelpUrl,
					PromptOptions.OK, cancellationToken);
				return;
			}
			await Extensibility.Documents().SaveDocumentAsync(path, cancellationToken);
			await Extensibility.Shell().OpenTerminalAsync(Request(shell, path, settings.ScriptArguments), cancellationToken);
		}

		static TerminalRequest Request(string shell, string script, string scriptArguments)
			=> new(shell, ScriptRun.Arguments(script, scriptArguments), ScriptRun.WorkingDirectory(script), ScriptRun.Title(script), ScriptRun.SessionKey(script));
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

		public static string WorkingDirectory(string script) => Path.GetDirectoryName(script)!;

		public static string Title(string script) => Path.GetFileName(script);

		public static string SessionKey(string script) => "powershell:run:" + script;
	}
}
