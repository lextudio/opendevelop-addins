// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// What a Stride session asks of the program that hosts it. Since Stride 4.5 its session, plugins and scene editor belong to no
// UI toolkit (Stride.Assets.Editor), so the add-in hosts them itself and needs neither of the two Game Studio programs.

#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

using Stride.Assets.Editor;
using Stride.Core.Assets.Editor.Components.Status;
using Stride.Core.Assets.Editor.Editors;
using Stride.Core.Assets.Editor.Services;
using Stride.Core.Assets.Editor.ViewModels;
using Stride.Core.Assets.Presentation.ViewModels;
using Stride.Core.IO;
using Stride.Core.Presentation.Services;
using Stride.Core.Presentation.ViewModels;
using Stride.Core.Presentation.Views;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>The main window of the editor, as a session sees it.</summary>
	sealed class StrideMainViewModel : IMainViewModel
	{
		public StrideMainViewModel(IViewModelServiceProvider services) => Status = new StatusViewModel(services);

		public StatusViewModel Status { get; }

		/// <summary>No toolkit of Stride's: a session then loads no editor package with views, which the add-in could not show.</summary>
		public string EditorToolkitName => "OpenDevelop";

		public IEnumerable<string> TextAssetTypes => [];

		public void AddRecentFile(UFile filePath) { }
	}

	/// <summary>Stride's editor plugins without views: the add-in shows the scene itself and has no property grid of Stride's.</summary>
	sealed class StridePluginHost : SceneEditorPluginHost
	{
		public StridePluginHost(IDispatcherService dispatcher) : base(dispatcher: dispatcher) { }

		protected override Type AssetEditorViewType => typeof(IAssetEditorView);

		protected override bool AddTemplateProvider(ISessionViewModel session, ITemplateProvider provider) => false;

		protected override void RemoveTemplateProvider(ISessionViewModel session, ITemplateProvider provider) { }
	}

	/// <summary>The UI thread of the IDE, for a session.</summary>
	sealed class WpfDispatcherService : IDispatcherService
	{
		readonly Dispatcher dispatcher;

		public WpfDispatcherService(Dispatcher dispatcher) => this.dispatcher = dispatcher;

		public void Invoke(Action callback)
		{
			if (CheckAccess())
				callback();
			else
				dispatcher.Invoke(callback);
		}

		public TResult Invoke<TResult>(Func<TResult> callback) => CheckAccess() ? callback() : dispatcher.Invoke(callback);

		public Task InvokeAsync(Action callback, CancellationToken token = default)
			=> dispatcher.InvokeAsync(callback, DispatcherPriority.Normal, token).Task;

		public Task LowPriorityInvokeAsync(Action callback, CancellationToken token = default)
			=> dispatcher.InvokeAsync(callback, DispatcherPriority.ApplicationIdle, token).Task;

		public Task<TResult> InvokeAsync<TResult>(Func<TResult> callback, CancellationToken token = default)
			=> dispatcher.InvokeAsync(callback, DispatcherPriority.Normal, token).Task;

		public Task InvokeTask(Func<Task> task, CancellationToken token = default)
			=> dispatcher.InvokeAsync(task, DispatcherPriority.Normal, token).Task.Unwrap();

		public Task<TResult> InvokeTask<TResult>(Func<Task<TResult>> task, CancellationToken token = default)
			=> dispatcher.InvokeAsync(task, DispatcherPriority.Normal, token).Task.Unwrap();

		public bool CheckAccess() => dispatcher.CheckAccess();

		public void EnsureAccess(bool inDispatcherThread = true)
		{
			if (inDispatcherThread != CheckAccess())
				throw new InvalidOperationException(inDispatcherThread
					? "This code must run on the UI thread."
					: "This code must not run on the UI thread.");
		}
	}

	/// <summary>The clipboard, for copying and pasting parts of a scene.</summary>
	sealed class WpfClipboardService : IClipboardService
	{
		public Task<string?> GetTextAsync() => Task.FromResult<string?>(System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null);

		public Task SetTextAsync(string? text)
		{
			System.Windows.Clipboard.SetText(text ?? "");
			return Task.CompletedTask;
		}

		public Task ClearAsync()
		{
			System.Windows.Clipboard.Clear();
			return Task.CompletedTask;
		}
	}
}
