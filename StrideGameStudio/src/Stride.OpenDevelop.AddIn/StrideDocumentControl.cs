// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;

using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>
	/// The content of a Stride document editor. Stride's session reads the asset from disk itself and the editors do not save
	/// yet, so saving writes back what was loaded.
	/// </summary>
	public abstract class StrideDocumentControl : Grid, IDocumentStreamControl
	{
		byte[] content = Array.Empty<byte>();

		/// <summary>Shows the asset at <paramref name="path"/>; starts the work and returns.</summary>
		protected abstract void Load(string path);

		/// <summary>A text the user can select and copy, so that an error can go into a bug report.</summary>
		protected static TextBox CreateMessageBox() => new() {
			Margin = new Thickness(12),
			TextWrapping = System.Windows.TextWrapping.Wrap,
			IsReadOnly = true,
			IsReadOnlyCaretVisible = true,
			BorderThickness = new Thickness(0),
			Background = System.Windows.Media.Brushes.Transparent,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			IsInactiveSelectionHighlightEnabled = true
		};

		/// <summary>Shows why there is no asset, and for a game that was not opened on the user's word a button that asks again.</summary>
		protected void ShowProblem(string path, Exception exception, Action openAgain)
		{
			bool declined = exception is StrideGameDeclinedException;
			if (declined)
				LoggingService.Info($"[StrideGameStudio] '{path}' is not shown: {exception.Message}");
			else
				LoggingService.Error($"[StrideGameStudio] '{path}' could not be opened: {exception}");
			var text = CreateMessageBox();
			text.Text = declined ? exception.Message : $"'{path}' could not be opened:{Environment.NewLine}{exception}";
			Children.Clear();
			if (!declined) {
				Children.Add(text);
				return;
			}
			var button = new Button { Content = "Ask Again...", Margin = new Thickness(12, 0, 12, 12), Padding = new Thickness(12, 4, 12, 4), HorizontalAlignment = HorizontalAlignment.Left };
			button.Click += (_, _) => openAgain();
			Children.Add(new StackPanel { Children = { text, button } });
		}

		void IDocumentStreamControl.Load(string fileName, Stream stream)
		{
			var copy = new MemoryStream();
			stream.CopyTo(copy);
			content = copy.ToArray();
			Load(fileName);
		}

		void IDocumentStreamControl.Save(string fileName, Stream stream) => stream.Write(content, 0, content.Length);

		event EventHandler IDocumentStreamControl.Changed { add { } remove { } }

		/// <summary>
		/// Creates an editor's content. StrideEditorHost's static constructor (the assembly resolver) has to run before any Stride
		/// type is resolved, and a bare typeof does not run it. It is not in the editors' own static constructors because the build
		/// creates those classes too, to read their configuration.
		/// </summary>
		internal static Task<RemoteUserControl> CreateAsync<T>(CancellationToken cancellationToken) where T : StrideDocumentControl, new()
			=> WpfControlWrapper.CreateAsync(() => {
				RuntimeHelpers.RunClassConstructor(typeof(StrideEditorHost).TypeHandle);
				return new T();
			}, cancellationToken);
	}
}
