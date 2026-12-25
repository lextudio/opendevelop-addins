// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Stride.Assets.Editor.ViewModels;
using Stride.Assets.Presentation.ViewModels;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>
	/// Shows the game of a scene or prefab editor. Stride's editor makes the control (its viewport service, see
	/// StrideEditorHost) and runs the game on a thread of its own.
	/// </summary>
	sealed class StrideGameView : Grid, IDisposable
	{
		/// <summary>The view opened last, for the diagnostic actions.</summary>
		public static StrideGameView Current { get; private set; }

		readonly EntityHierarchyEditorViewModel editor;
		bool destroyed;

		public StrideGameView(EntityHierarchyEditorViewModel editor)
		{
			this.editor = editor;
			Current = this;
			// A document in a background tab is not in the visual tree: its game then draws nothing
			IsVisibleChanged += (_, _) => ShowOrHideGame();
		}

		public async Task StartAsync()
		{
			editor.GameHost.PropertyChanged += (_, e) => {
				if (e.PropertyName == nameof(editor.GameHost.GameView))
					ShowGameView();
			};
			if (!await editor.Initialize())
				throw destroyed ? new OperationCanceledException() : new InvalidOperationException("Stride's editor could not start. The log has the reason.");
			ShowOrHideGame();
		}

		void ShowOrHideGame()
		{
			if (destroyed)
				return;
			if (IsVisible)
				editor.GameHost.ShowGame();
			else
				editor.GameHost.HideGame();
		}

		/// <summary>Ends the game when the document is closed.</summary>
		public void Dispose()
		{
			if (Current == this)
				Current = null;
			Children.Clear();
			if (destroyed)
				return;
			destroyed = true;
			editor.Destroy();
		}

		/// <summary>Clicks a point of the view (fractions of its size) as the mouse does, for tests.</summary>
		public bool Click(double x, double y)
		{
			if (Surface is not { } surface)
				return false;
			surface.Input.Move(new Point(x * surface.ActualWidth, y * surface.ActualHeight));
			surface.Input.Press(Stride.Input.MouseButton.Left);
			surface.Input.Release(Stride.Input.MouseButton.Left);
			return true;
		}

		void ShowGameView()
		{
			Children.Clear();
			if (editor.GameHost.GameView is UIElement view)
				Children.Add(view);
		}

		GameSurface Surface => editor.GameHost.GameView as GameSurface;

		/// <summary>The state of the view, for tests.</summary>
		public Dictionary<string, object> Describe() => new() {
			["running"] = editor.GameHost.SceneInitialized && editor.GameHost.LastException == null,
			["asset"] = editor.Asset.Url,
			["frames"] = Surface?.ShownFrames ?? 0,
			["width"] = Surface?.PixelSize.Width ?? 0,
			["height"] = Surface?.PixelSize.Height ?? 0,
			["colors"] = Surface?.CountColors() ?? 0,
			["selected"] = editor.SelectedItems.OfType<EntityViewModel>().Select(entity => entity.Name).ToArray(),
			["error"] = editor.GameHost.LastException?.Message,
		};
	}
}
