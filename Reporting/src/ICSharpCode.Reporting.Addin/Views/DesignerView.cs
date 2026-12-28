/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 22.02.2014
 * Time: 19:21
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;

using System.Collections;
using System.ComponentModel.Design;

using System.ComponentModel.Design.Serialization;
using System.Drawing.Design;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Windows.Forms.Design;
using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.WinForms;
using ICSharpCode.Reporting.Factories;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.PageBuilder.ExportColumns;
using ICSharpCode.Reporting.Pdf;
using ICSharpCode.Reporting.WpfReportViewer;
using ICSharpCode.Reporting.Xml;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.ILSpy.Util;
using ICSharpCode.Reporting.Addin.Designer;
using ICSharpCode.Reporting.Addin.DesignerBinding;
using ICSharpCode.Reporting.Addin.Services;
using ICSharpCode.Reporting.Addin.Toolbox;
using ICSharpCode.Reporting.Addin.UndoRedo;

namespace ICSharpCode.Reporting.Addin.Views
{
	/// <summary>
	/// The report designer's content: tabs with the design surface, the report's XML and its preview.
	/// </summary>
	public class DesignerView : System.Windows.Controls.TabControl, IDocumentStreamControl, IServiceProvider, IDisposable, IHasPropertyContainer, IToolsHost, IUndoHandler, IClipboardHandler
	{
		readonly IDesignerGenerator generator;
		ReportDesignerUndoEngine undoEngine;
		bool unloading;
		bool hasUnmergedChanges;
		bool shouldUpdateSelectableObjects;
		bool isFormsDesignerVisible;
		string reportFileContent;
		Panel panel;
		ReportDesignerLoader loader;
		DefaultServiceContainer defaultServiceContainer;
		DesignSurface designSurface;
		
		readonly CustomWindowsFormsHost surfaceHost;
		DesignSurfaceInput surfaceInput;
		readonly RichTextBox xmlBox = new RichTextBox {
			Dock = DockStyle.Fill, ReadOnly = true,
		};
		readonly WpfReportViewer.WpfReportViewer viewer = new WpfReportViewer.WpfReportViewer();
		readonly System.Windows.Controls.TabItem xmlTab, previewTab;
		System.Collections.ObjectModel.Collection<ExportPage> previewPages;
		// What a report with data is shown with: a file of the user's, or sample rows when there is none.
		string previewFile;
		readonly System.Windows.Controls.StackPanel previewSource = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
		readonly System.Windows.Controls.TextBlock previewSourceText = new System.Windows.Controls.TextBlock { VerticalAlignment = System.Windows.VerticalAlignment.Center, Margin = new System.Windows.Thickness(4, 0, 4, 0) };
		readonly System.Windows.Controls.Button previewSampleButton = new System.Windows.Controls.Button { Content = ResourceService.GetString("SharpReport.Preview.SampleData") };

		public DesignerView(IDesignerGenerator generator)
		{
			PictureFile.NotFoundText = ResourceService.GetString("SharpReport.PictureNotFound");
			this.generator = generator;
			this.generator.Attach(this);

			// The design surface has no shortcuts of its own. The IDE's commands and their keys reach it through IClipboardHandler and IUndoHandler.
			surfaceHost = SD.WinForms.CreateWindowsFormsHost(this, processShortcutsInWPF: true);
			surfaceHost.Loaded += FocusSurfaceOnce;
			surfaceHost.AllowDrop = true;
			surfaceHost.DragOver += OnToolDragOver;
			surfaceHost.Drop += OnToolDrop;
			var xmlHost = SD.WinForms.CreateWindowsFormsHost(null, processShortcutsInWPF: true);
			xmlHost.Child = xmlBox;
			TabStripPlacement = System.Windows.Controls.Dock.Bottom;
			Items.Add(new System.Windows.Controls.TabItem { Header = ResourceService.GetString("SharpReport.Design"), Content = surfaceHost });
			Items.Add(xmlTab = new System.Windows.Controls.TabItem { Header = "XmlView", Content = xmlHost });
			Items.Add(previewTab = new System.Windows.Controls.TabItem { Header = "WpfPreview", Content = CreatePreview() });
			SelectedIndex = 0;
		}

		/// <summary>The IDE asks for the control to focus before it has created this view, so the report that opens takes the focus itself.</summary>
		void FocusSurfaceOnce(object sender, System.Windows.RoutedEventArgs e)
		{
			surfaceHost.Loaded -= FocusSurfaceOnce;
			surfaceHost.Focus();
		}

		/// <summary>The item from the Toolbox in the drag data, and the place on the screen as the design surface counts it.</summary>
		ToolboxItem DraggedTool(System.Windows.DragEventArgs e, out System.Drawing.Point screen)
		{
			var at = e.GetPosition(surfaceHost);
			var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(surfaceHost);
			screen = panel == null ? default : panel.PointToScreen(new System.Drawing.Point((int)(at.X * dpi.DpiScaleX), (int)(at.Y * dpi.DpiScaleY)));
			return surfaceInput != null && e.Data.GetDataPresent(ToolboxProvider.DragFormat) ? ToolboxProvider.DraggedItem : null;
		}

		void OnToolDragOver(object sender, System.Windows.DragEventArgs e)
		{
			e.Effects = DraggedTool(e, out var screen) != null && surfaceInput.CanDrop(screen) ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
			e.Handled = true;
		}

		void OnToolDrop(object sender, System.Windows.DragEventArgs e)
		{
			e.Handled = true;
			if (DraggedTool(e, out var screen) is not { } tool || !surfaceInput.Drop(tool, screen))
				return;
			SelectTool(null);
			ToolboxProvider.ResetSelection();
			surfaceHost.Focus();
		}

		/// <summary>Gets the keyboard focus when the user comes back to the report.</summary>
		internal System.Windows.IInputElement Surface => surfaceHost;

		/// <summary>The report's path.</summary>
		public string FileName { get; private set; } = string.Empty;

		/// <summary>Whether the report was changed here since it was loaded or saved.</summary>
		public bool HasUnsavedChanges { get; private set; }

		public event EventHandler Changed;

		/// <summary>The interfaces the IDE's commands look for on a document.</summary>
		public object GetService(Type serviceType) => serviceType.IsInstanceOfType(this) ? this : null;

		// The other tabs show the design as it is when the user opens them.
		protected override void OnSelectionChanged(System.Windows.Controls.SelectionChangedEventArgs e)
		{
			base.OnSelectionChanged(e);
			if (!ReferenceEquals(e.OriginalSource, this) || loader == null)
				return;
			if (SelectedItem == xmlTab) {
				xmlBox.BackColor = ThemeColor(System.Windows.SystemColors.WindowBrushKey, System.Drawing.SystemColors.Window);
				xmlBox.ForeColor = ThemeColor(System.Windows.SystemColors.WindowTextBrushKey, System.Drawing.SystemColors.WindowText);
				xmlBox.Text = ReportFileContent;
			} else if (SelectedItem == previewTab)
				ShowPreview();
		}

		static System.Drawing.Color ThemeColor(System.Windows.ResourceKey brushKey, System.Drawing.Color fallback)
			=> ThemeBrush.Get(brushKey) is System.Windows.Media.SolidColorBrush { Color: var color }
				? System.Drawing.Color.FromArgb(color.R, color.G, color.B) : fallback;

		/// <summary>The preview with the PDF export of SharpDevelop 4: a button and an item of the context menu.</summary>
		System.Windows.UIElement CreatePreview()
		{
			string text = ResourceService.GetString("SharpReport.ReportViewer.PdfFileMessage");
			var icon = PresentationResourceService.GetBitmapSource("Icons.16x16.Export");
			var button = new System.Windows.Controls.Button { ToolTip = text, Content = new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16 } };
			System.Windows.Automation.AutomationProperties.SetName(button, text);
			button.Click += (sender, e) => CreatePdfFile();
			var item = new System.Windows.Controls.MenuItem { Header = text, Icon = new System.Windows.Controls.Image { Source = icon, Width = 16, Height = 16 } };
			item.Click += (sender, e) => CreatePdfFile();
			viewer.AddMenuItem(item);

			var toolBar = new System.Windows.Controls.ToolBar { Items = { button, CreatePreviewSource() } };
			System.Windows.Controls.DockPanel.SetDock(toolBar, System.Windows.Controls.Dock.Top);
			return new System.Windows.Controls.DockPanel { Children = { toolBar, viewer } };
		}

		/// <summary>Where the rows come from, and a button for a file of the user's.</summary>
		System.Windows.UIElement CreatePreviewSource()
		{
			string text = ResourceService.GetString("SharpReport.Preview.ChooseFile");
			var button = new System.Windows.Controls.Button { ToolTip = text, Content = new System.Windows.Controls.Image { Source = PresentationResourceService.GetBitmapSource("Icons.16x16.OpenFileIcon"), Width = 16, Height = 16 } };
			System.Windows.Automation.AutomationProperties.SetName(button, text);
			button.Click += (sender, e) => {
				var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "JSON, CSV (*.json;*.csv)|*.json;*.csv", CheckFileExists = true };
				if (dialog.ShowDialog() == true)
					ShowPreviewWith(dialog.FileName);
			};
			previewSampleButton.Click += (sender, e) => ShowPreviewWith(null);
			foreach (var part in new[] { button, previewSampleButton })
				part.SetResourceReference(StyleProperty, System.Windows.Controls.ToolBar.ButtonStyleKey);
			previewSource.Children.Add(button);
			previewSource.Children.Add(previewSourceText);
			previewSource.Children.Add(previewSampleButton);
			return previewSource;
		}

		void ShowPreviewWith(string file)
		{
			previewFile = file;
			ShowPreview();
		}

		/// <summary>The rows for a report with data. A file that cannot be read is reported once; sample rows take its place.</summary>
		System.Data.DataView PreviewRows(ReportModel model)
		{
			System.Collections.Generic.IReadOnlyList<string> missing = Array.Empty<string>();
			System.Data.DataTable rows = null;
			if (previewFile != null) {
				try {
					rows = PreviewData.Load(model, previewFile, ResourceService.GetString, out missing);
				} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or Microsoft.VisualBasic.FileIO.MalformedLineException) {
					string file = previewFile;
					previewFile = null;
					MessageService.ShowError(file + Environment.NewLine + Environment.NewLine + ex.Message);
				}
			}
			previewSampleButton.Visibility = previewFile == null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
			previewSourceText.Text = previewFile == null ? ResourceService.GetString("SharpReport.Preview.SampleData") : Path.GetFileName(previewFile)
				+ (missing.Count == 0 ? "" : " - " + string.Format(ResourceService.GetString("SharpReport.Preview.MissingColumns"), string.Join(", ", missing)));
			previewSourceText.ToolTip = previewFile;
			return (rows ?? PreviewData.Sample(model)).DefaultView;
		}

		void CreatePdfFile()
		{
			if (previewPages == null || previewPages.Count == 0)
				return;
			var dialog = new Microsoft.Win32.SaveFileDialog {
				FileName = previewPages[0].PageInfo.ReportName, DefaultExt = ".pdf", Filter = "PDF (*.pdf)|*.pdf", InitialDirectory = Path.GetDirectoryName(FileName),
			};
			if (dialog.ShowDialog() != true)
				return;
			try {
				new PdfExporter(previewPages).Run(dialog.FileName, true);
			} catch (Exception ex) {
				// Whatever a report holds, it must not end in the IDE's window for unhandled exceptions.
				LoggingService.Error("Report " + FileName + ": the PDF file could not be written", ex);
				MessageService.ShowError(ex.Message);
			}
		}

		void ShowPreview()
		{
			var modelLoader = new ModelLoader();
			var model = modelLoader.Load(loader.SerializeModel().DocumentElement) as ReportModel;
			if (modelLoader.SkippedElements.Count > 0)
				LoggingService.Warn("Report " + FileName + ": the preview leaves out elements it does not know: " + string.Join(", ", modelLoader.SkippedElements));
			var factory = new ReportingFactory();
			// The report says whether a program gives it rows. The pages are then made as in that program.
			bool hasData = model.ReportSettings.DataModel != ICSharpCode.Reporting.Globals.PushPullModel.FormSheet;
			previewSource.Visibility = hasData ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
			var creator = hasData ? factory.ReportCreator(model, PreviewRows(model)) : factory.ReportCreator(model);
			creator.BuildExportList();
			previewPages = creator.Pages;
			viewer.SetBinding(new PreviewViewModel(factory.ReportModel.ReportSettings, previewPages));
		}

		void LoadDesigner (Stream stream) {
			LoggingService.Info("ReportDesigner LoadDesigner_Start");
			panel = CreatePanel();
			defaultServiceContainer = CreateAndInitServiceContainer();
			
			LoggingService.Info("Create DesignSurface and add event's");
			designSurface = CreateDesignSurface(defaultServiceContainer);
			SetDesignerEvents();
			
			var ambientProperties = new AmbientProperties();
			defaultServiceContainer.AddService(typeof(AmbientProperties), ambientProperties);
			
			defaultServiceContainer.AddService(typeof(ITypeResolutionService), new TypeResolutionService());
			defaultServiceContainer.AddService(typeof(ITypeDiscoveryService),new TypeDiscoveryService());
			                                   
			defaultServiceContainer.AddService(typeof(IMenuCommandService),
				new ICSharpCode.Reporting.Addin.Services.MenuCommandService(surfaceHost, designSurface));
			
			defaultServiceContainer.AddService(typeof(MemberRelationshipService),new DefaultMemberRelationshipService());
			
			LoggingService.Info("Load DesignerOptionService");
			var designerOptionService = CreateDesignerOptions();
			defaultServiceContainer.AddService( typeof( DesignerOptionService ), designerOptionService );
			
			LoggingService.Info("Create ReportDesignerLoader"); 
			
			loader = new ReportDesignerLoader(generator, stream);
			designSurface.BeginLoad(this.loader);
			if (!designSurface.IsLoaded) {
				//				throw new FormsDesignerLoadException(FormatLoadErrors(designSurface));
				LoggingService.Error("designer not loaded");
			} else
				surfaceInput = DesignSurfaceInput.Attach(designSurface);
			// The report may have been moved since it was saved. Its pictures are found from here.
			if (Host.Container.Components.OfType<DesignableItems.ReportSettings>().FirstOrDefault() is { } settings && !string.IsNullOrEmpty(FileName))
				settings.FileName = FileName;
			//-------------
			
			defaultServiceContainer.AddService(typeof(INameCreationService),new NameCreationService());
			                                   
			
			var selectionService = (ISelectionService)this.designSurface.GetService(typeof(ISelectionService));
			selectionService.SelectionChanged  += SelectionChangedHandler;
			
			undoEngine = new ReportDesignerUndoEngine(Host);
			new ReportEditCommands(Host);
		
			var componentChangeService = (IComponentChangeService)this.designSurface.GetService(typeof(IComponentChangeService));
			
			
			componentChangeService.ComponentChanged += OnComponentChanged;
			componentChangeService.ComponentAdded   += OnComponentListChanged;
			componentChangeService.ComponentRemoved += OnComponentListChanged;
			componentChangeService.ComponentRename  += OnComponentListChanged;
			
			this.Host.TransactionClosed += TransactionClose;
		
			UpdatePropertyPad();
	
			hasUnmergedChanges = false;
			
			LoggingService.Info("ReportDesigner LoadDesigner_End");
		}	

		
		static Panel CreatePanel ()
		{
			var ctl = new Panel();
			ctl.Dock = DockStyle.Fill;
			ctl.BackColor = System.Drawing.Color.LightBlue;
			return ctl;
		}

		
		static DefaultServiceContainer CreateAndInitServiceContainer()
		{
			LoggingService.Debug("ReportDesigner: CreateAndInitServiceContainer...");
			var serviceContainer = new DefaultServiceContainer();
			serviceContainer.AddService(typeof(System.Windows.Forms.Design.IUIService), new UIService());
			var toolboxService = new ICSharpCode.Reporting.Addin.Services.ToolboxService();
			toolboxService.SelectedItemUsed += delegate {
				toolboxService.SetSelectedToolboxItem(null);
				ToolboxProvider.ResetSelection();
			};
			serviceContainer.AddService(typeof(IToolboxService), toolboxService);
			serviceContainer.AddService(typeof(IHelpService), new HelpService());
			return serviceContainer;
		}
		
		
		void SetDesignerEvents()
		{
			LoggingService.Debug("ReportDesigner: SetDesignerEvents...");
			
			designSurface.Loading += DesignerLoading;
			designSurface.Loaded += DesignerLoaded;
			designSurface.Flushed += DesignerFlushed;
			designSurface.Unloading += DesingerUnloading;
		}
		
		
		static WindowsFormsDesignerOptionService CreateDesignerOptions()
		{
			LoggingService.Debug("ReportDesigner: CreateDesignerOptions...");
			
			var designerOptionService = new WindowsFormsDesignerOptionService();
			designerOptionService.Options.Properties.Find("UseSmartTags", true).SetValue(designerOptionService, true);
			designerOptionService.Options.Properties.Find("ShowGrid", true).SetValue(designerOptionService, false);
			designerOptionService.Options.Properties.Find("UseSnapLines", true).SetValue(designerOptionService, true);
			return designerOptionService;
		}
	
		#region ComponentChangeService
		
		void OnComponentChanged (object sender, ComponentChangedEventArgs e)
		{
			bool loading = this.loader != null && this.loader.Loading;
			LoggingService.Debug("ReportDesignerView: ComponentChanged: " + (e.Component == null ? "<null>" : e.Component.ToString()) + ", Member=" + (e.Member == null ? "<null>" : e.Member.Name) + ", OldValue=" + (e.OldValue == null ? "<null>" : e.OldValue.ToString()) + ", NewValue=" + (e.NewValue == null ? "<null>" : e.NewValue.ToString()) + "; Loading=" + loading + "; Unloading=" + this.unloading);
			if (!loading && !unloading && ReportDesignerUndoEngine.ChangesReport(e.Member)) {
				this.MakeDirty();
				// Landscape turns PageSize, which has a row of its own. New rows would take the focus from the check box.
				if (e.Member?.Name == nameof(DesignableItems.ReportSettings.Landscape) && FocusedPad() is { } pad)
					Dispatcher.BeginInvoke(pad.Update, System.Windows.Threading.DispatcherPriority.Background);
				else if (!PadKeepsItsRows())
					RefreshPropertyPad();
			}
//			MergeFormChanges();
		}
		
		
		void OnComponentListChanged(object sender, EventArgs e)
		{
			bool loading = this.loader != null && this.loader.Loading;
			LoggingService.Debug("ReportDesigner: Component added/removed/renamed, Loading=" + loading + ", Unloading=" + this.unloading);
			if (!loading && !unloading) {
				shouldUpdateSelectableObjects = true;
				MakeDirty();
			}
		}
		
		void MakeDirty()
		{
			hasUnmergedChanges = true;
			HasUnsavedChanges = true;
			Changed?.Invoke(this, EventArgs.Empty);
		}
		
		#endregion
		
		#region SelectionService
		
		void SelectionChangedHandler(object sender, EventArgs args)
		{
			var selectionService = (ISelectionService)sender;
			UpdatePropertyPadSelection(selectionService);
		}
		
		#endregion
		
		#region Transaction
		
		void TransactionClose(object sender, DesignerTransactionCloseEventArgs e)
		{
			if (shouldUpdateSelectableObjects) {
				// update the property pad after the transaction is *really* finished
				// (including updating the selection)
//				WorkbenchSingleton.SafeThreadAsyncCall(UpdatePropertyPad);
				shouldUpdateSelectableObjects = false;
			}
		}
		
		#endregion
		
		
		#region IToolsHost
		
		object IToolsHost.ToolsContent {
			get {
				return ToolboxProvider.ShowFor(this);
			}
		}

		/// <summary>The tool the next click or drag on the surface creates an item with; null selects items instead.</summary>
		internal void SelectTool(ToolboxItem tool)
		{
			((IToolboxService)designSurface?.GetService(typeof(IToolboxService)))?.SetSelectedToolboxItem(tool);
		}
		
		#endregion
		
		
		#region HasPropertyContainer implementation
		
		PropertyContainer propertyContainer = new PropertyContainer();
		
		public PropertyContainer PropertyContainer {
			get {
				return propertyContainer;
			}
		}
		
		
		void UpdatePropertyPad()
		{
			if (isFormsDesignerVisible && Host != null) {
				// The host's PropertyContainer tracks only the selection; the old Host/SelectableObjects pair
				// (the "pick any component" dropdown of the property grid toolbar) no longer exists.
				var selectionService = (ISelectionService)this.designSurface.GetService(typeof(ISelectionService));
				if (selectionService != null) {
					UpdatePropertyPadSelection(selectionService);
				}
			}
		}
		
		
		bool refreshing;

		/// <summary>Shows the values anew. The rows do not notice a change of the report by themselves.</summary>
		void RefreshPropertyPad()
		{
			if (refreshing)
				return;
			refreshing = true;
			// Once, after all changes of a drag or of an Undo.
			Dispatcher.BeginInvoke(() => {
				refreshing = false;
				if (designSurface?.GetService(typeof(ISelectionService)) is not ISelectionService { SelectionCount: > 0 } selectionService)
					return;
				// The same object again would change nothing.
				propertyContainer.SelectedObject = null;
				UpdatePropertyPadSelection(selectionService);
			}, System.Windows.Threading.DispatcherPriority.Background);
		}

		/// <summary>Whether the user changes a value in the Properties pad and is in another row by now, which must not go. After Enter the
		/// pad goes on in the new row, and Undo is that of the report then, no longer that of the box.</summary>
		static bool PadKeepsItsRows()
		{
			if (System.Windows.Input.Keyboard.IsKeyDown(System.Windows.Input.Key.Enter))
				return false;
			return FocusedPad() != null;
		}

		static Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid FocusedPad()
		{
			for (var element = System.Windows.Input.Keyboard.FocusedElement as System.Windows.DependencyObject; element is System.Windows.Media.Visual;
					element = System.Windows.Media.VisualTreeHelper.GetParent(element)) {
				if (element is Xceed.Wpf.Toolkit.PropertyGrid.PropertyGrid pad)
					return pad;
			}
			return null;
		}


		void UpdatePropertyPadSelection(ISelectionService selectionService)
		{
			ICollection selection = selectionService.GetSelectedComponents();
			var selArray = new object[selection.Count];
			selection.CopyTo(selArray, 0);
			// The Properties pad of OpenDevelop 6.0.0-rc12 shows a list of objects as the list itself, so it gets what they have in common.
			propertyContainer.SelectedObject = selArray.Length switch {
				0 => null,
				1 => selArray[0],
				_ => new DesignerMultiPropertyAdapter(selArray),
			};
		}
		
		
		#endregion
	
		
		#region DesignerEvents
		
		void DesignerLoading(object sender, EventArgs e)
		{
			LoggingService.Debug("ReportDesigner: Event > DesignerLoader loading...");
			this.unloading = false;
		}
		
		
		void DesignerLoaded(object sender, LoadedEventArgs e)
		{
			LoggingService.Debug("ReportDesigner: Event > DesignerLoaded...");
			this.unloading = false;
			
			if (e.HasSucceeded) {

				SetupDesignSurface();
				isFormsDesignerVisible = true;
				generator.MergeFormChanges(null);
//				StartReportExplorer ();

				LoggingService.Debug("FormsDesigner loaded, setting ActiveDesignSurface to " + this.designSurface.ToString());
				designSurfaceManager.ActiveDesignSurface = this.designSurface;
				UpdatePropertyPad();
			}
		}

		void DesignerFlushed(object sender, EventArgs e)
		{
			LoggingService.Debug("ReportDesigner: Event > DesignerFlushed");
		}

		
		void DesingerUnloading(object sender, EventArgs e)
		{
			LoggingService.Debug("ReportDesigner: Event > DesignernUnloading...");
		}

		
		#endregion
		
		
		#region Design surface manager (static)
		
		static readonly DesignSurfaceManager designSurfaceManager = new DesignSurfaceManager();
		
		static DesignSurface CreateDesignSurface(IServiceProvider serviceProvider)
		{
			return designSurfaceManager.CreateDesignSurface(serviceProvider);
		}
		
		#endregion
		
		#region IDesignerHost implementation
		
		public IDesignerHost Host {
			get {
				return this.designSurface.GetService(typeof(IDesignerHost)) as IDesignerHost;
			}
		}
		
		#endregion
		
		
		#region IUndoHandler implementation
		
		public bool EnableUndo {
			get {
				if (undoEngine != null) {
					return undoEngine.EnableUndo;
				}
				return false;
			}
		}
		
		
		public bool EnableRedo {
			get {
				if (undoEngine != null) {
					return undoEngine.EnableRedo;
				}
				return false;
			}
		}
		
		
		public virtual void Undo()
		{
			if (undoEngine != null) {
				undoEngine.Undo();
				RefreshPropertyPad();
			}
		}
		
		
		public virtual void Redo()
		{
			if (undoEngine != null) {
				undoEngine.Redo();
				RefreshPropertyPad();
			}
		}
		
		#endregion		
		
		
		#region IClipboardHandler implementation
		
		
		public void Cut()
		{
			var menuCommandService = (IMenuCommandService)designSurface.GetService(typeof(IMenuCommandService));
			menuCommandService.GlobalInvoke(StandardCommands.Cut);
		}
		
		public void Copy()
		{
			var menuCommandService = (IMenuCommandService)designSurface.GetService(typeof(IMenuCommandService));
			menuCommandService.GlobalInvoke(StandardCommands.Copy);
		}
		
		public void Paste()
		{
			var menuCommandService = (IMenuCommandService)designSurface.GetService(typeof(IMenuCommandService));
			menuCommandService.GlobalInvoke(StandardCommands.Paste);
		}
		
		public void Delete()
		{
			var menuCommandService = (IMenuCommandService)designSurface.GetService(typeof(IMenuCommandService));
			menuCommandService.GlobalInvoke(StandardCommands.Delete);
		}
		
		public void SelectAll()
		{
			var menuCommandService = (IMenuCommandService)designSurface.GetService(typeof(IMenuCommandService));
			menuCommandService.GlobalInvoke(StandardCommands.SelectAll);
		}
		
		public bool EnableCut {
			get {return IsMenuCommandEnabled(StandardCommands.Cut);}
		}
		
		public bool EnableCopy {
			get {return IsMenuCommandEnabled(StandardCommands.Copy);}
		}
		
		public bool EnablePaste {
			get {return IsMenuCommandEnabled(StandardCommands.Paste);}
		}
		
		
		public bool EnableDelete {
			get {return IsMenuCommandEnabled(StandardCommands.Delete);}
		}
		
		
		public bool EnableSelectAll {
			get {return designSurface != null;}
		}
		
		
		bool IsMenuCommandEnabled(CommandID commandID)
		{
			if (designSurface == null) {
				return false;
			}
			
			var menuCommandService = (IMenuCommandService)designSurface.GetService(typeof(IMenuCommandService));
			if (menuCommandService == null) {
				return false;
			}
			
			MenuCommand menuCommand = menuCommandService.FindCommand(commandID);
			if (menuCommand == null) {
				return false;
			}
			return menuCommand.Enabled;
		}
		#endregion		
		
		
		#region Commands
		
		public void ShowSourceCode()
		{
			SelectedItem = xmlTab;
		}
		
		#endregion
		#region UI
		
		void SetupDesignSurface()
		{
			var ctrl = designSurface.View as Control;
			ctrl.Parent = panel;
			ctrl.Dock = DockStyle.Fill;
		}

		
		
		void MergeFormChanges()
		{
			LoggingService.Info("MergeFormChanges");
			this.designSurface.Flush();
			generator.MergeFormChanges(null);
			hasUnmergedChanges = false;
		}

		public string ReportFileContent {
			get {
				if (hasUnmergedChanges) {
					MergeFormChanges();
				}
				return reportFileContent; }
			set { reportFileContent = value; }
		}
		
		#endregion
		
		#region Document

		byte[] loaded = Array.Empty<byte>();

		public void Load(string fileName, Stream stream)
		{
			LoggingService.Debug("ReportDesigner: Load from: " + fileName);
			FileName = fileName;
			DisposeSurface();
			var copy = new MemoryStream();
			stream.CopyTo(copy);
			loaded = copy.ToArray();
			copy.Position = 0;
			LoadDesigner(copy);
			surfaceHost.Child = panel;
			HasUnsavedChanges = false;
			SelectedIndex = 0;
			Dispatcher.BeginInvoke(UpdatePads);
		}

		/// <summary>
		/// The IDE makes the document active before it has created this view, and the Properties and Toolbox pads only look at a
		/// document when it becomes active. So they are told again once the report is there.
		/// </summary>
		void UpdatePads()
		{
			var workbench = SD.Workbench;
			if (designSurface == null || workbench?.ActiveViewContent?.GetService(typeof(DesignerView)) != this)
				return;
			MessageBus.Send(workbench, new WorkbenchContextChangedEventArgs(workbench.ActiveWorkbenchWindow, workbench.ActiveViewContent,
				workbench.ActiveContent, workbench.ActiveDockContent, WorkbenchContextChangeReason.ViewActivation, 0));
		}

		/// <summary>Writes the report: as it was read while it is unchanged, so a designer round trip does not reformat it.</summary>
		public void Save(string fileName, Stream stream)
		{
			FileName = fileName;
			if (Host.Container.Components.OfType<DesignableItems.ReportSettings>().FirstOrDefault() is { } settings && settings.FileName != fileName) {
				// Elsewhere the report needs other paths of its pictures, also when nothing else was changed.
				if (MoveTo(fileName, settings, Host.Container.Components))
					HasUnsavedChanges = true;
				hasUnmergedChanges |= HasUnsavedChanges;
			}
			if (HasUnsavedChanges) {
				var content = new MemoryStream();
				using (var writer = new StreamWriter(content, leaveOpen: true))
					writer.Write(ReportFileContent);
				loaded = content.ToArray();
				HasUnsavedChanges = false;
			}
			stream.Write(loaded, 0, loaded.Length);
		}

		/// <summary>Gives the pictures their paths from the report's new place. The result is false if those in the file lead to them from there as well.</summary>
		internal static bool MoveTo(string fileName, DesignableItems.ReportSettings settings, System.ComponentModel.ComponentCollection components)
		{
			var pictures = components.OfType<DesignableItems.BaseImageItem>().Select(item => (item, item.AbsoluteFileName)).Where(entry => File.Exists(entry.AbsoluteFileName)).ToList();
			settings.FileName = fileName;
			bool changed = false;
			foreach (var (item, picture) in pictures) {
				string relative = PictureFile.RelativeTo(fileName, picture);
				changed |= item.RelativeFileName != relative || item.AbsoluteFileName != picture;
				item.ImageFileName = picture;
				item.RelativeFileName = relative;
			}
			return changed;
		}

		void DisposeSurface()
		{
			unloading = true;
			surfaceHost.Child = null;
			// Unloading removes every component. An undo engine still attached would record that, which fails and leaves the
			// surface half disposed.
			undoEngine?.Dispose();
			undoEngine = null;
			loader = null;
			surfaceInput = null;
			designSurface?.Dispose();
			designSurface = null;
			panel?.Dispose();
			panel = null;
		}

		public void Dispose()
		{
			DisposeSurface();
			xmlBox.Dispose();
		}

		#endregion
	}
}
