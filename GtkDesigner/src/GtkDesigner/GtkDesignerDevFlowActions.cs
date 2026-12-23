using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Gui;
using ICSharpCode.SharpDevelop.Workbench;
using ICSharpCode.SharpDevelop.Designer.Shell;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Presentation;
using ICSharpCode.SharpDevelop.Designer.Surface;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;
using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// The GTK 4 designer's automation surface. The designer is the generic contributed design view
/// (<see cref="ContributedDesignerViewContent"/>) over the GTK design host; these actions keep the od.gtk-designer.*
/// names the GTK suites drive, over the view's automation hooks, the host's verbs (the context menu's GTK commands) and
/// the host's own gtk/* methods.
/// </summary>
[DevFlowUIThread]
public static class GtkDesignerDevFlowActions
{
	[DevFlowAction("od.gtk-designer.status", Description = "Inspect the active GTK 4 designer and its real shared pads")]
	public static async Task<string> Status()
	{
		var view = await ActivateAsync(); var grid = PropertyGrid;
		return view == null ? JsonSerializer.Serialize(new { active = false }) : JsonSerializer.Serialize(new {
			active = true, status = view.Status, diagnosticText = view.DiagnosticText, loadError = view.LoadError, diagnostics = view.Diagnostics, hostLog = "", stateVersion = view.Version,
			rootId = view.RootId, elementCount = view.ElementCount, elementIds = view.ElementIds, selectedId = view.SelectedId, selectedIds = view.SelectedIds,
			hostProcessId = view.HostProcessId, hostPoolKey = view.HostPoolKey, hostSessionId = view.HostSessionId, hostDocumentId = view.HostDocumentId,
			activeHostLeases = ContributedDesignerViewContent.ActiveHostLeases, hostRecoveryCount = view.HostRecoveryCount, renderPending = view.RenderPending,
			nativeRenderer = "in-process GSK/Cairo", nativeFrame = view.HasFrame, nativeFrameFingerprint = view.FrameFingerprint,
			nativeFrameWidth = view.RenderFrameSize?.Width ?? 0, nativeFrameHeight = view.RenderFrameSize?.Height ?? 0, nativeBoundsCount = view.BoundsCount,
			canvasFrameShown = view.CanvasFrameShown, canvasDisplay = view.CanvasDisplayDiagnostic,
			toolboxItemCount = view.ToolboxItemCount, toolboxDrag = SharedToolbox.Instance.DragDiagnostic, toolboxFilterText = view.ToolboxFilterText, toolboxHosted = view.IsToolboxHosted,
			toolboxSearchHosted = (SD.Services.GetService(typeof(IToolsPadHost)) as IToolsPadHost)?.HasToolboxSearch == true, toolboxSelectedItem = view.SelectedToolboxType,
			zoomComboSelectedIndex = view.ZoomComboSelectedIndex, outlineHosted = view.IsOutlineHosted, outlineItemCount = view.ElementCount,
			toolbarItemCount = view.ToolbarItems.Count, toolbarItems = view.ToolbarItems, toolbarCapabilities = view.ToolbarCapabilities, zoom = view.Zoom, fitMeasured = view.FitMeasured,
			gridlines = view.Gridlines, previewTheme = string.IsNullOrEmpty(view.DesignTheme) ? "Light" : view.DesignTheme, canvasTheme = view.CanvasTheme,
			propertyPadSelectedType = grid?.SelectedObject?.GetType().FullName,
			propertyPadPropertyCount = grid?.Properties?.Count ?? 0, canUndo = view.EnableUndo, canRedo = view.EnableRedo, hostAlive = view.IsHostAlive,
			documentCanUndo = view.DocumentCanUndo, documentCanRedo = view.DocumentCanRedo, loadCount = 0, canvasHasKeyboardFocus = view.CanvasHasKeyboardFocus,
			verbs = view.Verbs.Select(v => v.Text).ToArray()
		});
	}

	[DevFlowAction("od.gtk-designer.screenshot", Description = "Render the active GTK designer to a PNG at its current size and zoom")]
	public static async Task<string> Screenshot(string path)
	{
		var view = await ActivateAsync();
		if (view == null)
			return JsonSerializer.Serialize(new { success = false, error = "No GTK designer is active." });
		var visual = view.Control as FrameworkElement;
		if (visual == null)
			return JsonSerializer.Serialize(new { success = false, error = "The GTK designer has no visual tree to capture." });
		// Layout has to be flushed first: after an insert, a zoom or a rehost, ActualWidth is still the
		// previous pass's value and the bitmap would be captured at the stale size.
		visual.UpdateLayout();
		var width = (int)Math.Ceiling(visual.ActualWidth);
		var height = (int)Math.Ceiling(visual.ActualHeight);
		if (width <= 0 || height <= 0)
			return JsonSerializer.Serialize(new {
				success = false,
				error = "The GTK designer has not been laid out yet (size " + visual.ActualWidth + "x" + visual.ActualHeight + ")."
			});
		var full = Environment.ExpandEnvironmentVariables(path);
		// The composed canvas is what we want, but WPF's imaging stack is not available on every host
		// this runs on - LibreWPF on macOS has no native encoder and PngBitmapEncoder throws
		// DllNotFoundException. Falling back to the GTK host's own PNG still answers the question the
		// capture exists for: that image is exactly what GTK rendered, so if it is undistorted, whatever
		// looks wrong is the canvas placing it rather than GTK producing it. The source is reported so the
		// two are never confused.
		var fallback = view.RenderFramePng();
		if (fallback != null) {
			try {
				var probe = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
				probe.Render(visual);
				var composedEncoder = new PngBitmapEncoder();
				composedEncoder.Frames.Add(BitmapFrame.Create(probe));
				using (var composed = System.IO.File.Create(full)) composedEncoder.Save(composed);
				return JsonSerializer.Serialize(new { success = true, source = "wpf-visual", path = full, width, height });
			} catch (Exception ex) when (ex is DllNotFoundException or NotSupportedException or TypeInitializationException) {
				System.IO.File.WriteAllBytes(full, fallback);
				var declared = view.RenderFrameSize;
				return JsonSerializer.Serialize(new {
					success = true, source = "gtk-host-frame", path = full,
					frameWidth = declared?.Width, frameHeight = declared?.Height,
					note = "WPF imaging unavailable on this host (" + ex.GetType().Name + "); wrote GTK's own render instead. "
						+ "This is the design content only, without the canvas chrome, so it shows what GTK produced."
				});
			}
		}
		// No host frame to fall back on either, so the composed canvas is the only thing left to try.
		var target = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
		target.Render(visual);
		var encoder = new PngBitmapEncoder();
		encoder.Frames.Add(BitmapFrame.Create(target));
		var directory = System.IO.Path.GetDirectoryName(full);
		if (!string.IsNullOrEmpty(directory))
			System.IO.Directory.CreateDirectory(directory);
		using (var stream = System.IO.File.Create(full))
			encoder.Save(stream);
		return JsonSerializer.Serialize(new { success = true, source = "wpf-visual", path = full, width, height });
	}

	[DevFlowAction("od.gtk-designer.select", Description = "Select a GtkBuilder object and populate the real Properties pad")]
	public static async Task<string> Select(string id) { var view = await ActivateAsync(); var ok = view?.SelectElement(id) == true; return JsonSerializer.Serialize(new { success = ok, selectedId = view?.SelectedId, propertyPadSelectedType = PropertyGrid?.SelectedObject?.GetType().FullName }); }

	[DevFlowAction("od.gtk-designer.context-commands", Description = "List the GTK design surface context menu's commands (header path, command, enabled) as opening the menu would evaluate them")]
	public static async Task<string> GetContextCommands()
	{
		var view = await ActivateAsync();
		return view == null ? DesignerDevFlowResults.Failure("GTK designer is not active")
			: JsonSerializer.Serialize(new { success = true, commands = view.DescribeContextCommands().Select(entry => new { header = entry.Header, command = VerbName(entry.Header) ?? entry.Command, enabled = entry.Enabled }) });
	}

	[DevFlowAction("od.gtk-designer.multi-select", Description = "Replace the GTK designer selection set; first id is primary")]
	public static async Task<string> MultiSelect(string ids) { var view = await ActivateAsync(); var list = ids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); var ok = view?.SelectElements(list) == true; return DesignerDevFlowResults.Selection(ok, view?.SelectedIds); }

	[DevFlowAction("od.gtk-designer.surface-geometry", Description = "Report the shared design surface geometry (rendered native frame, selection outline, handle and the scroll viewport) in screen coordinates")]
	public static async Task<string> GetSurfaceGeometry()
	{
		var view = await ActivateAsync();
		return view == null ? JsonSerializer.Serialize(new { available = false }) : JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ToJson(view.SurfaceGeometry()));
	}

	[DevFlowAction("od.gtk-designer.bounds", Description = "Get GTK-native layout bounds for a GtkBuilder object")]
	public static async Task<string> Bounds(string id) { var view = await ActivateAsync(); var node = view?.FindById(id); return JsonSerializer.Serialize(new { success = node?.Width > 0 && node.Height > 0, id, x = node?.X ?? 0, y = node?.Y ?? 0, width = node?.Width ?? 0, height = node?.Height ?? 0 }); }

	[DevFlowAction("od.gtk-designer.hit-test", Description = "Select using the child GTK-native layout hit-test")]
	public static async Task<string> HitTest(double x, double y) { var view = await ActivateAsync(); var ok = view?.HitTest(x, y) == true; return JsonSerializer.Serialize(new { success = ok, selectedId = view?.SelectedId }); }

	[DevFlowAction("od.gtk-designer.toolbox.insert", Description = "Insert a GTK 4 control from the real Tools catalogue")]
	public static async Task<string> Insert(string className) { var view = await ActivateAsync(); var ok = view != null && view.IsToolboxType(className) && await view.AddByTypeAsync(className); return JsonSerializer.Serialize(new { success = ok, elementCount = view?.ElementCount ?? 0, selectedId = view?.SelectedId, diagnostic = view?.DiagnosticText }); }

	[DevFlowAction("od.gtk-designer.toolbox.filter", Description = "Filter the GTK Toolbox using the common catalogue semantics")]
	public static async Task<string> FilterToolbox(string text) { var view = await ActivateAsync(); view?.FilterToolbox(text); return DesignerDevFlowResults.ToolboxFilter(view != null, view?.ToolboxFilterText, view?.ToolboxItemCount ?? 0, view?.SelectedToolboxType); }

	[DevFlowAction("od.gtk-designer.properties.edit", Description = "Edit through the real shared Properties pad PropertyItem")]
	public static async Task<string> EditProperty(string propertyName, string value)
	{
		var view = await ActivateAsync(); var grid = PropertyGrid; if (view == null || grid?.SelectedObject == null) return DesignerDevFlowResults.Failure("GTK selection is not bound to the shared Properties pad");
		var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(p => string.Equals(p.PropertyName, propertyName, StringComparison.OrdinalIgnoreCase));
		if (item == null) return JsonSerializer.Serialize(new { success = false, error = "Property not found", propertyNames = grid.Properties?.OfType<PropertyItem>().Select(p => p.PropertyName).ToArray() });
		item.Value = value; await view.WhenIdleAsync(); return JsonSerializer.Serialize(new { success = true, selectedIds = view.SelectedIds, primarySelectedId = view.SelectedId, propertyName, after = item.Value?.ToString() });
	}

	[DevFlowAction("od.gtk-designer.properties.edit-items", Description = "Click the real \"…\" button of a list row ($items, $styleClasses) and apply an edit script to the collection dialog's model: ';'-separated add:<afterIndex>:<text>, remove:<i>, up:<i>, down:<i>, rename:<i>:<text>, or 'cancel'")]
	public static async Task<string> EditItemsThroughPropertiesPad(string propertyName, string script)
	{
		var view = await ActivateAsync(); var grid = PropertyGrid;
		if (view == null || grid?.SelectedObject is not ContributedDesignerPropertyAdapter)
			return DesignerDevFlowResults.Failure("Properties pad has no selected GTK design item");
		var item = grid.Properties?.OfType<PropertyItem>().FirstOrDefault(candidate => string.Equals(candidate.PropertyName, propertyName, StringComparison.OrdinalIgnoreCase));
		var button = (item?.Editor as DockPanel)?.Children.OfType<Button>().FirstOrDefault(candidate => candidate.Name == ContributedItemsCollectionEditor.EditButtonName);
		if (button == null || !button.IsEnabled)
			return DesignerDevFlowResults.Failure("Properties pad did not render an enabled items editor button: " + propertyName);
		var result = CollectionItemsEditing.RunScriptedEdit(button, script);
		await view.WhenIdleAsync();
		return result.Success
			? JsonSerializer.Serialize(new { success = true, selectedId = view.SelectedId, before = result.Before, after = result.After, committed = result.Committed })
			: DesignerDevFlowResults.Failure(result.Error ?? "Items edit failed");
	}

	[DevFlowAction("od.gtk-designer.properties.describe", Description = "Describe the selected object's Properties-pad items: descriptor name, display name, GTK category, .NET editor type, enum choices and whether Reset is available - the GIR-typed property contract")]
	public static async Task<string> DescribeProperties()
	{
		var view = await ActivateAsync(); var selected = PropertyGrid?.SelectedObject;
		if (view == null || selected == null) return DesignerDevFlowResults.Failure("GTK selection is not bound to the shared Properties pad");
		var items = TypeDescriptor.GetProperties(selected).Cast<PropertyDescriptor>().Select(p => {
			var converter = p.Converter; var context = new DescriptorContext(selected, p);
			var choices = converter != null && converter.GetStandardValuesSupported(context) ? converter.GetStandardValues(context)?.Cast<object>().Select(v => v.ToString()).ToArray() : null;
			return new { name = p.Name, displayName = p.DisplayName, category = p.Category, description = p.Description, type = (Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType).Name, readOnly = p.IsReadOnly,
				choices, exclusive = choices != null && converter!.GetStandardValuesExclusive(context), canReset = p.CanResetValue(selected), value = p.GetValue(selected)?.ToString() };
		}).ToArray();
		return JsonSerializer.Serialize(new { success = true, selectedId = view.SelectedId, count = items.Length, items });
	}

	[DevFlowAction("od.gtk-designer.properties.reset", Description = "Reset a property through the selected Properties-pad descriptor (removes it from the .ui so GTK's default applies)")]
	public static async Task<string> ResetProperty(string propertyName)
	{
		var view = await ActivateAsync(); var selected = PropertyGrid?.SelectedObject;
		var descriptor = selected == null ? null : TypeDescriptor.GetProperties(selected).Find(propertyName, true);
		if (view == null || descriptor == null) return DesignerDevFlowResults.Failure("Property not found: " + propertyName);
		if (!descriptor.CanResetValue(selected!)) return JsonSerializer.Serialize(new { success = false, error = "Property cannot be reset (not set in the file?)", propertyName });
		descriptor.ResetValue(selected!);
		await view.WhenIdleAsync();
		return JsonSerializer.Serialize(new { success = true, propertyName, selectedId = view.SelectedId });
	}

	sealed class DescriptorContext(object instance, PropertyDescriptor descriptor) : ITypeDescriptorContext
	{
		public IContainer? Container => null; public object? Instance => instance; public PropertyDescriptor? PropertyDescriptor => descriptor;
		public object? GetService(Type serviceType) => null; public bool OnComponentChanging() => true; public void OnComponentChanged() { }
	}

	[DevFlowAction("od.gtk-designer.drop-plan", Description = "Where a toolbox drop at this design point would go (container, box index or grid cell, and the indicator rectangle drawn while dragging)")]
	public static async Task<string> DropPlan(double x, double y, string className = "GtkButton")
	{
		var view = await ActivateAsync(); var plan = view == null ? null : await view.PlanDropAtAsync(className, x, y);
		var indicator = plan?.Indicator is { Length: 4 } r ? new { x = r[0], y = r[1], width = r[2], height = r[3] } : null;
		return JsonSerializer.Serialize(new { success = plan != null && !string.IsNullOrEmpty(plan.ContainerId), containerId = plan?.ContainerId, index = plan?.Index, column = plan?.Cell?.Column, row = plan?.Cell?.Row, indicator });
	}

	[DevFlowAction("od.gtk-designer.toolbox.drop-at", Description = "Drop a GTK toolbox item at a design point through the same planned insertion a real canvas drop performs")]
	public static async Task<string> DropAt(string className, double x, double y)
	{
		var view = await ActivateAsync(); var plan = view == null ? null : await view.PlanDropAtAsync(className, x, y);
		var ok = view != null && view.IsToolboxType(className) && await view.DropAtAsync(className, x, y);
		return JsonSerializer.Serialize(new { success = ok, containerId = plan?.ContainerId, selectedId = view?.SelectedId, elementCount = view?.ElementCount ?? 0 });
	}

	[DevFlowAction("od.gtk-designer.delete", Description = "Delete the selected GTK object")]
	public static async Task<string> Delete() { var view = await ActivateAsync(); var success = view != null && await view.DeleteSelectedAsync(); return JsonSerializer.Serialize(new { success, elementCount = view?.ElementCount ?? 0 }); }

	/// <summary>The automation name of a wrap verb's menu text (the inverse of <see cref="VerbText"/>), or null.</summary>
	static string? VerbName(string header) => header == "Unwrap" ? "unwrap" : header.StartsWith("Wrap/", StringComparison.Ordinal) ? "wrap-" + header.Substring("Wrap/".Length) : null;

	/// <summary>The context menu's GTK commands are the host's verbs; the automation names map onto their menu text.</summary>
	static string? VerbText(string command)
	{
		static string Title(string value) => char.ToUpperInvariant(value[0]) + value.Substring(1);
		var parts = command.Split('-');
		return command switch {
			"unwrap" => "Unwrap",
			"grid-insert-row" => "Grid/Insert row above",
			"grid-insert-column" => "Grid/Insert column left",
			"grid-delete-row" => "Grid/Delete row",
			"grid-delete-column" => "Grid/Delete column",
			_ when command.StartsWith("wrap-", StringComparison.Ordinal) => "Wrap/" + command.Substring("wrap-".Length),
			_ when parts is ["align", "h" or "v", var value] && value.Length > 0 => $"Align/{(parts[1] == "h" ? "Horizontal" : "Vertical")}: {Title(value)}",
			_ when parts is ["span", "column" or "row", "more" or "less"] => $"Grid/{Title(parts[1])} span {(parts[2] == "more" ? "+1" : "-1")}",
			_ => null,
		};
	}

	[DevFlowAction("od.gtk-designer.clipboard", Description = "Run the design surface's cut|copy|paste|duplicate|move-first|move-earlier|move-later|move-last|unwrap|paste-here|align-<h|v>-<fill|start|center|end>|span-<column|row>-<more|less>|grid-insert-row|grid-insert-column|grid-delete-row|grid-delete-column|wrap-<GtkClass> command on the selection, as its context menu does")]
	public static async Task<string> Clipboard(string command)
	{
		var view = await ActivateAsync();
		var ok = view != null && (VerbText(command) is { } verb ? await view.InvokeVerbByTextAsync(verb) : await view.RunEditCommandAsync(command));
		return JsonSerializer.Serialize(new { success = ok, selectedIds = view?.SelectedIds ?? Array.Empty<string>(), elementCount = view?.ElementCount ?? 0 });
	}

	[DevFlowAction("od.gtk-designer.signal.set", Description = "Set a GtkBuilder signal handler on the selected object")]
	public static async Task<string> SetSignal(string signalName, string handlerName)
	{
		var view = await ActivateAsync(); var id = view?.SelectedId ?? "";
		var ok = view != null && id.Length > 0 && await view.SetElementEventAsync(id, signalName, handlerName) && view.SelectElement(id);
		return JsonSerializer.Serialize(new { success = ok, selectedId = view?.SelectedId });
	}

	[DevFlowAction("od.gtk-designer.notebook-action.add", Description = "Add a GTK notebook action-start or action-end widget to the selected GtkNotebook")]
	public static async Task<string> AddNotebookAction(bool atEnd, string className = "GtkButton")
	{
		var view = await ActivateAsync();
		var ok = view?.FindById(view.SelectedId) is { Type: "GtkNotebook" } notebook
			&& await view.MutateHostAsync("gtk/add-notebook-action", new Dictionary<string, object?> { ["notebookId"] = notebook.Id, ["className"] = className, ["atEnd"] = atEnd });
		return JsonSerializer.Serialize(new { success = ok, selectedId = view?.SelectedId });
	}

	[DevFlowAction("od.gtk-designer.properties.event.bind", Description = "Bind a GTK signal through the selected Properties-pad adapter")]
	public static async Task<string> BindEvent(string eventName) { var view = await ActivateAsync(); var selected = PropertyGrid?.SelectedObject; var exists = selected != null && TypeDescriptor.GetEvents(selected).Find(eventName, false) != null; if (exists && selected is IEventBindingHost host) host.BindEvent(eventName); if (view != null) await view.WhenIdleAsync(); return JsonSerializer.Serialize(new { success = exists && selected is IEventBindingHost, eventName, selectedId = view?.SelectedId }); }

	// The selected element's GTK list-model facts, read from the host (gtk/*), and their edits as one undo step each.
	static async Task<T?> QueryAsync<T>(string method) { var view = await ActivateAsync(); return view == null || view.SelectedId.Length == 0 ? default : await view.QueryHostAsync<T>(method, new Dictionary<string, object?> { ["elementId"] = view.SelectedId }); }
	static async Task<bool> EditAsync(string method, string name, object? value) { var view = await ActivateAsync(); return view != null && view.SelectedId.Length > 0 && await view.MutateHostAsync(method, new Dictionary<string, object?> { ["elementId"] = view.SelectedId, [name] = value }); }

	[DevFlowAction("od.gtk-designer.factory-template", Description = "Read the selected list/grid/column view's GtkBuilderListItemFactory bytes (the cell template)")]
	public static async Task<string> GetFactoryTemplate() { var template = await QueryAsync<string>("gtk/factory-template"); return JsonSerializer.Serialize(new { success = template != null, template }); }
	[DevFlowAction("od.gtk-designer.factory-template.set", Description = "Replace the selected list/grid/column view's factory template as one undo step; invalid XML is refused")]
	public static async Task<string> SetFactoryTemplate(string template) { var ok = await EditAsync("gtk/set-factory-template", "template", template); return JsonSerializer.Serialize(new { success = ok, template = await QueryAsync<string>("gtk/factory-template") }); }
	[DevFlowAction("od.gtk-designer.factory-class", Description = "The class of the selected list view, grid view or column's inline list-item factory, or null")]
	public static async Task<string> GetFactoryClass() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, factoryClass = await QueryAsync<string>("gtk/factory-class") });
	[DevFlowAction("od.gtk-designer.factory-class.set", Description = "Switch the selected list view, grid view or column's list-item factory to a builder, signal or registered custom GtkListItemFactory GType as one undo step; the signal factory's setup/bind stubs are generated")]
	public static async Task<string> SetFactoryClass(string factoryClass) { var ok = await EditAsync("gtk/set-factory-class", "factoryClass", factoryClass); return JsonSerializer.Serialize(new { success = ok, factoryClass = await QueryAsync<string>("gtk/factory-class") }); }
	[DevFlowAction("od.gtk-designer.column-sortable", Description = "Whether the selected GtkColumnViewColumn has a sorter (null when it is not a column of a column view)")]
	public static async Task<string> GetColumnSortable() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, sortable = await QueryAsync<bool?>("gtk/column-sortable") });
	[DevFlowAction("od.gtk-designer.column-sortable.set", Description = "Make the selected GtkColumnViewColumn sortable (a string sorter, plus a sort model driven by the view's sorter when needed) or not, as one undo step; a refusal returns success=false and shows under the canvas")]
	public static async Task<string> SetColumnSortable(bool sortable) { var ok = await EditAsync("gtk/set-column-sortable", "sortable", sortable); return JsonSerializer.Serialize(new { success = ok, sortable = await QueryAsync<bool?>("gtk/column-sortable") }); }
	[DevFlowAction("od.gtk-designer.model-data", Description = "The class of the selected list view's innermost inline data model (GtkStringList, GListStore, ...), or null")]
	public static async Task<string> GetModelData() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, modelData = await QueryAsync<string>("gtk/model-data") });
	[DevFlowAction("od.gtk-designer.model-data.set", Description = "Switch the selected list view's inline data model to GtkStringList or GListStore as one undo step (the string items are dropped when going to a store); a refusal returns success=false and shows under the canvas")]
	public static async Task<string> SetModelData(string modelClass) { var ok = await EditAsync("gtk/set-model-data", "modelClass", modelClass); return JsonSerializer.Serialize(new { success = ok, modelData = await QueryAsync<string>("gtk/model-data") }); }
	[DevFlowAction("od.gtk-designer.item-type", Description = "The item-type of the selected GListStore (or of the store a selected list view ends in): empty when unset, null when there is no store")]
	public static async Task<string> GetItemType() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, itemType = await QueryAsync<string>("gtk/item-type") });
	[DevFlowAction("od.gtk-designer.item-type.set", Description = "Set the selected GListStore's item-type to a GType name (empty removes it) as one undo step; a refusal returns success=false and shows under the canvas")]
	public static async Task<string> SetItemType(string typeName) { var ok = await EditAsync("gtk/set-item-type", "typeName", (typeName ?? "").Trim()); return JsonSerializer.Serialize(new { success = ok, itemType = await QueryAsync<string>("gtk/item-type") }); }
	[DevFlowAction("od.gtk-designer.item-property", Description = "The selected non-string list's property used by its builder factory, sorter and filter, or null until chosen")]
	public static async Task<string> GetItemProperty() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, itemProperty = await QueryAsync<string>("gtk/item-property") });
	[DevFlowAction("od.gtk-designer.item-property.set", Description = "Set the selected GListStore object's displayed/sorted/filtered property as one undo step")]
	public static async Task<string> SetItemProperty(string propertyName) { var ok = await EditAsync("gtk/set-item-property", "propertyName", propertyName ?? ""); return JsonSerializer.Serialize(new { success = ok, itemProperty = await QueryAsync<string>("gtk/item-property") }); }
	[DevFlowAction("od.gtk-designer.model-chain", Description = "Read the selected list/grid/column view's model chain, outermost first (selection, sort, filter, data)")]
	public static async Task<string> GetModelChain() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, chain = await QueryAsync<List<string>>("gtk/model-chain") });
	[DevFlowAction("od.gtk-designer.model-wrapper.set", Description = "Add (add=true) or remove the selected list/grid/column view's 'sort' or 'filter' model as one undo step; a refusal returns success=false and shows under the canvas")]
	public static async Task<string> SetModelWrapper(string kind, bool add)
	{
		var view = await ActivateAsync();
		var ok = view != null && view.SelectedId.Length > 0 && await view.MutateHostAsync("gtk/set-model-wrapper", new Dictionary<string, object?> { ["elementId"] = view.SelectedId, ["kind"] = kind, ["add"] = add });
		return JsonSerializer.Serialize(new { success = ok, chain = await QueryAsync<List<string>>("gtk/model-chain") });
	}
	[DevFlowAction("od.gtk-designer.selection-model", Description = "Read the selected list/grid/column view's selection model class (GtkNoSelection, GtkSingleSelection or GtkMultiSelection), or null")]
	public static async Task<string> GetSelectionModel() => JsonSerializer.Serialize(new { success = await ActivateAsync() != null, selectionModel = await QueryAsync<string>("gtk/selection-model") });
	[DevFlowAction("od.gtk-designer.selection-model.set", Description = "Set the selected list/grid/column view's selection model (one undo step); a model that is not a selection model is wrapped")]
	public static async Task<string> SetSelectionModel(string selectionClass) { var ok = await EditAsync("gtk/set-selection-model", "selectionClass", selectionClass); return JsonSerializer.Serialize(new { success = ok, selectionModel = await QueryAsync<string>("gtk/selection-model") }); }
	[DevFlowAction("od.gtk-designer.menu-items", Description = "Read the selected popover/menu button's top-level menu items as the shared item/section/submenu tree")]
	public static async Task<string> GetMenuItems() { var items = await QueryAsync<List<DesignerMenuNode>>("gtk/menu-items"); return JsonSerializer.Serialize(new { success = items != null, items }); }
	[DevFlowAction("od.gtk-designer.menu-items.set", Description = "Replace the selected popover/menu button's menu from the shared outline (one undo step): 'label=action' items, '[section] label' and '[submenu] label' with their entries indented two spaces below; ';' or a newline separates lines")]
	public static async Task<string> SetMenuItems(string items)
	{
		var before = await QueryAsync<List<DesignerMenuNode>>("gtk/menu-items") ?? new List<DesignerMenuNode>();
		var parsed = DesignerMenuOutline.Parse((items ?? "").Replace(';', '\n'), before, out var error);
		var ok = parsed != null && await EditAsync("gtk/set-menu-items", "items", parsed.ToList());
		return JsonSerializer.Serialize(new { success = ok, error, items = await QueryAsync<List<DesignerMenuNode>>("gtk/menu-items") });
	}

	[DevFlowAction("od.gtk-designer.reorder", Description = "Move the selected GTK child within its parent")]
	public static async Task<string> Reorder(int delta) { var view = await ActivateAsync(); return JsonSerializer.Serialize(new { success = (view != null && await view.ReorderSelectionAsync(delta)), selectedId = view?.SelectedId }); }
	[DevFlowAction("od.gtk-designer.pointer-reorder", Description = "Exercise the native-bounds pointer reorder mapping between sibling objects")]
	public static async Task<string> PointerReorder(string sourceId, string targetId) { var view = await ActivateAsync(); return JsonSerializer.Serialize(new { success = (view != null && await view.ReorderToAsync(sourceId, targetId)), selectedId = view?.SelectedId }); }
	[DevFlowAction("od.gtk-designer.undo", Description = "Undo a GTK designer source edit")]
	public static async Task<string> Undo() { var view = await ActivateAsync(); if (view != null) await view.UndoAsync(); return await Status(); }
	[DevFlowAction("od.gtk-designer.redo", Description = "Redo a GTK designer source edit")]
	public static async Task<string> Redo() { var view = await ActivateAsync(); if (view != null) await view.RedoAsync(); return await Status(); }

	[DevFlowAction("od.gtk-designer.properties.event.set", Description = "Set (or clear, with an empty handler) a GTK signal handler through the selected Properties-pad adapter; returns the handler the pad then shows")]
	public static async Task<string> SetPropertiesEvent(string eventName, string handlerName)
	{
		var view = await ActivateAsync(); var source = PropertyGrid?.SelectedObject as IPropertyGridEventSource;
		source?.SetEventHandler(eventName, handlerName ?? "");
		if (view != null) await view.WhenIdleAsync();
		return JsonSerializer.Serialize(new { success = source != null, eventName, handler = source?.GetEventHandler(eventName), selectedId = view?.SelectedId });
	}

	[DevFlowAction("od.gtk-designer.refresh", Description = "Redraw the current GTK design preview without changing source-model history")]
	public static async Task<string> Refresh() { var view = await ActivateAsync(); view?.RefreshDesign(); return JsonSerializer.Serialize(new { success = view != null, hostProcessId = view?.HostProcessId ?? 0 }); }
	[DevFlowAction("od.gtk-designer.restart-host", Description = "Restart the isolated GTK designer host")]
	public static async Task<string> RestartHost() { var view = await ActivateAsync(); var oldPid = view?.HostProcessId ?? 0; if (view != null) await view.RestartHostAsync(); return DesignerDevFlowResults.HostRestart(view != null, oldPid, view?.HostProcessId ?? 0); }
	[DevFlowAction("od.gtk-designer.terminate-host", Description = "Terminate the shared GTK host, as a crash would, to verify automatic recovery")]
	public static async Task<string> TerminateHost() { var view = await ActivateAsync(); var oldPid = view?.HostProcessId ?? 0; view?.TerminateHost(); return JsonSerializer.Serialize(new { success = view != null, oldHostProcessId = oldPid }); }
	[DevFlowAction("od.gtk-designer.show-source", Description = "Switch from the GTK designer to its source document")]
	public static async Task<string> ShowSource() { var view = await ActivateAsync(); view?.ShowSource(); return JsonSerializer.Serialize(new { success = view != null }); }
	[DevFlowAction("od.gtk-designer.zoom", Description = "Set the common designer toolbar zoom")]
	public static async Task<string> Zoom(double value) { var view = await ActivateAsync(); if (view != null) view.Zoom = value; return JsonSerializer.Serialize(new { success = view != null, zoom = view?.Zoom ?? 0 }); }
	[DevFlowAction("od.gtk-designer.fit", Description = "Fit the GTK design using the common canvas toolbar behavior")]
	public static async Task<string> Fit() { var view = await ActivateAsync(); view?.FitDesign(); return JsonSerializer.Serialize(new { success = view != null, zoom = view?.Zoom ?? 0, measured = view?.FitMeasured ?? false }); }
	[DevFlowAction("od.gtk-designer.theme", Description = "Set the GTK preview-only Light or Dark theme")]
	public static async Task<string> Theme(string theme) { var view = await ActivateAsync(); var ok = (view != null && await view.RequestThemeAsync(theme)); return JsonSerializer.Serialize(new { success = ok, theme }); }
	[DevFlowAction("od.gtk-designer.gridlines", Description = "Toggle GTK design-space gridlines")]
	public static async Task<string> Gridlines(bool enabled) { var view = await ActivateAsync(); view?.ShowGridlines(enabled); return JsonSerializer.Serialize(new { success = view != null, gridlines = view?.Gridlines ?? false }); }

	// Real screen bounds for a Toolbox row / a rendered design-surface target, so a test can drive a real synthetic
	// mouse press/drag/release (od.ui/actions) from the toolbox row to the rendered target.
	[DevFlowAction("od.gtk-designer.toolbox.query-item-bounds", Description = "Get the real on-screen bounds of a GTK Toolbox row for a given control type, for driving a synthetic mouse drag")]
	public static async Task<string> QueryToolboxItemBounds(string typeName)
	{
		var view = await ActivateAsync();
		if (view == null) return JsonSerializer.Serialize(new { success = false, error = "GTK designer is not loaded" });
		if (!view.IsToolboxType(typeName)) return JsonSerializer.Serialize(new { success = false, error = "Unknown toolbox item: " + typeName });
		if (view.ToolboxRow(typeName, out var error) is not { } container) return JsonSerializer.Serialize(new { success = false, error });
		return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ScreenBoundsToJson(DesignerSurfaceGeometryProbe.ScreenBoundsOf(container, container.RenderSize)));
	}

	[DevFlowAction("od.gtk-designer.query-element-screen-bounds", Description = "Get the real on-screen bounds of a rendered GtkBuilder object in the active designer's native preview, for driving a synthetic mouse drag")]
	public static async Task<string> QueryElementScreenBounds(string id)
	{
		var view = await ActivateAsync();
		if (view == null) return JsonSerializer.Serialize(new { success = false, error = "GTK designer is not loaded" });
		if (view.ScreenBoundsOf(id) is not { } bounds) return JsonSerializer.Serialize(new { success = false, error = "No rendered native target for: " + id });
		return JsonSerializer.Serialize(DesignerSurfaceGeometryProbe.ScreenBoundsToJson(bounds));
	}

	static PropertyGrid? PropertyGrid => (SD.Services.GetService(typeof(IPropertyPadHost)) as IPropertyPadHost)?.Grid;

	static bool IsGtk(IViewContent? view) => view is ContributedDesignerViewContent { Descriptor.Id: GtkDesignerExtension.DesignerId };

	/// <summary>The designer, once its document has loaded and earlier edits have ended.</summary>
	static async Task<ContributedDesignerViewContent?> ActivateAsync()
	{
		var view = FindAndActivate();
		if (view != null) await view.WhenIdleAsync();
		return view;
	}

	/// <summary>The GTK designer, brought to the front: the active view, the design view of the active document, or
	/// the first open one (another document - e.g. the behavior file a signal binding opened - may be in front).</summary>
	static ContributedDesignerViewContent? FindAndActivate()
	{
		var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
		var designer = window?.ViewContents.FirstOrDefault(IsGtk) as ContributedDesignerViewContent;
		if (designer == null) {
			designer = SD.Workbench.ViewContentCollection.FirstOrDefault(IsGtk) as ContributedDesignerViewContent;
			window = designer?.WorkbenchWindow;
			window?.SelectWindow();
		}
		if (designer == null || window == null) return null;
		for (var i = 0; i < window.ViewContents.Count; i++)
			if (ReferenceEquals(window.ViewContents[i], designer)) { if (!ReferenceEquals(window.ActiveViewContent, designer)) window.SwitchView(i); break; }
		return designer;
	}
}
