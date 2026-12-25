// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// Stride's questions and messages, shown with the IDE's own message service. A question that gets no answer (its window is
// closed) takes the answer that changes nothing: before 2026-12-24 every question was answered with OK, which upgraded and saved
// the game of an older Stride version without asking. File pickers answer "cancelled"; the asset, package and template dialogs of
// Game Studio keep Stride's default for a host without them, which is "cancelled" too.

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ICSharpCode.Core;

using Stride.Core.Assets.Editor.Services;
using Stride.Core.Assets.Editor.ViewModels.Progress;
using Stride.Core.Assets.Presentation.ViewModels;
using Stride.Core.Diagnostics;
using Stride.Core.IO;
using Stride.Core.Presentation.Services;
using Stride.Core.Presentation.Windows;

namespace ICSharpCode.StrideGameStudio
{
	sealed class AddinDialogService : IEditorDialogService, IProgressWindowService
	{
		const string Caption = "Stride";

		/// <summary>The button that declined the last question, or null when the last question was accepted.</summary>
		public string? DeclinedWith { get; private set; }

		/// <summary>The answer to the question whether to upgrade the game, or null when it was not asked.</summary>
		public bool? Upgrades { get; private set; }

		public bool HasMainWindow => false;
		public void Exit(int exitCode = 0) { }

		public Task<MessageBoxResult> MessageBoxAsync(string message, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(Show(message, buttons, image));
		public Task<int> MessageBoxAsync(string message, IReadOnlyCollection<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(Ask(message, buttons));
		public Task<CheckedMessageBoxResult> CheckedMessageBoxAsync(string message, bool? isChecked, string checkboxMessage, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(new CheckedMessageBoxResult(Show(message, buttons, image), isChecked ?? false));
		public Task<CheckedMessageBoxResult> CheckedMessageBoxAsync(string message, bool? isChecked, string checkboxMessage, IReadOnlyCollection<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(new CheckedMessageBoxResult(Ask(message, buttons), isChecked ?? false));
		public Task<int> CheckedMessageBoxAsync(string message, IReadOnlyCollection<DialogCheckBoxInfo> checkBoxes, IReadOnlyCollection<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
		{
			// The IDE's dialog has no check boxes: they keep the state Stride gives them, and the text lists those that are on. Only
			// the package upgrade has any: a backup, which is on, and the same answer for every package, which is off.
			var on = checkBoxes.Where(box => box.IsChecked == true).Select(box => "\u2713 " + box.Content);
			string text = string.Join(Environment.NewLine + Environment.NewLine, on.Prepend(UpgradeEffects).Prepend(message.TrimEnd()));
			// Stride recommends an upgrade in one case; here the Enter key never changes a game
			int answer = Ask(text, buttons, acceptsWithEnter: false);
			Upgrades = DeclinedWith == null;
			return Task.FromResult(answer);
		}

		public Task<UFile?> OpenFilePickerAsync(UDirectory? initialPath = null, IReadOnlyList<FilePickerFilter>? filters = null) => Task.FromResult<UFile?>(null);
		public Task<IReadOnlyList<UFile>> OpenMultipleFilesPickerAsync(UDirectory? initialPath = null, IReadOnlyList<FilePickerFilter>? filters = null) => Task.FromResult<IReadOnlyList<UFile>>([]);
		public Task<UDirectory?> OpenFolderPickerAsync(UDirectory? initialPath = null) => Task.FromResult<UDirectory?>(null);
		public Task<UFile?> SaveFilePickerAsync(UDirectory? initialPath = null, IReadOnlyList<FilePickerFilter>? filters = null, string? defaultExtension = null, string? defaultFileName = null) => Task.FromResult<UFile?>(null);
		public Task<AssetViewModel> OpenAssetPickerAsync(ISessionViewModel session, IEnumerable<Type> acceptedTypes, Func<AssetViewModel, bool>? filter = null, AssetViewModel? initialAsset = null, DirectoryBaseViewModel? initialLocation = null, string? message = null)
			=> Task.FromResult<AssetViewModel>(null!);

		public void ShowProgressWindow(WorkProgressViewModel workProgress) { }

		/// <summary>Stride saves a game under such a window, which stays open when something could not be written. Here the errors are
		/// shown once the work ends.</summary>
		public void ShowProgressWindow(WorkProgressViewModel workProgress, int minDelay)
		{
			workProgress.WorkFinished += (_, _) => {
				if (workProgress.HasFailed)
					MessageService.ShowError(workProgress.Title + Environment.NewLine + string.Join(Environment.NewLine,
						workProgress.Log.Messages.Where(message => message.IsError()).Take(10)));
			};
		}

		public void ShowNotification(WorkProgressViewModel workProgress) { }

		static string UpgradeEffects =>
			$"The upgrade changes files of the game. It is then one for Stride {StrideEditorHost.StrideVersion}"
			+ (StrideEditorHost.StrideVersion.Contains('-') ? ", which is a preview version." : ".")
			+ " Without it no file changes: the project tree, code, build and run go on working, but scenes and prefabs cannot be opened here.";

		MessageBoxResult Show(string message, MessageBoxButton buttons, MessageBoxImage image)
		{
			if (buttons != MessageBoxButton.OK)
				return (MessageBoxResult)Ask(message, IDialogService.GetButtons(buttons));
			var text = PlainText(message);
			if (image == MessageBoxImage.Error)
				MessageService.ShowError(text);
			else if (image == MessageBoxImage.Warning)
				MessageService.ShowWarning(text);
			else
				MessageService.ShowMessage(text, Caption);
			return MessageBoxResult.OK;
		}

		/// <summary>
		/// Shows a question and returns the result of the chosen button. The message service shows the dialog on the UI thread,
		/// whichever thread asks.
		/// </summary>
		int Ask(string message, IReadOnlyCollection<DialogButtonInfo> buttons, bool acceptsWithEnter = true)
		{
			var list = buttons.ToList();
			if (list.Count == 0)
				return (int)MessageBoxResult.None;
			int cancel = IndexOfNoAnswer(list);
			int accept = acceptsWithEnter ? list.FindIndex(button => button.IsDefault) : -1;
			int answer = MessageService.ShowCustomDialog(Caption, PlainText(message), accept, cancel, list.Select(button => PlainText(button.Content?.ToString() ?? "")).ToArray());
			var chosen = list[answer >= 0 && answer < list.Count ? answer : cancel];
			DeclinedWith = chosen == list[cancel] ? PlainText(chosen.Content?.ToString() ?? "") : null;
			return chosen.Result;
		}

		/// <summary>
		/// The button a closed window counts as: the cancel button; else the one with the result 0, which is what Stride takes for a
		/// question without an answer ("Revert" of a failed upgrade, whose last button is "Keep"); else the last one, "Skip" of the
		/// upgrade question.
		/// </summary>
		internal static int IndexOfNoAnswer(List<DialogButtonInfo> buttons)
		{
			int index = buttons.FindIndex(button => button.IsCancel);
			if (index < 0)
				index = buttons.FindIndex(button => button.Result == 0);
			return index < 0 ? buttons.Count - 1 : index;
		}

		// Stride writes its messages in Markdown; of it, they use only bold.
		static string PlainText(string message) => message.Replace("**", "");
	}
}
