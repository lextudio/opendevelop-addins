// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>
	/// Run Selection (F8, as in VS Code): runs the selected code, or the caret's line when nothing is selected, in one lasting
	/// PowerShell session in the IDE's terminal, so what one run defines the next can use.
	/// </summary>
	[Contribution]
	public sealed class RunSelectionCommand : Command
	{
		/// <summary>PowerShell code files; a data file (.psd1) holds no code to run.</summary>
		internal static ActivationConstraint CodeActive { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)\.ps(1|m1)$");

		public override CommandConfiguration CommandConfiguration => new("Run Selection") {
			ItemId = "RunPowerShellSelection",
			// The Debug menu first: the shortcut goes with the first placement, and a main menu item binds it on the main window
			// (the editor's context menu is only built when it opens).
			Placements = [
				CommandPlacement.KnownPlacements.DebugMenu.WithVisibleWhen(CodeActive),
				CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(CodeActive),
			],
			EnabledWhen = CodeActive,
			// F8 is also Build Solution: this one holds only while a PowerShell file is the active editor.
			Shortcut = new CommandShortcut(ModifierKey.None, "F8") { ActivationConstraint = CodeActive },
		};

		int runs;

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			TextViewSnapshot? view = await Extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			if (view == null)
				return;
			string code = SelectionRun.CodeToRun(view.Document.Text, view.Selection.Start, view.Selection.Length, view.CaretOffset);
			if (code.Length == 0)
				return;
			string? shell = await PwshLocator.LocateAsync(Extensibility, cancellationToken);
			if (shell == null) {
				await Extensibility.Shell().ShowPromptAsync(PowerShellLanguage.MissingServerMessage + " " + PowerShellLanguage.HelpUrl,
					PromptOptions.OK, cancellationToken);
				return;
			}
			string line = SelectionRun.CommandLine(code, () => {
				string file = Path.Combine(EditorServicesLaunch.PrepareSessionFolder(), "selection-" + Interlocked.Increment(ref runs) + ".ps1");
				File.WriteAllText(file, code);
				return file;
			});
			// A running session takes the line as typed input; otherwise the session starts with it, after the profile has loaded,
			// so nothing is typed before PowerShell is ready for it.
			bool sent = await Extensibility.Shell().SendTerminalTextAsync(SelectionRun.SessionKey, line + "\r", cancellationToken);
			if (!sent)
				await Extensibility.Shell().OpenTerminalAsync(SelectionRun.Request(shell, line, Path.GetDirectoryName(view.FilePath)!, OperatingSystem.IsWindows()), cancellationToken);
		}
	}

	/// <summary>What Run Selection runs, and how.</summary>
	public static class SelectionRun
	{
		/// <summary>The terminal of the session every run shares.</summary>
		public const string SessionKey = "powershell:selection";

		/// <summary>
		/// The selected text, or without a selection the caret's line, trimmed of the blank lines and line breaks around it; empty
		/// when there is nothing to run.
		/// </summary>
		public static string CodeToRun(string text, int selectionStart, int selectionLength, int caretOffset)
		{
			string code;
			if (selectionLength > 0) {
				code = text.Substring(selectionStart, selectionLength);
			} else {
				int caret = Math.Clamp(caretOffset, 0, text.Length);
				int start = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
				int end = text.IndexOf('\n', caret);
				code = text.Substring(start, (end < 0 ? text.Length : end) - start);
			}
			return code.Trim('\r', '\n').TrimEnd();
		}

		/// <summary>
		/// The line to run: one line of code as it is, so it shows and goes into the history; several lines dot-sourced from the
		/// file <paramref name="writeFile"/> writes, because typed line by line PowerShell would run each complete line on its own
		/// (an <c>if</c> before the <c>else</c> on the next line). Dot-sourcing keeps what the code defines in the session.
		/// </summary>
		public static string CommandLine(string code, Func<string> writeFile)
			=> code.Contains('\n') || code.Contains('\r') ? ". " + EditorServicesLaunch.Quote(writeFile()) : code;

		/// <summary>The session's terminal, started with the first line to run and then kept open.</summary>
		public static TerminalRequest Request(string shell, string line, string workingDirectory, bool isWindows)
		{
			var arguments = new List<string> { "-NoLogo", "-NoExit" };
			// A selection of several lines runs as a script file, which Windows PowerShell's default policy refuses.
			EditorServicesLaunch.AddExecutionPolicy(arguments, isWindows);
			arguments.AddRange(["-Command", line]);
			return new TerminalRequest(shell, arguments, workingDirectory, "PowerShell", SessionKey);
		}
	}
}
