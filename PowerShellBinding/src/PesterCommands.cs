// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>
	/// Run Pester Tests: runs the Describe, Context or It block at the caret of a *.Tests.ps1 file, or the whole file when the
	/// caret is in none, with Pester in the IDE's terminal, as VS Code's "Run tests" does.
	/// </summary>
	[Contribution]
	public sealed class RunPesterTestsCommand : Command
	{
		internal static ActivationConstraint TestFileActive { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)\.tests\.ps1$");

		public override CommandConfiguration CommandConfiguration => new("Run Pester Tests") {
			ItemId = "RunPesterTests",
			Placements = [
				CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(TestFileActive),
				CommandPlacement.KnownPlacements.DebugMenu.WithVisibleWhen(TestFileActive),
			],
			EnabledWhen = TestFileActive,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var target = await PesterTarget.OfActiveViewAsync(Extensibility, context, cancellationToken);
			if (target == null)
				return;
			var settings = await PowerShellSettings.ReadAsync(Extensibility, cancellationToken);
			string? shell = PwshLocator.Locate(settings.Executable);
			if (shell == null) {
				await Extensibility.Shell().ShowPromptAsync(PowerShellLanguage.MissingServerMessage + " " + PowerShellLanguage.HelpUrl,
					PromptOptions.OK, cancellationToken);
				return;
			}
			string runner = PesterRun.WriteRunner(EditorServicesLaunch.PrepareSessionFolder(), target.File, target.Line);
			await Extensibility.Shell().OpenTerminalAsync(new TerminalRequest(shell, ["-NoLogo", "-File", runner],
				ScriptRun.WorkingDirectory(target.File), PesterRun.Title(target), "powershell:pester:" + target.File), cancellationToken);
		}
	}

	/// <summary>Debug Pester Tests: as Run Pester Tests, in the debugger, so the test file's breakpoints stop.</summary>
	[Contribution]
	public sealed class DebugPesterTestsCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Debug Pester Tests") {
			ItemId = "DebugPesterTests",
			Placements = [
				CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(RunPesterTestsCommand.TestFileActive),
				CommandPlacement.KnownPlacements.DebugMenu.WithVisibleWhen(RunPesterTestsCommand.TestFileActive),
			],
			EnabledWhen = RunPesterTestsCommand.TestFileActive,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			var target = await PesterTarget.OfActiveViewAsync(Extensibility, context, cancellationToken);
			if (target == null)
				return;
			var settings = await PowerShellSettings.ReadAsync(Extensibility, cancellationToken);
			string runner = PesterRun.WriteRunner(EditorServicesLaunch.PrepareSessionFolder(), target.File, target.Line);
			await DebugScriptCommand.DebugAsync(Extensibility, runner, null, ScriptRun.WorkingDirectory(target.File), PesterRun.Title(target),
				settings, cancellationToken);
		}
	}

	/// <summary>The tests to run: a file, and the line of the block in it (null for the whole file).</summary>
	public sealed record PesterTarget(string File, int? Line, string? Block)
	{
		/// <summary>The block at the caret of the active test file, saved first; null when no test file is active.</summary>
		internal static async Task<PesterTarget?> OfActiveViewAsync(OpenDevelopExtensibility extensibility, IClientContext context, CancellationToken cancellationToken)
		{
			TextViewSnapshot? view = await extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			if (view == null || !view.Document.FilePath.EndsWith(".Tests.ps1", StringComparison.OrdinalIgnoreCase))
				return null;
			await extensibility.Documents().SaveDocumentAsync(view.Document.FilePath, cancellationToken);
			var block = PesterRun.BlockAt(view.Document.Text, view.CaretOffset);
			return new PesterTarget(view.Document.FilePath, block?.Line, block?.Name);
		}
	}

	/// <summary>How the tests run: a small script that calls Invoke-Pester for the file, filtered to one block by its line.</summary>
	public static class PesterRun
	{
		static readonly Regex BlockStart = new(@"^[ \t]*(?<kind>Describe|Context|It)\b[ \t]+(?<name>'[^']*'|""[^""]*""|\S+)?",
			RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant);

		/// <summary>
		/// The innermost Describe, Context or It block that contains <paramref name="offset"/> (its 1-based line and a name to
		/// show); null when the offset is in none. A block reaches from its keyword to the brace that closes the first brace
		/// after it.
		/// </summary>
		public static (int Line, string Name)? BlockAt(string text, int offset)
		{
			(int Line, string Name)? found = null;
			foreach (Match match in BlockStart.Matches(text)) {
				if (match.Index > offset)
					break;
				int end = BlockEnd(text, match.Index + match.Length);
				if (end < 0 || offset > end)
					continue;
				int line = 1;
				for (int i = 0; i < match.Index; i++)
					if (text[i] == '\n')
						line++;
				string name = match.Groups["kind"].Value + (match.Groups["name"].Success ? " " + match.Groups["name"].Value.Trim('\'', '"') : "");
				found = (line, name);
			}
			return found;
		}

		// The offset of the brace that closes the first '{' at or after start; -1 when there is none. Braces inside quotes and
		// comments are not told apart, which is good enough for test blocks.
		static int BlockEnd(string text, int start)
		{
			int open = text.IndexOf('{', start);
			if (open < 0)
				return -1;
			int depth = 0;
			for (int i = open; i < text.Length; i++) {
				if (text[i] == '{')
					depth++;
				else if (text[i] == '}' && --depth == 0)
					return i;
			}
			return -1;
		}

		/// <summary>
		/// The runner's text: Pester 5 or later, Detailed output, the exit code is the number of failed tests, and a clear
		/// message when Pester is not installed.
		/// </summary>
		public static string Runner(string file, int? line)
		{
			string path = EditorServicesLaunch.Quote(file);
			return string.Join("\n",
				"if (-not (Get-Module -ListAvailable -Name Pester | Where-Object Version -ge '5.0')) {",
				"    Write-Host 'Pester 5 or later is not installed. Install it with: Install-Module Pester -Scope CurrentUser'",
				"    exit 1",
				"}",
				"Import-Module Pester -MinimumVersion 5.0",
				"$configuration = New-PesterConfiguration",
				"$configuration.Run.Path = " + path,
				"$configuration.Run.Exit = $true",
				"$configuration.Output.Verbosity = 'Detailed'",
				line is int at ? "$configuration.Filter.Line = " + EditorServicesLaunch.Quote(file + ":" + at) : "",
				"Invoke-Pester -Configuration $configuration",
				"");
		}

		/// <summary>Writes the runner into <paramref name="sessionFolder"/> and returns its path.</summary>
		public static string WriteRunner(string sessionFolder, string file, int? line)
		{
			string runner = Path.Combine(sessionFolder, "pester-" + Guid.NewGuid().ToString("N")[..12] + ".ps1");
			File.WriteAllText(runner, Runner(file, line));
			return runner;
		}

		public static string Title(PesterTarget target) => Path.GetFileName(target.File) + (target.Block != null ? " > " + target.Block : "");
	}
}
