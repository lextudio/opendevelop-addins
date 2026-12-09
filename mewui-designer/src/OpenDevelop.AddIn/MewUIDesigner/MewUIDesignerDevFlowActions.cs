using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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

namespace ICSharpCode.MewUIDesigner;

/// <summary>
/// The MewUI designer's automation surface. The designer is the generic contributed design view
/// (<see cref="ContributedDesignerViewContent"/>) over the MewUI design host; these actions keep the od.mewui-designer.*
/// names the MewUI suite drives, over the view's automation hooks and the host's verbs (the context menu's MewUI commands).
/// </summary>
[DevFlowUIThread]
public static class MewUIDesignerDevFlowActions
{
	[DevFlowAction("od.mewui-designer.status", Description = "Inspect the active MewUI C# visual designer")]
	public static string Status()
	{
		var view = Activate();
		var grid = PropertyGrid;
		return view == null ? JsonSerializer.Serialize(new { active = false }) : JsonSerializer.Serialize(new {
			active = true, status = view.Status, diagnosticText = view.DiagnosticText, windowClassName = WindowClassName(view), elementCount = view.ElementCount,
			selectedName = SelectedName(view), selectedIds = view.SelectedIds, hostProcessId = view.HostProcessId, hostPoolKey = view.HostPoolKey, hostSessionId = view.HostSessionId,
			hostDocumentId = view.HostDocumentId, activeHostLeases = ContributedDesignerViewContent.ActiveHostLeases, hostRecoveryCount = view.HostRecoveryCount,
			canUndo = view.EnableUndo, canRedo = view.EnableRedo,
			toolboxItemCount = view.ToolboxItemCount, toolboxDrag = SharedToolbox.Instance.DragDiagnostic, toolboxFilterText = view.ToolboxFilterText,
			toolboxSelectedItem = view.SelectedToolboxType, toolboxHosted = view.IsToolboxHosted,
			toolboxSearchHosted = (SD.Services.GetService(typeof(IToolsPadHost)) as IToolsPadHost)?.HasToolboxSearch == true,
			zoomComboSelectedIndex = view.ZoomComboSelectedIndex, outlineHosted = view.IsOutlineHosted, outlineItemCount = view.ElementCount,
			propertyPadSelectedType = grid?.SelectedObject?.GetType().FullName, propertyPadPropertyCount = grid?.Properties?.Count ?? 0,
			hasNativeFrame = view.HasFrame, nativeFrameWidth = view.FrameSize?.Width ?? 0, nativeFrameHeight = view.FrameSize?.Height ?? 0, nativeBoundsCount = view.BoundsCount,
			diagnostics = view.Diagnostics, toolbarItemCount = view.ToolbarItems.Count, toolbarItems = view.ToolbarItems, toolbarCapabilities = view.ToolbarCapabilities,
			zoom = view.Zoom, fitMeasured = view.FitMeasured, gridlines = view.Gridlines, showNames = view.ShowNames,
			isDirty = view.PrimaryFile?.IsDirty == true, hostLogTail = "", verbs = view.Verbs.Select(v => v.Text).ToArray()
		});
	}

	[DevFlowAction("od.mewui-designer.select", Description = "Select a MewUI element by generated field name")]
	public static string Select(string name)
	{
		var view = Activate();
		var ok = view?.SelectElement(name) == true;
		return JsonSerializer.Serialize(new { success = ok, selectedName = view == null ? null : SelectedName(view), propertyPadSelectedType = PropertyGrid?.SelectedObject?.GetType().FullName });
	}

	[DevFlowAction("od.mewui-designer.context-commands", Description = "List the MewUI design surface context menu's commands (header path, command, enabled) as opening the menu would evaluate them")]
	public static string GetContextCommands()
	{
		var view = Activate();
		return view == null ? DesignerDevFlowResults.Failure("MewUI designer is not active")
			: JsonSerializer.Serialize(new { success = true, commands = view.DescribeContextCommands().Select(entry => new { header = entry.Header, command = entry.Command, enabled = entry.Enabled }) });
	}

	[DevFlowAction("od.mewui-designer.multi-select", Description = "Replace the MewUI designer selection set; first name is primary")]
	public static string MultiSelect(string names)
	{
		var view = Activate();
		var list = names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		var ok = view?.SelectElements(list) == true;
		return DesignerDevFlowResults.Selection(ok, view?.SelectedIds);
	}

	[DevFlowAction("od.mewui-designer.toolbox.insert", Description = "Insert a MewUI control into the selected container")]
	public static string Insert(string controlName)
	{
		var view = Activate();
		return JsonSerializer.Serialize(new { success = view?.AddByType(controlName) == true, elementCount = view?.ElementCount ?? 0 });
	}

	[DevFlowAction("od.mewui-designer.toolbox.filter", Description = "Filter the MewUI Toolbox using the common catalogue semantics")]
	public static string FilterToolbox(string text)
	{
		var view = Activate();
		view?.FilterToolbox(text);
		return DesignerDevFlowResults.ToolboxFilter(view != null, view?.ToolboxFilterText, view?.ToolboxItemCount ?? 0, view?.SelectedToolboxType);
	}

	[DevFlowAction("od.mewui-designer.set-property", Description = "Set a source-backed property on the selected MewUI element")]
	public static string SetProperty(string name, string value)
	{
		var view = Activate();
		// "$name" is the identity row's old name; the generic view's is "$id".
		var ok = view != null && view.SelectedId.Length > 0 && view.SetElementProperty(view.SelectedId, name == "$name" ? "$id" : name, value);
		return JsonSerializer.Serialize(new { success = ok });
	}

	[DevFlowAction("od.mewui-designer.properties.event.bind", Description = "Bind a MewUI event through the selected Properties-pad adapter")]
	public static string BindEvent(string eventName)
	{
		var view = Activate();
		var selected = PropertyGrid?.SelectedObject;
		var exists = selected != null && TypeDescriptor.GetEvents(selected).Find(eventName, false) != null;
		if (exists && selected is IEventBindingHost host) host.BindEvent(eventName);
		return JsonSerializer.Serialize(new { success = exists && selected is IEventBindingHost, eventName, selectedName = view == null ? null : SelectedName(view),
			handlerNavigated = MewUICodeBehindProvider.LastHandlerNavigated });
	}

	[DevFlowAction("od.mewui-designer.properties.edit", Description = "Edit a common property through the real shared Properties pad")]
	public static string EditProperty(string propertyName, string value)
	{
		var view = Activate(); var grid = PropertyGrid;
		if (view == null || grid?.SelectedObject == null) return DesignerDevFlowResults.Failure("MewUI selection is not bound to the Properties pad");
		var item = FindPropertyItem(grid, propertyName);
		if (item == null) return JsonSerializer.Serialize(new { success = false, error = "Property not found", propertyNames = grid.Properties?.OfType<PropertyItem>().Select(property => property.PropertyName).ToArray() });
		item.Value = value;
		// A descriptor can reject a source mutation. Read through the descriptor again rather than trusting PropertyItem's
		// optimistic assignment, so DevFlow reports the same outcome the user sees in the Properties pad.
		var after = item.PropertyDescriptor?.GetValue(grid.SelectedObject)?.ToString();
		var accepted = string.Equals(after, value, StringComparison.Ordinal);
		return JsonSerializer.Serialize(new { success = accepted, selectedIds = view.SelectedIds, propertyName, after, error = accepted ? null : "The designer rejected the property value." });
	}

	[DevFlowAction("od.mewui-designer.properties.edit-items", Description = "Click a ComboBox/ListBox Items row's real \"…\" button and apply an edit script to the collection dialog's model: ';'-separated add:<afterIndex>:<text>, remove:<i>, up:<i>, down:<i>, rename:<i>:<text>, or 'cancel'")]
	public static string EditItemsThroughPropertiesPad(string propertyName, string script)
	{
		var view = Activate(); var grid = PropertyGrid;
		if (view == null || grid?.SelectedObject is not ContributedDesignerPropertyAdapter)
			return DesignerDevFlowResults.Failure("Properties pad has no selected MewUI design item");
		var button = (FindPropertyItem(grid, propertyName)?.Editor as DockPanel)?.Children.OfType<Button>()
			.FirstOrDefault(candidate => candidate.Name == ContributedItemsCollectionEditor.EditButtonName);
		if (button == null || !button.IsEnabled)
			return DesignerDevFlowResults.Failure("Properties pad did not render an enabled items editor button: " + propertyName);
		try {
			var result = CollectionItemsEditing.RunScriptedEdit(button, script);
			return result.Success
				? JsonSerializer.Serialize(new { success = true, selectedName = SelectedName(view), before = result.Before, after = result.After, committed = result.Committed })
				: DesignerDevFlowResults.Failure(result.Error ?? "Items edit failed");
		} catch (Exception e) {
			// A cold or restarting host can fail this call transiently. Returning a failure keeps the exception off the UI
			// dispatcher, where it would shut the whole IDE down.
			return DesignerDevFlowResults.Failure("Items edit failed: " + e.GetBaseException().Message);
		}
	}

	/// <summary>A row by its source name ("Margin", "Grid.Row", "$items") or its display name ("Items").</summary>
	static PropertyItem? FindPropertyItem(PropertyGrid grid, string propertyName)
	{
		var safe = propertyName.Replace('.', '_');
		return grid.Properties?.OfType<PropertyItem>().FirstOrDefault(property => property.PropertyName == propertyName || property.PropertyName == safe
			|| string.Equals(property.DisplayName, propertyName, StringComparison.Ordinal)
			|| propertyName == "$items" && property.DisplayName == "Items");
	}

	/// <summary>The host verb a MewUI context command names: wrap-X, unwrap (the old view's spelling of them).</summary>
	static string? VerbText(string command)
		=> command == "unwrap" ? "Unwrap"
			: command.StartsWith("wrap-", StringComparison.Ordinal) ? "Wrap/" + command.Substring("wrap-".Length)
			: null;

	[DevFlowAction("od.mewui-designer.clipboard", Description = "Run the design surface's cut|copy|paste|paste-here|duplicate|move-first|move-earlier|move-later|move-last|unwrap|wrap-<Container> command on the selection, as its context menu does")]
	public static async Task<string> Clipboard(string command)
	{
		var view = Activate();
		var ok = view != null && (VerbText(command) is { } verb ? await view.InvokeVerbByTextAsync(verb) : view.RunEditCommand(command));
		return JsonSerializer.Serialize(new { success = ok, selectedIds = view?.SelectedIds ?? Array.Empty<string>(), elementCount = view?.ElementCount ?? 0 });
	}

	[DevFlowAction("od.mewui-designer.delete", Description = "Delete the selected MewUI element")]
	public static async Task<string> Delete()
	{
		var view = Activate();
		var success = view != null && await view.DeleteSelectedAsync();
		return JsonSerializer.Serialize(new { success, elementCount = view?.ElementCount ?? 0 });
	}

	[DevFlowAction("od.mewui-designer.reorder", Description = "Move the selected MewUI child within its generated Children relationship")]
	public static string Reorder(int delta)
	{
		var view = Activate();
		return JsonSerializer.Serialize(new { success = view?.ReorderSelection(delta) == true, selectedName = view == null ? null : SelectedName(view) });
	}

	[DevFlowAction("od.mewui-designer.canvas.move", Description = "Move an immediate MewUI Canvas child by design units through the designer's bounds mutation path")]
	public static string MoveCanvasChild(string id, double dx, double dy)
	{
		var view = Activate();
		return JsonSerializer.Serialize(new { success = view?.MoveElement(id, dx, dy) == true, selectedName = view == null ? null : SelectedName(view) });
	}

	[DevFlowAction("od.mewui-designer.canvas.resize", Description = "Resize an immediate MewUI Canvas child through the designer's bounds mutation path")]
	public static string ResizeCanvasChild(string id, double width, double height)
	{
		var view = Activate();
		return JsonSerializer.Serialize(new { success = view?.ResizeElement(id, width, height) == true, selectedName = view == null ? null : SelectedName(view) });
	}

	[DevFlowAction("od.mewui-designer.undo", Description = "Undo the last MewUI designer source edit")]
	public static async Task<string> Undo() { var view = Activate(); if (view != null) await view.UndoAsync(); return Status(); }

	[DevFlowAction("od.mewui-designer.redo", Description = "Redo the last MewUI designer source edit")]
	public static async Task<string> Redo() { var view = Activate(); if (view != null) await view.RedoAsync(); return Status(); }

	[DevFlowAction("od.mewui-designer.refresh", Description = "Reload the MewUI design from generated source")]
	public static string Refresh() { var view = Activate(); view?.RefreshDesign(); return JsonSerializer.Serialize(new { success = view != null, hostProcessId = view?.HostProcessId ?? 0 }); }

	[DevFlowAction("od.mewui-designer.restart-host", Description = "Restart the isolated MewUI designer host")]
	public static async Task<string> RestartHost()
	{
		var view = Activate(); var oldPid = view?.HostProcessId ?? 0;
		var ok = view != null && await view.RestartHostAsync();
		return JsonSerializer.Serialize(new { success = ok, oldHostProcessId = oldPid, hostProcessId = view?.HostProcessId ?? 0 });
	}

	[DevFlowAction("od.mewui-designer.terminate-host", Description = "Terminate the shared MewUI host to verify automatic recovery")]
	public static string TerminateHost()
	{
		var view = Activate(); var oldPid = view?.HostProcessId ?? 0;
		view?.TerminateHost();
		return JsonSerializer.Serialize(new { success = view != null, oldHostProcessId = oldPid });
	}

	[DevFlowAction("od.mewui-designer.zoom", Description = "Set the common designer toolbar zoom")]
	public static string Zoom(double value) { var view = Activate(); if (view != null) view.Zoom = value; return JsonSerializer.Serialize(new { success = view != null, zoom = view?.Zoom ?? 0 }); }

	[DevFlowAction("od.mewui-designer.fit", Description = "Fit the MewUI design using the common canvas toolbar behavior")]
	public static string Fit()
	{
		var view = Activate(); view?.FitDesign();
		return JsonSerializer.Serialize(new { success = view != null, zoom = view?.Zoom ?? 0, measured = view?.FitMeasured ?? false, frameFitsViewport = view?.FrameFitsViewport ?? false });
	}

	[DevFlowAction("od.mewui-designer.gridlines", Description = "Toggle MewUI design-space gridlines")]
	public static string Gridlines(bool enabled) { var view = Activate(); view?.ShowGridlines(enabled); return JsonSerializer.Serialize(new { success = view != null, gridlines = view?.Gridlines ?? false }); }

	[DevFlowAction("od.mewui-designer.show-names", Description = "Toggle selection name labels through the MewUI designer canvas toolbar")]
	public static string ShowNames(bool enabled) { var view = Activate(); if (view != null) view.ShowNames = enabled; return JsonSerializer.Serialize(new { success = view != null, showNames = view?.ShowNames ?? false }); }

	// Real screen bounds via plain UIElement.PointToScreen, so a test can drive a real synthetic mouse press, drag-move and
	// release from the toolbox row to the rendered preview element, exercising DragDrop.DoDragDrop end to end.
	[DevFlowAction("od.mewui-designer.toolbox.query-item-bounds", Description = "Get the real on-screen bounds of a MewUI Toolbox row for a given control type, for driving a synthetic mouse drag")]
	public static string QueryToolboxItemBounds(string typeName)
	{
		var view = Activate();
		if (view == null) return JsonSerializer.Serialize(new { success = false, error = "MewUI designer is not loaded" });
		if (!view.IsToolboxType(typeName)) return JsonSerializer.Serialize(new { success = false, error = "Unknown toolbox item: " + typeName });
		if (view.ToolboxRow(typeName, out var error) is not { } container) return JsonSerializer.Serialize(new { success = false, error });
		return JsonSerializer.Serialize(GetScreenBounds(container));
	}

	[DevFlowAction("od.mewui-designer.query-element-screen-bounds", Description = "Get the real on-screen bounds of a rendered MewUI element in the active designer's preview, for driving a synthetic mouse drag")]
	public static string QueryElementScreenBounds(string id)
	{
		var view = Activate();
		if (view == null) return JsonSerializer.Serialize(new { success = false, error = "MewUI designer is not loaded" });
		if (view.ScreenBoundsOf(id) is not { } bounds) return JsonSerializer.Serialize(new { success = false, error = "No rendered MewUI target for: " + id });
		return JsonSerializer.Serialize(new { success = true, x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height, centerX = bounds.X + bounds.Width / 2, centerY = bounds.Y + bounds.Height / 2 });
	}

	static object GetScreenBounds(UIElement element)
	{
		var topLeft = element.PointToScreen(new Point(0, 0));
		var bottomRight = element.PointToScreen(new Point(element.RenderSize.Width, element.RenderSize.Height));
		return new {
			success = true,
			x = topLeft.X, y = topLeft.Y,
			width = bottomRight.X - topLeft.X, height = bottomRight.Y - topLeft.Y,
			centerX = (topLeft.X + bottomRight.X) / 2, centerY = (topLeft.Y + bottomRight.Y) / 2
		};
	}

	/// <summary>The window's class name: the root element's Name (the MXAML document's generated field name).</summary>
	static string WindowClassName(ContributedDesignerViewContent view) => view.Tree?.Name ?? "";

	static string SelectedName(ContributedDesignerViewContent view) => view.FindById(view.SelectedId)?.Name ?? "";

	static PropertyGrid? PropertyGrid => (SD.Services.GetService(typeof(IPropertyPadHost)) as IPropertyPadHost)?.Grid;

	static bool IsMewUI(IViewContent content) => content is ContributedDesignerViewContent view && view.Descriptor.Id == MewUIDesignerExtension.DesignerId;

	static ContributedDesignerViewContent? Activate()
	{
		var window = SD.Workbench.ActiveViewContent?.WorkbenchWindow;
		var designer = window?.ViewContents.FirstOrDefault(IsMewUI) as ContributedDesignerViewContent;
		if (designer == null || window == null) return null;
		for (var i = 0; i < window.ViewContents.Count; i++)
			if (ReferenceEquals(window.ViewContents[i], designer)) { if (!ReferenceEquals(window.ActiveViewContent, designer)) window.SwitchView(i); break; }
		return designer;
	}
}
