using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ICSharpCode.AvalonEdit;
using ICSharpCode.Core.Presentation;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;

namespace OpenDevelop.VersoNotebook
{
	/// <summary>
	/// The notebook view, laid out like Visual Studio's notebook editor: an icon toolbar, the cells (an execution gutter,
	/// the source in AvalonEdit with a cell toolbar shown on hover or selection, the outputs below) and a variables pane.
	/// Everything a cell does goes through <see cref="IVersoNotebookSession"/>.
	/// </summary>
	public sealed class NotebookPanel : UserControl
	{
		readonly StackPanel cellsPanel = new() { Margin = new Thickness(4, 8, 12, 24) };
		readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 2, 8, 2), Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis };
		readonly TextBlock kernel = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 4, 0) };
		readonly ListView variables = new() { BorderThickness = new Thickness(0) };
		readonly Border variablesPane;
		readonly ToggleButton variablesToggle;
		readonly List<CellView> cells = new();
		readonly DispatcherTimer syncTimer;
		NotebookDocumentModel model;
		IVersoNotebookSession session;
		string shownText;
		string openedFile;
		string defaultKernel = "csharp";
		bool saveQueued;
		bool running;
		bool closed;
		// One command at a time, as the host works too: a queued command then sees the cells as the one before left them.
		readonly SemaphoreSlim commandGate = new(1, 1);
		// The cells in the order of the document's text, which a command changes only when the notebook is serialized again.
		List<CellView> serialized = new();
		CellView selected;

		public NotebookPanel()
		{
			syncTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, async (_, _) => await SessionAsync(FlushAsync), Dispatcher) { IsEnabled = false };

			var toolBar = new ToolBar();
			toolBar.Items.Add(ToolButton("RunAll", "Run All", "Run all cells", async () => await RunAllAsync()));
			toolBar.Items.Add(ToolButton("Stop", null, "Interrupt (stop the running cell)", async () => await CancelAsync()));
			toolBar.Items.Add(ToolButton("Restart", null, "Restart the kernel", async () => await SessionAsync(async () => {
				await session.RestartKernelAsync(CancellationToken.None);
				foreach (var cell in cells)
					cell.ShowCount(null);
				await RefreshVariablesAsync();
				status.Text = "Kernel restarted";
			})));
			toolBar.Items.Add(new Separator());
			toolBar.Items.Add(ToolButton("ClearWindowContent", null, "Clear all outputs", async () => await SessionAsync(async () => {
				await session.ClearOutputsAsync(CancellationToken.None);
				foreach (var cell in cells.Where(c => c.IsCode))
					cell.ShowOutputs(Array.Empty<CellOutput>());
				saveQueued = true;
				await FlushAsync();
			})));
			toolBar.Items.Add(new Separator());
			toolBar.Items.Add(ToolButton("Add", null, "Add a code cell below the selected one", async () => await AddCellAsync("code")));
			toolBar.Items.Add(ToolButton("MarkdownFile", null, "Add a Markdown cell below the selected one", async () => await AddCellAsync("markdown")));
			toolBar.Items.Add(new Separator());
			toolBar.Items.Add(new Image { Source = Icon("Code"), Width = 16, Height = 16, Margin = new Thickness(2, 0, 0, 0), ToolTip = "Default kernel" });
			toolBar.Items.Add(kernel);
			// Outside the ToolBar, which would move it to the overflow menu first when the document is narrow.
			variablesToggle = new ToggleButton { Content = IconContent("LocalsWindow", "Variables"), ToolTip = "Show the variables of the kernels", IsChecked = false, Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Center };
			variablesToggle.SetResourceReference(StyleProperty, ToolBar.ToggleButtonStyleKey);
			variablesToggle.Checked += (_, _) => variablesPane.Visibility = Visibility.Visible;
			variablesToggle.Unchecked += (_, _) => variablesPane.Visibility = Visibility.Collapsed;
			var tray = new ToolBarTray { IsLocked = true, Background = Brushes.Transparent };
			tray.ToolBars.Add(toolBar);
			var commandRow = new DockPanel();
			commandRow.SetBinding(Panel.BackgroundProperty, new Binding(nameof(Background)) { Source = toolBar });
			DockPanel.SetDock(variablesToggle, Dock.Right);
			commandRow.Children.Add(variablesToggle);
			commandRow.Children.Add(tray);
			var statusRow = new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = SubtleBrush, Child = status };

			var grid = new GridView();
			grid.Columns.Add(new GridViewColumn { Header = "Name", Width = 90, DisplayMemberBinding = new Binding(nameof(VariableEntry.Name)) });
			grid.Columns.Add(new GridViewColumn { Header = "Type", Width = 90, DisplayMemberBinding = new Binding(nameof(VariableEntry.TypeName)) });
			grid.Columns.Add(new GridViewColumn { Header = "Value", Width = 108, DisplayMemberBinding = new Binding(nameof(VariableEntry.ValuePreview)) });
			variables.View = grid;
			var variablesHeader = new DockPanel { Margin = new Thickness(6, 4, 6, 4) };
			variablesHeader.Children.Add(new Image { Source = Icon("LocalsWindow"), Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0) });
			variablesHeader.Children.Add(new TextBlock { Text = "Variables", VerticalAlignment = VerticalAlignment.Center });
			var variablesDock = new DockPanel();
			DockPanel.SetDock(variablesHeader, Dock.Top);
			variablesDock.Children.Add(variablesHeader);
			variablesDock.Children.Add(variables);
			variablesPane = new Border { Width = 300, Visibility = Visibility.Collapsed, BorderThickness = new Thickness(1, 0, 0, 0), BorderBrush = SubtleBrush, Child = variablesDock };

			var root = new DockPanel();
			DockPanel.SetDock(commandRow, Dock.Top);
			root.Children.Add(commandRow);
			DockPanel.SetDock(statusRow, Dock.Bottom);
			root.Children.Add(statusRow);
			DockPanel.SetDock(variablesPane, Dock.Right);
			root.Children.Add(variablesPane);
			root.Children.Add(new ScrollViewer { Content = cellsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
			Content = root;

			DataContextChanged += (_, e) => {
				if (model != null) {
					model.PropertyChanged -= OnModelChanged;
					model.Closed -= OnClosed;
				}
				model = e.NewValue as NotebookDocumentModel;
				if (model != null) {
					model.PropertyChanged += OnModelChanged;
					model.Closed += OnClosed;
					_ = LoadAsync();
				}
			};
		}

		internal static readonly Brush SubtleBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80)));

		static Brush Freeze(Brush brush)
		{
			brush.Freeze();
			return brush;
		}

		/// <summary>An IDE icon by its VS Image Library name (Icons.16x16.&lt;name&gt;), themed like the rest of the IDE.</summary>
		internal static ImageSource Icon(string name)
		{
			try {
				return PresentationResourceService.GetImageSource("Icons.16x16." + name);
			} catch (Exception ex) when (ex is ArgumentException or IOException) {
				return null;
			}
		}

		internal static object IconContent(string icon, string text)
		{
			var image = new Image { Source = Icon(icon), Width = 16, Height = 16 };
			if (text == null)
				return image;
			var panel = new StackPanel { Orientation = Orientation.Horizontal };
			panel.Children.Add(image);
			panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(4, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center });
			return panel;
		}

		/// <summary>The code editor's font from Tools > Options, resolved by the IDE's font service (never a bare family name).</summary>
		internal static (FontFamily Family, double Size) EditorFont()
		{
			try {
				var options = ICSharpCode.SharpDevelop.SD.EditorControlService.GlobalOptions;
				var fonts = ICSharpCode.SharpDevelop.SD.GetService<ICSharpCode.SharpDevelop.IFontService>();
				if (fonts != null) {
					string name = string.IsNullOrEmpty(options?.FontFamily) ? fonts.GetDefaultFontFamily(ICSharpCode.SharpDevelop.FontRole.CodeEditor) : options.FontFamily;
					return (fonts.ResolveFamily(name), options?.FontSize > 0 ? options.FontSize : 13);
				}
			} catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException) {
			}
			return (null, 13);
		}

		static Button ToolButton(string icon, string text, string toolTip, Func<Task> action)
		{
			var button = new Button { Content = IconContent(icon, text), ToolTip = toolTip };
			button.Click += async (_, _) => await action();
			return button;
		}

		/// <summary>A flat icon button outside a toolbar, styled as the toolbar's buttons are.</summary>
		internal static Button FlatButton(string icon, string toolTip, Func<Task> action)
		{
			var button = new Button { Content = IconContent(icon, null), ToolTip = toolTip, Padding = new Thickness(2), Focusable = false };
			button.SetResourceReference(StyleProperty, ToolBar.ButtonStyleKey);
			button.Click += async (_, _) => await action();
			return button;
		}

		void OnModelChanged(object sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName is nameof(TextDocumentModel.Text) or nameof(TextDocumentModel.FilePath))
				Dispatcher.InvokeAsync(() => LoadAsync());
		}

		void OnClosed(object sender, EventArgs e)
		{
			closed = true;
			syncTimer.Stop();
			foreach (var cell in cells)
				cell.Release();
			Stop(session);
			session = null;
		}

		// Stopping waits for the host to exit: not on the UI thread.
		static void Stop(IVersoNotebookSession session)
		{
			if (session is IDisposable disposable)
				_ = Task.Run(disposable.Dispose);
		}

		async Task LoadAsync()
		{
			await commandGate.WaitAsync();
			try {
				await LoadCoreAsync();
			} finally {
				commandGate.Release();
			}
		}

		async Task LoadCoreAsync()
		{
			if (closed || model == null || (model.Text == shownText && model.FilePath == openedFile) || string.IsNullOrEmpty(model.FilePath))
				return;
			shownText = model.Text;
			openedFile = model.FilePath;
			await GuardAsync(async () => {
				if (session == null) {
					status.Text = "Starting Verso...";
					var started = await StartSessionAsync(model);
					if (closed) {
						Stop(started);
						return;
					}
					session = started;
					session.OutputsChanged += (_, e) => Dispatcher.InvokeAsync(() => Find(e.CellId)?.ShowOutputs(e.Outputs));
					session.StateChanged += (_, e) => Dispatcher.InvokeAsync(() => Find(e.CellId)?.ShowState(e.State));
				}
				var notebook = await session.OpenAsync(model.Text, model.FilePath, CancellationToken.None);
				if (closed)
					return;
				defaultKernel = notebook.DefaultKernel;
				kernel.Text = LanguageName(defaultKernel);
				foreach (var cell in cells)
					cell.Release();
				cellsPanel.Children.Clear();
				cells.Clear();
				selected = null;
				foreach (var snapshot in notebook.Cells)
					Insert(cells.Count, snapshot);
				serialized = cells.ToList();
				status.Text = "Ready";
			});
		}

		CellView Find(string id) => cells.FirstOrDefault(c => c.Id == id);

		CellView Insert(int index, CellSnapshot snapshot)
		{
			var view = new CellView(this, snapshot, defaultKernel);
			cells.Insert(index, view);
			cellsPanel.Children.Insert(index, view);
			return view;
		}

		internal static string LanguageName(string id) => id switch {
			"csharp" => "C#",
			"fsharp" => "F#",
			"powershell" => "PowerShell",
			"python" => "Python",
			"javascript" => "JavaScript",
			"typescript" => "TypeScript",
			"markdown" => "Markdown",
			null or "" => "",
			_ => id,
		};

		static async Task<IVersoNotebookSession> StartSessionAsync(NotebookDocumentModel model)
		{
			// The SDK chosen in Tools > Options > .NET SDK (or the IDE's own when none is chosen); never a guess.
			var sdk = await model.Extensibility.Workspaces().GetDotNetSdkAsync(CancellationToken.None)
				?? throw new InvalidOperationException("No .NET SDK is selected in Tools > Options > .NET SDK.");
			string hostDll = Environment.GetEnvironmentVariable("VERSO_HOST_DLL");
			if (string.IsNullOrEmpty(hostDll))
				hostDll = Path.Combine(Path.GetDirectoryName(typeof(NotebookPanel).Assembly.Location)!, "VersoHost", "Verso.Host.dll");
			if (!File.Exists(hostDll))
				throw new FileNotFoundException("Verso.Host.dll was not found. Build Verso.Host and set VERSO_HOST_DLL, or pack the add-in with -p:VersoHostDir=<its publish folder>.", hostDll);
			return await VersoHostSession.StartAsync(sdk.DotNetPath, hostDll, Path.GetDirectoryName(model.FilePath)!, CancellationToken.None);
		}

		internal void Select(CellView cell)
		{
			if (selected == cell)
				return;
			var previous = selected;
			selected = cell;
			previous?.SetSelected(false);
			cell?.SetSelected(true);
			// Leaving a Markdown cell shows it rendered again.
			if (previous is { IsCode: false, IsEditing: true })
				_ = RunAsync(previous);
		}

		internal void SourceChanged(CellView cell)
		{
			cell.SourceDirty = true;
			// The host answers late, and not at all while a cell runs: the document takes the edit now, so that Save and
			// the prompt on closing never miss it. The host's own serialization replaces this text at the next sync.
			if (model != null)
				SetDocumentText(WithEditedSources(model.Text));
			syncTimer.Stop();
			syncTimer.Start();
		}

		void SetDocumentText(string text)
		{
			if (model == null || text == model.Text)
				return;
			shownText = text;
			model.Text = text;
		}

		static readonly JsonSerializerOptions NotebookJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

		/// <summary>
		/// The serialized notebook with the sources of the cells whose edits the host does not have yet. Both formats keep
		/// a "cells" array; a Jupyter source may be an array of lines.
		/// </summary>
		string WithEditedSources(string notebook)
		{
			if (!serialized.Any(c => c.SourceDirty))
				return notebook;
			try {
				var root = JsonNode.Parse(notebook);
				if (root?["cells"] is not JsonArray array || array.Count != serialized.Count)
					return notebook;
				for (int i = 0; i < serialized.Count; i++) {
					if (!serialized[i].SourceDirty)
						continue;
					string source = serialized[i].Source;
					array[i]["source"] = array[i]["source"] is JsonArray
						? new JsonArray(Regex.Matches(source, "[^\n]*\n|[^\n]+").Select(m => (JsonNode)JsonValue.Create(m.Value)).ToArray())
						: JsonValue.Create(source);
				}
				return root.ToJsonString(NotebookJson);
			} catch (JsonException) {
				return notebook;
			}
		}

		/// <summary>
		/// Sends edited sources to the host and puts the notebook, serialized by the host, back into the document. Part of a
		/// command (see SessionAsync), so the cells do not change under it.
		/// </summary>
		async Task FlushAsync()
		{
			syncTimer.Stop();
			if (session == null)
				return;
			foreach (var cell in cells.Where(c => c.SourceDirty).ToList()) {
				string source = cell.Source;
				await session.UpdateSourceAsync(cell.Id, source, CancellationToken.None);
				// Still dirty when it was edited meanwhile, or when the host failed.
				if (cell.Source == source)
					cell.SourceDirty = false;
				saveQueued = true;
			}
			if (saveQueued) {
				saveQueued = false;
				string text = await session.SaveAsync(CancellationToken.None);
				serialized = cells.ToList();
				SetDocumentText(WithEditedSources(text));
			}
		}

		async Task RunAllAsync()
		{
			foreach (var cell in cells.ToList())
				if (!await RunAsync(cell))
					break;
		}

		internal async Task<bool> RunAsync(CellView cell)
		{
			if (running && cell.IsCode)
				return false;
			bool ok = false;
			await SessionAsync(async () => {
				if (!cells.Contains(cell))
					return;
				running |= cell.IsCode;
				try {
					await FlushAsync();
					if (cell.IsCode)
						status.Text = "Running...";
					var result = await session.RunCellAsync(cell.Id, CancellationToken.None);
					cell.ShowOutputs(result.Outputs);
					if (cell.IsCode) {
						cell.ShowCount(result.ExecutionCount);
						status.Text = $"{(result.Outputs.Any(o => o.IsError) ? "Failed" : "Succeeded")} in {result.ElapsedMs:0} ms";
					} else {
						cell.StopEditing();
					}
					ok = result.Status == "completed" && !result.Outputs.Any(o => o.IsError);
					saveQueued = true;
					await FlushAsync();
					if (cell.IsCode)
						await RefreshVariablesAsync();
				} finally {
					if (cell.IsCode)
						running = false;
				}
			});
			return ok;
		}

		async Task AddCellAsync(string type)
		{
			await SessionAsync(async () => {
				await FlushAsync();
				int index = selected == null ? cells.Count : cells.IndexOf(selected) + 1;
				var snapshot = await session.InsertCellAsync(index, type, type == "code" ? defaultKernel : null, CancellationToken.None);
				var view = Insert(index, snapshot);
				Select(view);
				if (!view.IsCode)
					view.StartEditing();
				view.FocusEditor();
				saveQueued = true;
				await FlushAsync();
			});
		}

		internal async Task MoveAsync(CellView cell, int delta)
		{
			await SessionAsync(async () => {
				int from = cells.IndexOf(cell), to = from + delta;
				if (from < 0 || to < 0 || to >= cells.Count)
					return;
				await FlushAsync();
				await session.MoveCellAsync(from, to, CancellationToken.None);
				cells.RemoveAt(from);
				cellsPanel.Children.RemoveAt(from);
				cells.Insert(to, cell);
				cellsPanel.Children.Insert(to, cell);
				saveQueued = true;
				await FlushAsync();
			});
		}

		internal async Task DeleteAsync(CellView cell)
		{
			await SessionAsync(async () => {
				int index = cells.IndexOf(cell);
				if (index < 0)
					return;
				await FlushAsync();
				await session.RemoveCellAsync(cell.Id, CancellationToken.None);
				cells.RemoveAt(index);
				cellsPanel.Children.Remove(cell);
				cell.Release();
				if (selected == cell)
					selected = null;
				if (cells.Count > 0)
					Select(cells[Math.Min(index, cells.Count - 1)]);
				saveQueued = true;
				await FlushAsync();
			});
		}

		async Task RefreshVariablesAsync()
		{
			variables.ItemsSource = await session.ListVariablesAsync(CancellationToken.None);
		}

		/// <summary>Runs a command that needs the host, after the commands before it; does nothing without a host.</summary>
		async Task SessionAsync(Func<Task> action)
		{
			await commandGate.WaitAsync();
			try {
				if (session != null)
					await GuardAsync(action);
			} finally {
				commandGate.Release();
			}
		}

		// Not queued: it is for the command that is running.
		Task CancelAsync() => session == null ? Task.CompletedTask : GuardAsync(() => session.CancelAsync(CancellationToken.None));

		async Task GuardAsync(Func<Task> action)
		{
			try {
				await action();
			} catch (Exception) when (closed) {
				// The document was closed under the command.
			} catch (Exception ex) {
				status.Text = "Error: " + ex.Message.Split('\n')[0];
				ToolTipService.SetToolTip(status, ex.ToString());
			}
		}
	}

	/// <summary>
	/// One cell: a gutter with its Run button and execution count, the source in AvalonEdit with the cell's toolbar,
	/// and its outputs. A Markdown cell shows its rendered text and the editor only while it is being edited.
	/// </summary>
	sealed class CellView : Border
	{
		static readonly Thickness EditorPadding = new(6, 4, 6, 4);

		readonly NotebookPanel owner;
		readonly TextEditor editor;
		readonly Border editorFrame;
		readonly StackPanel outputs = new() { Margin = new Thickness(0, 2, 0, 0) };
		readonly TextBlock count = new() { HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
		readonly StackPanel cellBar;
		readonly Border accent = new() { Width = 3, Margin = new Thickness(0, 0, 4, 0), CornerRadius = new CornerRadius(1.5) };
		readonly string language;
		bool selected;

		public CellView(NotebookPanel owner, CellSnapshot cell, string defaultKernel)
		{
			this.owner = owner;
			Id = cell.Id;
			IsCode = cell.Type == "code";
			language = IsCode ? cell.Language ?? defaultKernel : "markdown";
			Margin = new Thickness(0, 0, 0, 10);
			Background = Brushes.Transparent; // so the whole cell takes the mouse

			editor = new TextEditor {
				Text = cell.Source,
				ShowLineNumbers = false,
				WordWrap = !IsCode,
				MinHeight = 20,
				Padding = EditorPadding,
				VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
				HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			};
			var (fontFamily, fontSize) = NotebookPanel.EditorFont();
			if (fontFamily != null)
				editor.FontFamily = fontFamily;
			editor.FontSize = fontSize;
			editor.TextChanged += (_, _) => owner.SourceChanged(this);
			editor.GotKeyboardFocus += (_, _) => owner.Select(this);
			editor.PreviewKeyDown += async (_, e) => {
				if (e.Key == Key.Enter && (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0) {
					e.Handled = true;
					await owner.RunAsync(this);
				} else if (e.Key == Key.Escape && !IsCode) {
					e.Handled = true;
					await owner.RunAsync(this);
				}
			};
			editorFrame = new Border { BorderThickness = new Thickness(1), BorderBrush = NotebookPanel.SubtleBrush, CornerRadius = new CornerRadius(2), Child = editor };

			// The cell toolbar, at the top right of the source: shown while the cell is selected or under the mouse.
			cellBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Hidden, Margin = new Thickness(0, 0, 0, 2) };
			cellBar.Children.Add(new TextBlock { Text = NotebookPanel.LanguageName(language), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7, Margin = new Thickness(0, 0, 6, 0), FontSize = 11 });
			if (!IsCode)
				cellBar.Children.Add(NotebookPanel.FlatButton("Edit", "Edit the Markdown", () => { StartEditing(); FocusEditor(); return Task.CompletedTask; }));
			cellBar.Children.Add(NotebookPanel.FlatButton("MoveUp", "Move cell up", () => owner.MoveAsync(this, -1)));
			cellBar.Children.Add(NotebookPanel.FlatButton("MoveDown", "Move cell down", () => owner.MoveAsync(this, +1)));
			cellBar.Children.Add(NotebookPanel.FlatButton("DeleteCell", "Delete cell", () => owner.DeleteAsync(this)));

			var gutter = new StackPanel { Width = 34, Margin = new Thickness(0, 18, 2, 0) };
			if (IsCode) {
				gutter.Children.Add(NotebookPanel.FlatButton("Run", "Run cell (Shift+Enter)", () => owner.RunAsync(this)));
				gutter.Children.Add(count);
				ShowCount(null);
			}

			var body = new StackPanel();
			body.Children.Add(cellBar);
			body.Children.Add(editorFrame);
			body.Children.Add(outputs);

			var row = new DockPanel();
			DockPanel.SetDock(accent, Dock.Left);
			row.Children.Add(accent);
			DockPanel.SetDock(gutter, Dock.Left);
			row.Children.Add(gutter);
			row.Children.Add(body);
			Child = row;

			MouseEnter += (_, _) => cellBar.Visibility = Visibility.Visible;
			MouseLeave += (_, _) => cellBar.Visibility = selected ? Visibility.Visible : Visibility.Hidden;
			PreviewMouseDown += (_, _) => owner.Select(this);
			ShowOutputs(cell.Outputs);
			if (!IsCode)
				editorFrame.Visibility = cell.Outputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
		}

		public string Id { get; }
		public bool IsCode { get; }
		public bool SourceDirty { get; set; }
		public string Source => editor.Text;
		public bool IsEditing => editorFrame.Visibility == Visibility.Visible;

		public void SetSelected(bool value)
		{
			selected = value;
			accent.Background = value ? SystemColors.HighlightBrush : null;
			cellBar.Visibility = value || IsMouseOver ? Visibility.Visible : Visibility.Hidden;
		}

		public void FocusEditor() => Dispatcher.InvokeAsync(() => editor.Focus(), DispatcherPriority.Input);

		public void StartEditing()
		{
			editorFrame.Visibility = Visibility.Visible;
			outputs.Visibility = Visibility.Collapsed;
		}

		public void StopEditing()
		{
			if (IsCode || editor.Text.Trim().Length == 0)
				return;
			editorFrame.Visibility = Visibility.Collapsed;
			outputs.Visibility = Visibility.Visible;
		}

		public void ShowCount(int? executionCount) => count.Text = executionCount is int n ? $"[{n}]" : "[ ]";

		public void ShowState(string state)
		{
			if (IsCode && state == "running")
				count.Text = "[*]";
		}

		public void ShowOutputs(IReadOnlyList<CellOutput> list)
		{
			Release();
			outputs.Children.Clear();
			foreach (var output in list)
				outputs.Children.Add(Render(output));
		}

		/// <summary>Closes the native web views of the outputs.</summary>
		public void Release()
		{
			foreach (var child in outputs.Children.OfType<IDisposable>())
				child.Dispose();
		}

		UIElement Render(CellOutput output)
		{
			if (output.MimeType.StartsWith("image/", StringComparison.Ordinal) && output.MimeType != "image/svg+xml") {
				try {
					var image = new BitmapImage();
					image.BeginInit();
					image.StreamSource = new MemoryStream(Convert.FromBase64String(output.Content));
					image.CacheOption = BitmapCacheOption.OnLoad;
					image.EndInit();
					return new Image { Source = image, Stretch = Stretch.None, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 4, 0, 0) };
				} catch (Exception ex) when (ex is FormatException or NotSupportedException) {
				}
			}
#if WEBVIEW2
			if (output.MimeType is "text/html" or "image/svg+xml")
				return new HtmlOutputView(output.Content, this, IsCode ? 6 : 0);
#endif
			string text = output.MimeType == "text/html" ? HtmlToText(output.Content) : output.Content;
			var box = new TextBox {
				Text = text.TrimEnd('\n'),
				IsReadOnly = true,
				BorderThickness = new Thickness(0),
				Background = Brushes.Transparent,
				TextWrapping = TextWrapping.Wrap,
				Padding = new Thickness(4, 2, 4, 2),
				ToolTip = output.MimeType,
			};
			if (IsCode) {
				box.FontFamily = editor.FontFamily;
				box.FontSize = editor.FontSize;
			}
			if (!output.IsError)
				return box;
			box.Foreground = Brushes.IndianRed;
			if (!string.IsNullOrEmpty(output.ErrorName))
				box.Text = output.ErrorName + ": " + box.Text;
			return new Border { BorderThickness = new Thickness(2, 0, 0, 0), BorderBrush = Brushes.IndianRed, Margin = new Thickness(4, 4, 0, 0), Child = box };
		}

		internal static string HtmlToText(string html)
		{
			string text = Regex.Replace(html, @"<(br|/p|/h\d|/li|/tr|/div)\s*/?>", "\n", RegexOptions.IgnoreCase);
			text = Regex.Replace(text, "<[^>]+>", "");
			return WebUtility.HtmlDecode(text);
		}
	}

#if WEBVIEW2
	/// <summary>
	/// An HTML output (rendered Markdown, tables, SVG) in OpenAvalon's WebView2, the system web view (WKWebView on macOS).
	/// The page is styled from the IDE's colours and font, and the element grows to the height of its content.
	/// </summary>
	sealed class HtmlOutputView : Border, IDisposable
	{
		readonly Microsoft.Web.WebView2.Wpf.WebView2 view = new();
		readonly string html;
		readonly FrameworkElement styleSource;
		bool started;

		public HtmlOutputView(string html, FrameworkElement styleSource, double indent)
		{
			this.html = html;
			this.styleSource = styleSource;
			Height = 24;
			Margin = new Thickness(indent, 2, 0, 0);
			Child = view;
			view.NavigationCompleted += async (_, _) => await MeasureAsync();
			// The first measure can run while the web view is still narrow: measure again when the width settles.
			SizeChanged += async (_, e) => {
				if (e.WidthChanged)
					await MeasureAsync();
			};
			Loaded += async (_, _) => {
				if (started)
					return;
				started = true;
				try {
					await view.EnsureCoreWebView2Async();
					// Only the page made here: a stored output must not lead its view, by a refresh or a link, to a page
					// without this page's policy.
					bool loading = true;
					view.CoreWebView2.NavigationStarting += (_, e) => {
						e.Cancel = !loading;
						loading = false;
					};
					view.CoreWebView2.NewWindowRequested += (_, e) => e.Handled = true;
					view.NavigateToString(Page());
				} catch (Exception ex) {
					// No web view on this machine, or a page it refuses (too large): the text of the output instead.
					Child = new TextBlock { Text = CellView.HtmlToText(html), TextWrapping = TextWrapping.Wrap, ToolTip = ex.Message };
					Height = double.NaN;
				}
			};
		}

		async Task MeasureAsync()
		{
			try {
				if (view.CoreWebView2 == null || Child != view)
					return;
				string height = await view.ExecuteScriptAsync("Math.ceil(document.body.getBoundingClientRect().height)");
				if (double.TryParse(height, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double h) && h > 0)
					Height = Math.Min(h + 2, 2000);
			} catch (Exception) {
				// The view was closed meanwhile; the height stays as it is.
			}
		}

		string Page()
		{
			var control = NearestControl(styleSource);
			string fg = Css(control.Foreground as SolidColorBrush, "#1e1e1e");
			string bg = Css(NearestBackground(styleSource), "#ffffff");
			// A notebook's stored outputs are shown as soon as it opens, before anyone chose to trust it: no scripts, frames,
			// connections or remote images. ExecuteScriptAsync, which measures the page, is not subject to the page's policy.
			return "<!DOCTYPE html><html><head><meta charset='utf-8'>"
				+ "<meta http-equiv='Content-Security-Policy' content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data:; font-src data:\"><style>"
				+ $"html,body{{margin:0;height:auto}}body{{padding:2px 4px;background:{bg};color:{fg};font-family:-apple-system,system-ui,sans-serif;font-size:13px;overflow:hidden}}"
				+ "body>:first-child{margin-top:0}body>:last-child{margin-bottom:0}h1{font-size:1.6em;margin:.2em 0}h2{font-size:1.3em}table{border-collapse:collapse}td,th{border:1px solid rgba(128,128,128,.4);padding:2px 6px}"
				+ "code,pre{font-family:Menlo,monospace}a{color:#3794ff}</style></head><body>" + html + "</body></html>";
		}

		static Control NearestControl(FrameworkElement element)
		{
			for (DependencyObject d = element; d != null; d = VisualTreeHelper.GetParent(d))
				if (d is Control control)
					return control;
			return new Control();
		}

		static SolidColorBrush NearestBackground(FrameworkElement element)
		{
			for (DependencyObject d = element; d != null; d = VisualTreeHelper.GetParent(d)) {
				var brush = d switch { Control c => c.Background, Panel p => p.Background, Border b => b.Background, _ => null } as SolidColorBrush;
				if (brush != null && brush.Color.A == 0xFF)
					return brush;
			}
			return null;
		}

		static string Css(SolidColorBrush brush, string fallback)
			=> brush == null ? fallback : $"#{brush.Color.R:x2}{brush.Color.G:x2}{brush.Color.B:x2}";

		public void Dispose() => view.Dispose();
	}
#endif
}
