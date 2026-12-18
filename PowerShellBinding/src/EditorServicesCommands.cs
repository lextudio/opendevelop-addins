// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.Views;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>The commands that work in every PowerShell file: scripts, modules and data files.</summary>
	static class PowerShellFiles
	{
		internal static ActivationConstraint Active { get; } =
			ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"(?i)\.ps(1|m1|d1)$");
	}

	/// <summary>
	/// Shows the help of the command at the caret, or of the selected name, in the Output pad: PowerShell Editor Services
	/// runs Get-Help for it (powerShell/showHelp).
	/// </summary>
	[Contribution]
	public sealed class ShowHelpCommand : Command
	{
		/// <summary>The Output pad category the help goes to.</summary>
		public const string OutputName = "PowerShell Help";

		OutputChannel? output;

		public override CommandConfiguration CommandConfiguration => new("Show PowerShell Help") {
			ItemId = "ShowPowerShellHelp",
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(PowerShellFiles.Active)],
			EnabledWhen = PowerShellFiles.Active,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			TextViewSnapshot? view = await Extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			if (view == null)
				return;
			string name = EditorServicesText.CommandName(view.Document.Text, view.Selection.Start, view.Selection.Length, view.CaretOffset);
			if (name.Length == 0)
				return;
			string? result = await EditorServicesText.RequestAsync(Extensibility, view.Document, "powerShell/showHelp", new { text = name }, cancellationToken);
			string? help = EditorServicesText.HelpText(result);
			if (help == null) {
				await Extensibility.Shell().ShowPromptAsync("PowerShell has no help for " + name + ".", PromptOptions.OK, cancellationToken);
				return;
			}
			output ??= await Extensibility.Views().Output.CreateOutputChannelAsync(OutputName, cancellationToken);
			await output.WriteLineAsync(help.TrimEnd());
		}
	}

	/// <summary>
	/// Replaces the aliases in the selection, or in the whole file when nothing is selected, with the commands they stand for
	/// (gci becomes Get-ChildItem), as PowerShell Editor Services expands them (powerShell/expandAlias).
	/// </summary>
	[Contribution]
	public sealed class ExpandAliasesCommand : Command
	{
		public override CommandConfiguration CommandConfiguration => new("Expand PowerShell Aliases") {
			ItemId = "ExpandPowerShellAliases",
			Placements = [CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(PowerShellFiles.Active)],
			EnabledWhen = PowerShellFiles.Active,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			TextViewSnapshot? view = await Extensibility.Editor().GetActiveTextViewAsync(context, cancellationToken);
			if (view == null)
				return;
			TextRange range = view.Selection.Length > 0 ? view.Selection : new TextRange(0, view.Document.Length);
			string text = view.Document.Text.Substring(range.Start, range.Length);
			if (text.Trim().Length == 0)
				return;
			string? result = await EditorServicesText.RequestAsync(Extensibility, view.Document, "powerShell/expandAlias", new { text }, cancellationToken);
			string? expanded = EditorServicesText.ExpandedText(result);
			if (expanded == null || expanded == text)
				return;
			await Extensibility.Editor().EditAsync(batch => batch.Replace(view.Document, range, expanded), cancellationToken);
		}
	}

	/// <summary>The text the editor commands send to PowerShell Editor Services, and what they read from its answers.</summary>
	public static class EditorServicesText
	{
		/// <summary>
		/// Sends a PowerShell Editor Services request about <paramref name="document"/>. Its PowerShell answers these only
		/// once it has finished starting, which takes several seconds after the server first serves the file; until then the
		/// request fails and the IDE gives no result, so it is sent again for a while. A real answer, also "no help", is JSON.
		/// </summary>
		internal static async Task<string?> RequestAsync(OpenDevelopExtensibility extensibility, TextDocumentSnapshot document, string method,
			object parameters, CancellationToken cancellationToken)
		{
			string json = JsonSerializer.Serialize(parameters);
			for (int attempt = 0; ; attempt++) {
				string? result = await extensibility.Languages().SendDocumentRequestAsync(document.FilePath, document.Text, method, json, cancellationToken);
				if (result != null || attempt >= RetryAttempts)
					return result;
				await Task.Delay(RetryDelay, cancellationToken);
			}
		}

		const int RetryAttempts = 30;
		static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(500);

		/// <summary>The selected text when there is one on a single line; otherwise the command name around the caret.</summary>
		public static string CommandName(string text, int selectionStart, int selectionLength, int caret)
		{
			if (selectionLength > 0) {
				string selected = text.Substring(selectionStart, selectionLength).Trim();
				return selected.Contains('\n') ? "" : selected;
			}
			int start = caret, end = caret;
			while (start > 0 && IsNamePart(text[start - 1]))
				start--;
			while (end < text.Length && IsNamePart(text[end]))
				end++;
			return text.Substring(start, end - start).Trim('-');
		}

		// Verb-Noun names, module-qualified names and about_ topics.
		static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '\\';

		/// <summary>The helpText of a powerShell/showHelp answer; null for none.</summary>
		public static string? HelpText(string? result) => Property(result, "helpText");

		/// <summary>The text of a powerShell/expandAlias answer; null for none.</summary>
		public static string? ExpandedText(string? result) => Property(result, "text");

		static string? Property(string? result, string name)
		{
			if (string.IsNullOrEmpty(result))
				return null;
			using var document = JsonDocument.Parse(result);
			return document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
				&& value.GetString()!.Trim().Length > 0 ? value.GetString() : null;
		}
	}
}
