// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// Minimal IEditorDialogService/IDialogService2/IDialogService implementation, needed to
// construct a real Stride EditorViewModel/SessionViewModel outside the discarded GameStudio app
// shell (see doc/technotes/stride-game-studio.md "Real-content integration plan"). No existing
// stub for this interface exists anywhere in the Stride tree - only the full WPF
// EditorDialogService/DialogService chain - so this has to be written from scratch.
//
// Stride's questions and messages are shown with the IDE's own message service. A question that gets
// no answer (its window is closed) takes the answer that changes nothing: before this, every question was
// answered with OK, which upgraded and saved the game of an older Stride version without asking.
// File pickers answer "cancelled"; the asset and template dialogs of Game Studio are not supported.

#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MessageBoxButton = Stride.Core.Presentation.Services.MessageBoxButton;
using MessageBoxImage = Stride.Core.Presentation.Services.MessageBoxImage;
using MessageBoxResult = Stride.Core.Presentation.Services.MessageBoxResult;
using ICSharpCode.Core;
using Stride.Core.Assets.Editor.Services;
using Stride.Core.Assets.Editor.ViewModel;
using Stride.Core.Assets.Editor.ViewModel.Progress;
using Stride.Core.Assets.Templates;
using Stride.Core.IO;
using Stride.Core.Presentation.Commands;
using Stride.Core.Presentation.Services;
using Stride.Core.Presentation.View;
using Stride.Core.Presentation.ViewModels;
using Stride.Core.Presentation.Windows;

namespace ICSharpCode.StrideGameStudio
{
	sealed class AddinDialogService : IEditorDialogService
	{
		public bool HasMainWindow => false;
		public void Exit(int exitCode = 0) { }

		public Task<CheckedMessageBoxResult> CheckedMessageBoxAsync(string message, bool? isChecked, string checkboxMessage, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(BlockingCheckedMessageBox(message, isChecked, checkboxMessage, buttons, image));
		public Task<CheckedMessageBoxResult> CheckedMessageBoxAsync(string message, bool? isChecked, string checkboxMessage, IReadOnlyCollection<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(BlockingCheckedMessageBox(message, isChecked, checkboxMessage, buttons, image));
		public Task<int> CheckedMessageBoxAsync(string message, IReadOnlyCollection<DialogCheckBoxInfo> checkBoxes, IReadOnlyCollection<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
		{
			// The IDE's dialog has no check boxes, so all of them are on and the text lists them. Only the package upgrade has any:
			// a backup, and the same answer for every package. Without the latter Stride asks about one package twice, before it
			// changes the project and before it changes the assets, and a second answer "Skip" would leave a half upgraded game.
			foreach (var box in checkBoxes)
				box.IsChecked = true;
			var text = string.Join(Environment.NewLine + Environment.NewLine, checkBoxes.Select(box => "\u2713 " + box.Content).Prepend(message));
			return Task.FromResult(Ask(text, buttons));
		}
		public Task<MessageBoxResult> MessageBoxAsync(string message, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(BlockingMessageBox(message, buttons, image));
		public Task<int> MessageBoxAsync(string message, IReadOnlyCollection<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
			=> Task.FromResult(Ask(message, buttons));
		public Task<UFile?> OpenFilePickerAsync(UDirectory? initialPath = null, IReadOnlyList<FilePickerFilter>? filters = null) => Task.FromResult<UFile?>(null);
		public Task<IReadOnlyList<UFile>> OpenMultipleFilesPickerAsync(UDirectory? initialPath = null, IReadOnlyList<FilePickerFilter>? filters = null) => Task.FromResult<IReadOnlyList<UFile>>([]);
		public Task<UDirectory?> OpenFolderPickerAsync(UDirectory? initialPath = null) => Task.FromResult<UDirectory?>(null);
		public Task<UFile?> SaveFilePickerAsync(UDirectory? initialPath = null, IReadOnlyList<FilePickerFilter>? filters = null, string? defaultExtension = null, string? defaultFileName = null) => Task.FromResult<UFile?>(null);

		public MessageBoxResult BlockingMessageBox(string message, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
		{
			if (buttons != MessageBoxButton.OK)
				return (MessageBoxResult)Ask(message, ButtonsOf(buttons));
			var text = PlainText(message);
			if (image == MessageBoxImage.Error)
				MessageService.ShowError(text);
			else if (image == MessageBoxImage.Warning)
				MessageService.ShowWarning(text);
			else
				MessageService.ShowMessage(text, Caption);
			return MessageBoxResult.OK;
		}
		public int BlockingMessageBox(string message, IEnumerable<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
			=> Ask(message, buttons.ToList());
		public CheckedMessageBoxResult BlockingCheckedMessageBox(string message, bool? isChecked, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
			=> new(BlockingMessageBox(message, buttons, image), isChecked ?? false);
		public CheckedMessageBoxResult BlockingCheckedMessageBox(string message, bool? isChecked, string checkboxMessage, MessageBoxButton buttons = MessageBoxButton.OK, MessageBoxImage image = MessageBoxImage.None)
			=> new(BlockingMessageBox(message, buttons, image), isChecked ?? false);
		public CheckedMessageBoxResult BlockingCheckedMessageBox(string message, bool? isChecked, string checkboxMessage, IEnumerable<DialogButtonInfo> buttons, MessageBoxImage image = MessageBoxImage.None)
			=> new(Ask(message, buttons.ToList()), isChecked ?? false);

		const string Caption = "Stride";

		/// <summary>The button that declined the last question, or null when the last question was accepted.</summary>
		public string? DeclinedWith { get; set; }

		/// <summary>
		/// Shows a question and returns the result of the chosen button. Closing the window counts as the cancel button, or as the
		/// last button when none is marked: Stride puts the one that does nothing last ("Upgrade", "Skip").
		/// The message service shows the dialog on the UI thread, whichever thread asks.
		/// </summary>
		int Ask(string message, IReadOnlyCollection<DialogButtonInfo> buttons)
		{
			var list = buttons.ToList();
			if (list.Count == 0)
				return (int)MessageBoxResult.None;
			int cancel = list.FindIndex(button => button.IsCancel);
			if (cancel < 0)
				cancel = list.Count - 1;
			int accept = list.FindIndex(button => button.IsDefault);
			int answer = MessageService.ShowCustomDialog(Caption, PlainText(message), accept, cancel, list.Select(button => button.Content?.ToString() ?? "").ToArray());
			var chosen = list[answer >= 0 && answer < list.Count ? answer : cancel];
			DeclinedWith = chosen == list[cancel] ? chosen.Content?.ToString() : null;
			return chosen.Result;
		}

		static IReadOnlyCollection<DialogButtonInfo> ButtonsOf(MessageBoxButton buttons)
		{
			DialogButtonInfo Button(string content, MessageBoxResult result, bool isDefault = false, bool isCancel = false)
				=> new() { Content = content, Result = (int)result, IsDefault = isDefault, IsCancel = isCancel };
			return buttons switch {
				MessageBoxButton.OKCancel => [Button("OK", MessageBoxResult.OK, isDefault: true), Button("Cancel", MessageBoxResult.Cancel, isCancel: true)],
				MessageBoxButton.YesNo => [Button("Yes", MessageBoxResult.Yes, isDefault: true), Button("No", MessageBoxResult.No, isCancel: true)],
				MessageBoxButton.YesNoCancel => [Button("Yes", MessageBoxResult.Yes, isDefault: true), Button("No", MessageBoxResult.No), Button("Cancel", MessageBoxResult.Cancel, isCancel: true)],
				_ => [Button("OK", MessageBoxResult.OK, isDefault: true, isCancel: true)],
			};
		}

		// Stride writes its messages in Markdown; of it, they use only bold.
		static string PlainText(string message) => message.Replace("**", "");

		public Task CloseMainWindow(Action onClosed) { onClosed(); return Task.CompletedTask; }

		public void ShowNotificationWindow(string title, string message, ICommandBase command, object commandParameter) { }
		public void CloseAllNotificationWindows() { }
		public void AddDelayedNotification(Stride.Core.Settings.SettingsKey<bool> confirmationSettingsKey, string message, string yesCaption, string noCaption, Action? yesAction = null, Action? noAction = null, Stride.Core.Settings.SettingsKey<bool>? yesNoSettingsKey = null) { }
		public void ShowDelayedNotifications() { }
		public void ShowSettingsWindow(IViewModelServiceProvider serviceProvider) { }
		public void ShowProgressWindow(WorkProgressViewModel workProgress, int minDelay) { }
		public void ClearKeyboardFocus() { }
		public void RegisterDefaultTemplateProviders() { }
		public void RegisterDefaultTemplateProvider(ITemplateProvider provider) { }
		public void RegisterAdditionalTemplateProvider(ITemplateProvider provider) { }
		public void UnregisterAdditionalTemplateProviders() { }

		public INewProjectDialog CreateNewProjectDialog(SessionViewModel session) => throw new NotSupportedException();
		public IItemTemplateDialog CreateAddAssetDialog(SessionViewModel session, DirectoryBaseViewModel directory) => throw new NotSupportedException();
		public IItemTemplateDialog CreateAssetTemplatesDialog(SessionViewModel session, DirectoryBaseViewModel directory, IEnumerable<TemplateAssetDescription> templates) => throw new NotSupportedException();
		public IItemTemplateDialog CreateAssetTemplatesDialog(SessionViewModel session, DirectoryBaseViewModel directory, int fileCount, IEnumerable<KeyValuePair<TemplateAssetDescription, int>> templates) => throw new NotSupportedException();
		public IAssetPickerDialog CreateAssetPickerDialog(SessionViewModel session) => throw new NotSupportedException();
		public IPackagePickerDialog CreatePackagePickerDialog(SessionViewModel session) => throw new NotSupportedException();
		public IFixReferencesDialog CreateFixAssetReferencesDialog(IViewModelServiceProvider serviceProvider, IReadOnlyCollection<AssetViewModel> assets, Stride.Core.Assets.Analysis.IAssetDependencyManager dependencyManager) => throw new NotSupportedException();
	}
}
