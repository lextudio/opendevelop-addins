// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The scene inside a WPF control. Stride's game renders without a window; each frame is copied from the graphics card and drawn
// by the control, so menus and tool windows can lie over it and the document can be docked anywhere. The readback, the pacing and
// the input follow Stride's own Avalonia viewport (sources/editor/Stride.Editor.Avalonia/Engine, .NET Foundation and Contributors,
// MIT).

#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

using Stride.Core.Diagnostics;
using Stride.Core.Mathematics;
using Stride.Editor.EditorGame.Game;
using Stride.Editor.Engine;
using Stride.Games;
using Stride.Graphics;
using Stride.Input;

using MouseButton = Stride.Input.MouseButton;
using Point = System.Windows.Point;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>Gives each game of a session its viewport.</summary>
	sealed class WpfGameViewportService : IEditorGameViewportService
	{
		public IEditorGameViewport CreateViewport(Logger logger) => new WpfGameViewport();
	}

	/// <summary>The game's side: it runs on the thread of the game, except where noted.</summary>
	sealed class WpfGameViewport : IEditorGameViewport
	{
		const int StagingCount = 3;
		static readonly TimeSpan frameInterval = TimeSpan.FromSeconds(1.0 / 60);
		// Long enough for a busy UI thread, short enough for a game that is told to exit
		static readonly TimeSpan longestWaitForView = TimeSpan.FromMilliseconds(200);

		readonly GameSurface surface = new();
		readonly Texture?[] stagings = new Texture?[StagingCount];
		readonly Queue<Texture> inFlight = new();
		readonly Stopwatch sinceLastFrame = Stopwatch.StartNew();
		int nextStaging;
		MouseSimulated? mouse;
		KeyboardSimulated? keyboard;

		public object View => surface;

		public Vector2? PointerPosition => surface.ToFraction(surface.LastPointerPosition);

		public Vector2? LastRightClickPosition => surface.ToFraction(surface.LastRightClickPosition);

		public GameContext Attach(EmbeddedGame game)
		{
			game.Host = this;
			// Stride draws an unfocused game 15 times a second, and a game without a window never has the focus
			game.TreatNotFocusedLikeMinimized = false;
			return new GameContextHeadless(64, 64) { InitializeDatabase = false };
		}

		public void Initialize(EmbeddedGame game)
		{
			// A game without a window counts as hidden, and a hidden one is drawn 15 times a second
			game.Window.Visible = true;
			var source = new InputSourceSimulated();
			game.Input.Sources.Add(source);
			mouse = source.AddMouse();
			keyboard = source.AddKeyboard();
		}

		public void WaitForNextFrame(EmbeddedGame game)
		{
			// No frame is made that the view has no time to show
			if (game is not EditorServiceGame { IsEditorHidden: true })
				surface.WaitUntilShown(longestWaitForView);
			var rest = frameInterval - sinceLastFrame.Elapsed;
			if (rest > TimeSpan.Zero)
				Thread.Sleep(rest);
			sinceLastFrame.Restart();
		}

		public void BeginDraw(EmbeddedGame game)
		{
			if (mouse != null && keyboard != null)
				surface.Input.Apply(mouse, keyboard);
			if (game is EditorServiceGame { IsEditorHidden: true })
				return;
			var (width, height) = surface.PixelSize;
			var graphics = game.GraphicsDeviceManager;
			if (width <= 0 || height <= 0 || (graphics.PreferredBackBufferWidth == width && graphics.PreferredBackBufferHeight == height))
				return;
			graphics.PreferredBackBufferWidth = width;
			graphics.PreferredBackBufferHeight = height;
			graphics.ApplyChanges();
		}

		public void EndDraw(EmbeddedGame game, bool present)
		{
			if (!present || game.GraphicsDevice?.Presenter?.BackBuffer is not { } backBuffer)
				return;
			var commandList = game.GraphicsContext.CommandList;
			ShowCompletedFrame(commandList);

			// All three still wait for the graphics card: leave this frame out rather than wait
			if (inFlight.Count >= StagingCount)
				return;
			ref var staging = ref stagings[nextStaging];
			nextStaging = (nextStaging + 1) % StagingCount;
			if (staging == null || staging.Width != backBuffer.Width || staging.Height != backBuffer.Height || staging.Format != backBuffer.Format) {
				staging?.Dispose();
				staging = backBuffer.ToStaging();
			}
			commandList.Copy(backBuffer, staging);
			inFlight.Enqueue(staging);
		}

		public void AfterEndDraw(EmbeddedGame game, bool present) { }

		void ShowCompletedFrame(CommandList commandList)
		{
			Texture? completed = null;
			while (inFlight.TryPeek(out var staging)) {
				var mapped = commandList.MapSubResource(staging, 0, MapMode.Read, doNotWait: true);
				if (mapped.DataBox.IsEmpty)
					break;
				commandList.UnmapSubResource(mapped);
				completed = inFlight.Dequeue();
			}
			if (completed == null)
				return;
			var pixels = surface.TakeBuffer(completed.Width * completed.Height * 4);
			completed.GetData<byte>(commandList, completed, pixels.AsSpan());
			switch (completed.Format.ToNonSRgb()) {
				case Stride.Graphics.PixelFormat.B8G8R8A8_UNorm:
				case Stride.Graphics.PixelFormat.B8G8R8X8_UNorm:
					break;
				case Stride.Graphics.PixelFormat.R8G8B8A8_UNorm:
					SwapRedAndBlue(pixels);
					break;
				default:
					throw new NotSupportedException($"The scene is drawn in the format {completed.Format}, which the view cannot show.");
			}
			surface.Publish(pixels, completed.Width, completed.Height);
		}

		static void SwapRedAndBlue(byte[] pixels)
		{
			var order = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
			var blocks = MemoryMarshal.Cast<byte, Vector128<byte>>(pixels.AsSpan());
			for (int i = 0; i < blocks.Length; i++)
				blocks[i] = Vector128.Shuffle(blocks[i], order);
			for (int i = blocks.Length * Vector128<byte>.Count; i < pixels.Length; i += 4)
				(pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
		}

		public void ReleaseView() => surface.Release();

		public void Dispose()
		{
			foreach (var staging in stagings)
				staging?.Dispose();
			Array.Clear(stagings);
			inFlight.Clear();
		}
	}

	/// <summary>The control: it draws the frame published last and collects the input. On the UI thread, except where noted.</summary>
	sealed class GameSurface : FrameworkElement
	{
		readonly object frameLock = new();
		byte[]? pending, spare;
		int pendingWidth, pendingHeight;
		bool released;
		WriteableBitmap? bitmap;
		long pixelSize;

		public GameSurface()
		{
			Focusable = true;
			ClipToBounds = true;
			// The arrow keys move the camera, not the focus
			KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.None);
			Input = new GameInputQueue(this);
			PreviewDragOver += (_, e) => LastPointerPosition = e.GetPosition(this);
			PreviewDrop += (_, e) => LastPointerPosition = e.GetPosition(this);
			Loaded += (_, _) => UpdatePixelSize();
		}

		public GameInputQueue Input { get; }

		public Point? LastPointerPosition { get; set; }

		public Point? LastRightClickPosition { get; set; }

		/// <summary>Frames drawn so far, for tests.</summary>
		public int ShownFrames { get; private set; }

		/// <summary>The size of the control in pixels of the screen. Any thread.</summary>
		public (int Width, int Height) PixelSize {
			get {
				long size = Interlocked.Read(ref pixelSize);
				return ((int)(size >> 32), (int)size);
			}
		}

		public Vector2? ToFraction(Point? position)
			=> position is { } point && ActualWidth > 0 && ActualHeight > 0
				? new Vector2((float)(point.X / ActualWidth), (float)(point.Y / ActualHeight))
				: null;

		/// <summary>A buffer for the next frame. Thread of the game.</summary>
		public byte[] TakeBuffer(int size)
		{
			lock (frameLock) {
				var buffer = spare;
				spare = null;
				return buffer?.Length == size ? buffer : new byte[size];
			}
		}

		/// <summary>Hands over a frame, which the control shows at its next chance. Thread of the game.</summary>
		public void Publish(byte[] pixels, int width, int height)
		{
			lock (frameLock) {
				if (released)
					return;
				bool requested = pending != null;
				if (requested)
					spare = pending;
				(pending, pendingWidth, pendingHeight) = (pixels, width, height);
				if (requested)
					return;
			}
			Dispatcher.BeginInvoke(DispatcherPriority.Render, ShowPending);
		}

		/// <summary>Waits until the frame published last is taken. Thread of the game.</summary>
		public void WaitUntilShown(TimeSpan longest)
		{
			lock (frameLock) {
				if (pending != null && !released)
					Monitor.Wait(frameLock, longest);
			}
		}

		/// <summary>How many different colours a coarse grid over the frame shown has, for tests: an empty view has one.</summary>
		public int CountColors()
		{
			if (bitmap == null)
				return 0;
			var pixels = new int[bitmap.PixelWidth * bitmap.PixelHeight];
			bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
			var colors = new HashSet<int>();
			for (int i = 0; i < pixels.Length; i += 97)
				colors.Add(pixels[i] & 0xFFFFFF);
			return colors.Count;
		}

		void ShowPending()
		{
			lock (frameLock) {
				if (pending == null || released)
					return;
				if (bitmap == null || bitmap.PixelWidth != pendingWidth || bitmap.PixelHeight != pendingHeight) {
					// The scene is opaque, whatever its shaders leave in the alpha channel
					bitmap = new WriteableBitmap(pendingWidth, pendingHeight, 96, 96, PixelFormats.Bgr32, null);
					InvalidateVisual();
				}
				bitmap.WritePixels(new Int32Rect(0, 0, pendingWidth, pendingHeight), pending, pendingWidth * 4, 0);
				spare = pending;
				pending = null;
				ShownFrames++;
				Monitor.PulseAll(frameLock);
			}
		}

		/// <summary>The game ends: lets go of the frames, and of the game's thread if it waits.</summary>
		public void Release()
		{
			lock (frameLock) {
				released = true;
				pending = spare = null;
				bitmap = null;
				Monitor.PulseAll(frameLock);
			}
			InvalidateVisual();
		}

		protected override void OnRender(DrawingContext drawingContext)
		{
			var bounds = new Rect(RenderSize);
			// Also what makes the whole control receive the mouse before the first frame
			drawingContext.DrawRectangle(Brushes.Black, null, bounds);
			if (bitmap != null)
				drawingContext.DrawImage(bitmap, bounds);
		}

		protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
		{
			base.OnRenderSizeChanged(sizeInfo);
			UpdatePixelSize();
		}

		protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
		{
			base.OnDpiChanged(oldDpi, newDpi);
			UpdatePixelSize();
		}

		void UpdatePixelSize()
		{
			var dpi = VisualTreeHelper.GetDpi(this);
			long width = (long)Math.Round(ActualWidth * dpi.DpiScaleX), height = (long)Math.Round(ActualHeight * dpi.DpiScaleY);
			if (width > 0 && height > 0)
				Interlocked.Exchange(ref pixelSize, width << 32 | height);
		}
	}

	/// <summary>
	/// Brings keyboard and mouse of the control to the game, which takes them at the beginning of a frame. Events are not marked
	/// handled, so the shortcuts of the IDE keep working.
	/// </summary>
	sealed class GameInputQueue
	{
		sealed record Entry(Action<MouseSimulated, KeyboardSimulated> Apply)
		{
			public MouseButton? Pressed { get; init; }
			public MouseButton? Released { get; init; }
		}

		readonly ConcurrentQueue<Entry> queue = new();
		readonly HashSet<MouseButton> pressedInFrame = [];
		readonly HashSet<MouseButton> downButtons = [];
		readonly HashSet<Keys> downKeys = [];
		readonly HashSet<Keys> modifiersFromMouse = [];
		readonly GameSurface surface;
		Entry? held;
		Vector2? lastPosition;

		public GameInputQueue(GameSurface surface)
		{
			this.surface = surface;
			surface.MouseMove += (_, e) => {
				SyncModifiers();
				Move(e.GetPosition(surface));
			};
			surface.MouseDown += (_, e) => {
				surface.Focus();
				surface.CaptureMouse();
				SyncModifiers();
				Move(e.GetPosition(surface));
				Press(ToStride(e.ChangedButton));
			};
			surface.MouseUp += (_, e) => {
				Move(e.GetPosition(surface));
				Release(ToStride(e.ChangedButton));
				if (downButtons.Count == 0)
					surface.ReleaseMouseCapture();
			};
			surface.LostMouseCapture += (_, _) => ReleaseButtons();
			surface.MouseWheel += (_, e) => {
				float delta = e.Delta / (float)Mouse.MouseWheelDeltaForOneLine;
				queue.Enqueue(new Entry((mouse, _) => mouse.SimulateMouseWheel(delta)));
			};
			surface.KeyDown += (_, e) => {
				if (e.IsRepeat)
					return;
				var key = ToStride(e);
				if (downKeys.Add(key))
					queue.Enqueue(new Entry((_, keyboard) => keyboard.SimulateDown(key)));
				else
					modifiersFromMouse.Remove(key);
			};
			surface.KeyUp += (_, e) => {
				var key = ToStride(e);
				modifiersFromMouse.Remove(key);
				if (downKeys.Remove(key))
					queue.Enqueue(new Entry((_, keyboard) => keyboard.SimulateUp(key)));
			};
			// The control hears of no release once another one has the focus
			surface.LostKeyboardFocus += (_, _) => {
				foreach (var key in downKeys)
					queue.Enqueue(new Entry((_, keyboard) => keyboard.SimulateUp(key)));
				downKeys.Clear();
				modifiersFromMouse.Clear();
				ReleaseButtons();
			};
		}

		public void Move(Point position)
		{
			surface.LastPointerPosition = position;
			if (surface.ToFraction(position) is { } fraction)
				queue.Enqueue(new Entry((mouse, _) => MoveTo(mouse, fraction)));
		}

		public void Press(MouseButton button)
		{
			if (button == MouseButton.Right)
				surface.LastRightClickPosition = surface.LastPointerPosition;
			downButtons.Add(button);
			queue.Enqueue(new Entry((mouse, _) => mouse.SimulateMouseDown(button)) { Pressed = button });
		}

		public void Release(MouseButton button)
		{
			if (downButtons.Remove(button))
				queue.Enqueue(ReleaseEntry(button));
		}

		/// <summary>Gives the game what came since its last frame. Thread of the game.</summary>
		public void Apply(MouseSimulated mouse, KeyboardSimulated keyboard)
		{
			pressedInFrame.Clear();
			while (true) {
				var next = held;
				held = null;
				if (next == null && !queue.TryDequeue(out next))
					return;
				// A click shorter than a frame: the game has to see the button down for one frame
				if (next.Released is { } released && pressedInFrame.Contains(released)) {
					held = next;
					return;
				}
				next.Apply(mouse, keyboard);
				if (next.Pressed is { } pressed)
					pressedInFrame.Add(pressed);
			}
		}

		// A modifier pressed while another control had the focus comes with the mouse only
		void SyncModifiers()
		{
			var modifiers = Keyboard.Modifiers;
			SyncModifier(modifiers.HasFlag(ModifierKeys.Control), Keys.LeftCtrl, Keys.RightCtrl);
			SyncModifier(modifiers.HasFlag(ModifierKeys.Shift), Keys.LeftShift, Keys.RightShift);
			SyncModifier(modifiers.HasFlag(ModifierKeys.Alt), Keys.LeftAlt, Keys.RightAlt);
		}

		void SyncModifier(bool isDown, Keys left, Keys right)
		{
			if (isDown && !downKeys.Contains(left) && !downKeys.Contains(right)) {
				downKeys.Add(left);
				modifiersFromMouse.Add(left);
				queue.Enqueue(new Entry((_, keyboard) => keyboard.SimulateDown(left)));
			} else if (!isDown && modifiersFromMouse.Remove(left)) {
				downKeys.Remove(left);
				queue.Enqueue(new Entry((_, keyboard) => keyboard.SimulateUp(left)));
			}
		}

		void ReleaseButtons()
		{
			foreach (var button in downButtons)
				queue.Enqueue(ReleaseEntry(button));
			downButtons.Clear();
		}

		void MoveTo(MouseSimulated mouse, Vector2 position)
		{
			// The camera locks the mouse while a button is down and measures each move from where it locked it
			mouse.SetPosition(mouse.IsPositionLocked && lastPosition is { } last ? mouse.Position + (position - last) : position);
			lastPosition = position;
		}

		static Entry ReleaseEntry(MouseButton button) => new((mouse, _) => mouse.SimulateMouseUp(button)) { Released = button };

		static MouseButton ToStride(System.Windows.Input.MouseButton button) => button switch {
			System.Windows.Input.MouseButton.Right => MouseButton.Right,
			System.Windows.Input.MouseButton.Middle => MouseButton.Middle,
			System.Windows.Input.MouseButton.XButton1 => MouseButton.Extended1,
			System.Windows.Input.MouseButton.XButton2 => MouseButton.Extended2,
			_ => MouseButton.Left,
		};

		// Stride numbers its keys as WPF does
		static Keys ToStride(KeyEventArgs e) => (Keys)(int)(e.Key switch {
			Key.System => e.SystemKey,
			Key.ImeProcessed => e.ImeProcessedKey,
			_ => e.Key,
		});
	}
}
