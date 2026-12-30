using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Designer;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Surface;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// The GTK 4 designer's code behind, for the generic design view (Designer.CodeBehind). An object-root .ui gets a
/// behavior class (X.cs) holding the handlers and a generated companion (X.ui.cs) that builds the UI and connects its
/// &lt;signal&gt;s (see <see cref="GtkCodeBehind"/>); the companion's wiring source and handler signatures come from the
/// host's GIR catalogue (gtk/signal-wiring). A Gir.Core composite template (a &lt;template class="..."&gt; root) never
/// carries &lt;signal&gt;: its class connects them ([Gtk.Connect] plus an event subscription), so binding an event there
/// edits the class instead of the document.
/// </summary>
public sealed class GtkCodeBehindProvider : DesignerCodeBehindProvider
{
	// What the companion depends on, as of its last update: an edit that leaves it the same needs no rewrite.
	string lastWiringKey = "";

	static bool IsCompositeTemplate(string text) => Regex.IsMatch(text, @"<template\b");

	static string? TemplateClassName(string text)
	{
		var match = Regex.Match(text, @"<template\b[^>]*\bclass=""(?<name>[^""]+)""");
		return match.Success ? match.Groups["name"].Value : null;
	}

	/// <summary>Signals, window/app menu actions, signal list-item factories and the objects they name.</summary>
	static string WiringKey(string text)
		=> string.Join("\n", Regex.Matches(text, @"<signal\b[^>]*>|>(?:win|app)\.[^<]*<|<object\b[^>]*>").Select(m => m.Value));

	public override async Task<bool> TryBindEventAsync(DesignerCodeBehindContext context, DesignerElementNode element, string eventName, string handler)
	{
		var text = context.Text;
		if (!IsCompositeTemplate(text)) {
			// Refused before anything is written: neither a <signal> in the document nor a code file.
			if (!string.IsNullOrEmpty(handler) && GtkUiDocumentEditor.IsAnonymous(element.Id))
				throw new InvalidOperationException($"Signal '{eventName}' is not connected by the designer: {GtkSignalWiring.NoId}.");
			return false;
		}
		var uiPath = context.FileName;
		var className = TemplateClassName(text);
		if (string.IsNullOrEmpty(handler)) {
			// Clearing removes only the subscription the designer generated; the [Gtk.Connect] field and the handler
			// method stay, because they are user-owned code.
			if (className == null) return true;
			var shown = element.Events.FirstOrDefault(e => e.Name == eventName)?.Handler ?? "";
			if (!GtkCodeBehind.UnwireTemplateSignal(uiPath, className, element.Id, "On" + GtkSignalWiring.Pascal(eventName), shown))
				throw new InvalidOperationException($"Composite template: no C# class named {className} was found to clear '{eventName}'.");
			return true;
		}
		if (className == null)
			throw new InvalidOperationException("Composite template: select an object in a document with a <template class=\"...\"> root.");
		var info = await context.InvokeHostAsync<GtkSignalHandlerInfo>("gtk/signal-info", new Dictionary<string, object?> {
			["objectId"] = element.Id, ["objectClass"] = element.Type, ["signal"] = eventName, ["handler"] = handler,
		});
		if (!info.Supported)
			throw new InvalidOperationException($"Signal '{eventName}' is not connected by the designer: {info.Reason}.");
		if (GtkCodeBehind.WireTemplateSignal(uiPath, className, element.Id, info.ObjectType, info.EventName, handler, info.Signature, info.DefaultBody) is not { } written)
			throw new InvalidOperationException($"Composite template: no C# class named {className} was found to wire '{eventName}'. Add a [Gtk.Connect(\"{element.Id}\")] field and subscribe its event in Initialize().");
		context.OpenFile(written.Path, written.Line);
		return true;
	}

	/// <summary>The code names an object by its id: in [Gtk.Connect] of a template's class, or in GetObject.</summary>
	public override Task<DesignerCodeRename?> PrepareRenameAsync(DesignerCodeBehindContext context, DesignerElementNode element, string newName)
	{
		// An object that gets its first id is not in the code yet.
		if (GtkUiDocumentEditor.IsAnonymous(element.Id)) return Task.FromResult<DesignerCodeRename?>(null);
		var uiPath = context.FileName;
		var isTemplate = IsCompositeTemplate(context.Text);
		var className = isTemplate ? TemplateClassName(context.Text) : null;
		var codeFile = isTemplate ? className == null ? null : GtkCodeBehind.TemplateClassFile(uiPath, className) : GtkCodeBehind.BehaviorPath(uiPath);
		return codeFile == null ? Task.FromResult<DesignerCodeRename?>(null)
			: DesignerCodeRename.PrepareAsync(codeFile, element.Id, newName, (sources, oldId, newId) => GtkCodeRename.Rename(sources, uiPath, className, oldId, newId));
	}

	/// <summary>Keeps X.cs and X.ui.cs in step with the .ui's signals; a newly bound handler is added to X.cs and
	/// opened there.</summary>
	public override async Task DocumentChangedAsync(DesignerCodeBehindContext context, DesignerCodeBehindChange change)
	{
		var uiPath = context.FileName;
		if (string.IsNullOrEmpty(uiPath)) return;
		var text = context.Text;
		var newHandler = change == DesignerCodeBehindChange.EventBound ? context.BoundHandler : null;
		// A composite template is instantiated by its own C# class (Gir.Core [Template]); a BuildUi companion would build
		// a second, detached copy. TryBindEventAsync keeps new signals out of a template; this covers a hand-edited one.
		if (IsCompositeTemplate(text)) {
			if (newHandler != null && TemplateClassName(text) is { } templateClass && GtkCodeBehind.TemplateHandler(uiPath, templateClass, newHandler) is { } existing)
				context.OpenFile(existing.Path, existing.Line);
			else if (newHandler != null) context.Report("Composite template: connect this signal in the template's C# class; the designer only generates BuildUi for object-root .ui files.");
			return;
		}
		var key = WiringKey(text);
		var companionExists = File.Exists(GtkCodeBehind.CompanionPath(uiPath));
		if (change == DesignerCodeBehindChange.Edited && key == lastWiringKey && companionExists) return;
		// Menu actions and signal factories get their handler stubs and companion even before any <signal>.
		var hasSignals = text.Contains("<signal", StringComparison.Ordinal) || newHandler != null;
		var force = Regex.IsMatch(text, @">(?:win|app)\.") || text.Contains(GtkUiDocumentEditor.SignalFactory, StringComparison.Ordinal);
		if (!hasSignals && !force && !companionExists) { lastWiringKey = key; return; }
		if (GtkCodeBehind.EnsureBehaviorClass(uiPath) is not { } behavior) return;
		var wiring = await context.InvokeHostAsync<GtkSignalWiringResult>("gtk/signal-wiring", new Dictionary<string, object?> {
			["uiFileName"] = Path.GetFileName(uiPath), ["namespaceName"] = behavior.Namespace, ["className"] = behavior.ClassName,
		});
		// The companion's AddMenuActions is called from application code; losing it (the last window action left the
		// menu) must not break that call site silently.
		var hadMenuActions = GtkCodeBehind.ReadCompanion(uiPath)?.Contains("AddMenuActions", StringComparison.Ordinal) == true;
		GtkCodeBehind.WriteCompanion(uiPath, wiring.Source);
		lastWiringKey = key;
		if (hadMenuActions && !wiring.Source.Contains("AddMenuActions", StringComparison.Ordinal))
			context.Report($"No window actions remain, so AddMenuActions was removed from {Path.GetFileName(GtkCodeBehind.CompanionPath(uiPath))}; remove the call to it from your code.");
		var line = GtkCodeBehind.AddMissingHandlers(uiPath, behavior.ClassName, wiring.Handlers);
		if (newHandler != null && wiring.Handlers.FirstOrDefault(h => h.Handler == newHandler) is { Supported: false } skipped)
			context.Report($"Signal '{skipped.Signal}' is not connected by the designer: {skipped.Reason}.");
		if (newHandler != null && line.HasValue)
			context.OpenFile(GtkCodeBehind.BehaviorPath(uiPath), line.Value);
	}

	/// <summary>A template document has no &lt;signal&gt; entries, so the Events pad reads the wired handlers back from
	/// the template class.</summary>
	public override IEnumerable<(string ElementId, string EventName, string Handler)> ReadBoundEvents(DesignerCodeBehindContext context, DesignerElementNode root)
	{
		var text = context.Text;
		if (!IsCompositeTemplate(text) || TemplateClassName(text) is not { } className) yield break;
		IReadOnlyDictionary<(string ObjectId, string EventName), string> signals;
		try { signals = GtkCodeBehind.TemplateSignals(context.FileName, className); }
		catch (Exception ex) { LoggingService.Warn("GTK designer: could not read the template's signals: " + ex.Message); yield break; }
		if (signals.Count == 0) yield break;
		foreach (var node in DesignerStandardFlatten(root))
			foreach (var e in node.Events)
				if (signals.TryGetValue((node.Id, "On" + GtkSignalWiring.Pascal(e.Name)), out var wired))
					yield return (node.Id, e.Name, wired);
	}

	static IEnumerable<DesignerElementNode> DesignerStandardFlatten(DesignerElementNode node) => new[] { node }.Concat(node.Children.SelectMany(DesignerStandardFlatten));
}
