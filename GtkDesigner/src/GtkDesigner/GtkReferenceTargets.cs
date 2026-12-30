using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace ICSharpCode.GtkDesigner;

/// <summary>Which objects of a .ui document an object-valued property can name. A property that only points at a widget
/// (a label's mnemonic widget) takes any widget of the same window; one that places it (a frame's child) takes only a
/// top-level widget, since GTK refuses a widget that has a parent already.</summary>
public sealed class GtkReferenceTargets
{
	static readonly HashSet<string> PointingProperties = new(StringComparer.Ordinal) {
		"activatable-widget", "default-widget", "focus-widget", "key-capture-widget", "mnemonic-widget", "target", "visible-child", "visible-page", "widget"
	};

	sealed record Target(string Id, XElement Element, XElement TopLevel, HashSet<string> Types)
	{
		public bool IsTopLevel => Element == TopLevel;
	}

	readonly List<Target> targets = new();
	readonly Dictionary<string, XElement> templates = new(StringComparer.Ordinal);
	/// <summary>The objects without an id: they own properties, but no property can name them.</summary>
	readonly Dictionary<string, XElement> anonymous = new(StringComparer.Ordinal);
	readonly Dictionary<string, Target> byId = new(StringComparer.Ordinal);

	public GtkReferenceTargets(XDocument document, GirCatalog catalog)
	{
		var typesByClass = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		foreach (var element in document.Descendants()) {
			var kind = element.Name.LocalName;
			// A template is known by its class; no property can name it.
			if (kind == "template" && (string?)element.Attribute("class") is { Length: > 0 } templateClass) templates[templateClass] = element;
			if (kind == "object" && GtkUiDocumentEditor.IdOf(element) is { } name && GtkUiDocumentEditor.IsAnonymous(name)) { anonymous[name] = element; continue; }
			// A menu of the file is a GMenu object; a menu nested in one is an item, not an object of its own.
			if (kind is not "object" and not "menu" || kind == "menu" && element.Parent != document.Root) continue;
			if ((string?)element.Attribute("id") is not { Length: > 0 } id || byId.ContainsKey(id)) continue;
			var className = kind == "menu" ? "GMenu" : (string?)element.Attribute("class") ?? "";
			if (!typesByClass.TryGetValue(className, out var types))
				typesByClass[className] = types = catalog.Lineage(className).SelectMany(c => c.Interfaces.Append(c.QualifiedName)).ToHashSet(StringComparer.Ordinal);
			var target = new Target(id, element, TopLevelOf(element, document.Root), types);
			targets.Add(target);
			byId[id] = target;
		}
	}

	static XElement TopLevelOf(XElement element, XElement? root)
	{
		while (element.Parent is { } parent && parent != root) element = parent;
		return element;
	}

	/// <summary>The ids <paramref name="property"/> of the object <paramref name="ownerId"/> can name, in document order.
	/// Empty when the property holds an object of its own.</summary>
	public IReadOnlyList<string> For(string ownerId, GirProperty property)
	{
		if (property.Kind != GirValueKind.Reference || ElementOf(ownerId) is not { } owner || HoldsObject(ownerId, property)) return Array.Empty<string>();
		var topLevel = TopLevelOf(owner, owner.Document?.Root);
		return targets.Where(target => target.Element != owner && target.Types.Contains(property.TypeName) && Fits(owner, topLevel, target, property.Name)).Select(target => target.Id).ToList();
	}

	/// <summary>Whether <paramref name="property"/> of the object holds its value inline (<c>&lt;property&gt;&lt;object&gt;</c>).</summary>
	public bool HoldsObject(string ownerId, GirProperty property)
		=> ElementOf(ownerId)?.Elements().Any(e => e.Name.LocalName == "property" && e.HasElements && ((string?)e.Attribute("name"))?.Replace('_', '-') == property.Name) == true;

	XElement? ElementOf(string id) => byId.TryGetValue(id, out var target) ? target.Element : templates.GetValueOrDefault(id) ?? anonymous.GetValueOrDefault(id);

	static bool Fits(XElement owner, XElement ownerTopLevel, Target target, string property)
	{
		if (!target.Types.Contains("Gtk.Widget")) return true;
		if (property is "visible-child" or "visible-page") return target.Element.Ancestors().Contains(owner);
		if (PointingProperties.Contains(property)) return target.TopLevel == ownerTopLevel;
		// Groups, stacks, tab views and parent windows are named by their own type.
		if (property is "group" or "stack" or "view" or "carousel" or "transient-for") return true;
		return target.IsTopLevel && target.Element != ownerTopLevel && !target.Types.Contains("Gtk.Root");
	}
}
