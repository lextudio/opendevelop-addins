using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.GtkDesigner;

/// <summary>One GtkBuilder object. <paramref name="Layout"/> holds its &lt;layout&gt; properties - the
/// GTK 4 replacement for GTK 2's &lt;packing&gt;, read by the PARENT's layout manager (GtkGrid's
/// column/row/spans, GtkOverlay's measure/clip-overlay, GtkFixed's transform).</summary>
public sealed record GtkUiNode(string Id, string ClassName, IReadOnlyDictionary<string, string> Properties,
	IReadOnlyList<GtkUiNode> Children, bool IsRoot, IReadOnlyDictionary<string, string>? Layout = null);

public sealed class GtkUiDocumentEditor
{
	/// <summary>A text of the document and the names of its objects without an id (see <see cref="NameObjects"/>), one entry for
	/// each object in document order.</summary>
	readonly record struct Snapshot(string Text, string?[] Names);
	sealed record ObjectName(string Value);

	readonly List<Snapshot> undo = new(), redo = new();
	XDocument document = new();
	string?[] committedNames = Array.Empty<string?>();
	public string Text { get; private set; } = "";
	public string Error { get; private set; } = "";
	/// <summary>The widget id the last successful <see cref="Add"/> created (not a page/model
	/// wrapper around it), so the host can select what the user asked for.</summary>
	public string? LastCreatedId { get; private set; }
	/// <summary>Why the last edit (an <see cref="Add"/>, a factory template) was refused. Separate from <see cref="Error"/>,
	/// which is the parse error: a refused insertion leaves the document valid, so it must not make
	/// the session look unaccepted (that would stop every later render).</summary>
	public string Refusal { get; private set; } = "";
	public IReadOnlyList<GtkUiNode> Roots { get; private set; } = Array.Empty<GtkUiNode>();
	/// <summary>The top-level object the designer draws: the first one that can be a widget. Glade and hand-written files
	/// often put adjustments, models and size groups before the window. A class the catalogue does not know (a custom
	/// widget) may be one; without any candidate it is the first object. A popover beside a window comes last: it cannot
	/// be drawn on its own.</summary>
	public GtkUiNode? PreviewRoot(GirCatalog? catalog)
	{
		var widgets = Roots.Where(root => catalog?.FindByTypeName(root.ClassName) == null || catalog.IsA(root.ClassName, "GtkWidget")).ToList();
		return widgets.FirstOrDefault(root => catalog?.IsA(root.ClassName, "GtkPopover") != true) ?? widgets.FirstOrDefault() ?? Roots.FirstOrDefault();
	}
	public bool CanUndo => undo.Count != 0;
	public bool CanRedo => redo.Count != 0;

	public bool Reset(string text)
	{
		text ??= "";
		// The same text again (the source editor hands an edit back): its objects keep their names.
		var names = text == Text ? committedNames : null;
		Text = text; undo.Clear(); redo.Clear(); return Parse(names);
	}

	bool Parse(string?[]? names = null)
	{
		try {
			using var reader = XmlReader.Create(new StringReader(Text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
			document = XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
			if (document.Root?.Name.LocalName != "interface") throw new XmlException("GtkBuilder root must be <interface>.");
			// GtkBuilder does not ask for <requires>, and GTK's own demos have none. "gtk+" is the name GTK 2 and 3 used.
			var requires = document.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "requires" && (string?)e.Attribute("lib") is "gtk" or "gtk+");
			if (requires != null && ((string?)requires.Attribute("lib") != "gtk" || !((string?)requires.Attribute("version") ?? "").StartsWith("4", StringComparison.Ordinal)))
				throw new XmlException("The GTK 4 designer cannot open a document that requires another version of GTK.");
			if (names != null)
				foreach (var (element, name) in Objects(document).Zip(names))
					if (name != null) element.AddAnnotation(new ObjectName(name));
			NameObjects();
			committedNames = Names();
			Roots = document.Root.Elements().Where(IsObject).Select(e => Build(e, true)).ToArray();
			if (Roots.Count == 0) throw new XmlException("GtkBuilder document contains no top-level object.");
			Error = ""; return true;
		} catch (Exception ex) when (ex is XmlException or InvalidOperationException) {
			Error = ex.Message; Roots = Array.Empty<GtkUiNode>(); committedNames = Array.Empty<string?>(); return false;
		}
	}

	static IEnumerable<XElement> Objects(XDocument document) => document.Descendants().Where(IsObject);
	string?[] Names() => Objects(document).Select(e => e.Annotation<ObjectName>()?.Value).ToArray();

	/// <summary>Whether <paramref name="id"/> is the designer's own name for an object that has no id in the file. Such a name
	/// must not be written to the file or to code: nothing can look the object up by it.</summary>
	public static bool IsAnonymous(string id) => id.StartsWith("$", StringComparison.Ordinal);

	/// <summary>What the designer calls an object: its id, a template's class, or the name <see cref="NameObjects"/> gave it.</summary>
	internal static string? IdOf(XElement element)
		=> (string?)element.Attribute(element.Name.LocalName == "template" ? "class" : "id") ?? element.Annotation<ObjectName>()?.Value;

	/// <summary>Names each object that has no id by its place in the document ("$root1_2"), in memory only. The name stays with
	/// the object through later edits, undo and redo, so that a selection or an edit of several objects does not go to
	/// another one after a move or a deletion. A name in use gets a number ("x2");
	/// what follows the "$" can start the name of an event handler.</summary>
	void NameObjects()
	{
		var used = new HashSet<string>(Objects(document).Select(IdOf).OfType<string>(), StringComparer.Ordinal);
		void Name(XElement element, string fallback)
		{
			if (IdOf(element) is not { } id) {
				id = "$" + fallback;
				for (var n = 2; !used.Add(id); n++) id = "$" + fallback + "x" + n;
				element.AddAnnotation(new ObjectName(id));
			}
			var index = 0;
			foreach (var child in ChildObjects(element)) Name(child, id.TrimStart('$') + "_" + ++index);
		}
		var roots = 0;
		foreach (var root in document.Root?.Elements().Where(IsObject) ?? []) Name(root, "root" + ++roots);
	}

	/// <summary>Writes the name of every object without an id into <paramref name="copy"/>, so that the preview can find the
	/// object. For a preview copy of <see cref="Text"/> only.</summary>
	public void NameAnonymousObjects(XDocument copy)
	{
		foreach (var (element, name) in Objects(copy).Zip(committedNames))
			if (name != null && element.Name.LocalName == "object" && element.Attribute("id") == null) element.SetAttributeValue("id", name);
	}

	// A property may hold an object instead of text (<property name="content"><object .../>,
	// common in GTK 4 and libadwaita): that object is a child in the tree, not a text value.
	static bool HoldsObject(XElement property) => property.Elements().Any(IsObject);
	static IEnumerable<XElement> ChildObjects(XElement element)
		=> element.Elements().Where(e => e.Name.LocalName == "child" || e.Name.LocalName == "property" && HoldsObject(e)).SelectMany(c => c.Elements().Where(IsObject));

	static GtkUiNode Build(XElement element, bool root)
	{
		// A composite <template class="MyWindow" parent="GtkWindow"> is identified by its class (the
		// user's C# type) and is, for GTK, an instance of its parent type.
		var isTemplate = element.Name.LocalName == "template";
		var id = IdOf(element) ?? "";
		var properties = element.Elements().Where(e => e.Name.LocalName == "property")
			.Where(e => e.Attribute("name") != null && !HoldsObject(e)).GroupBy(e => (string)e.Attribute("name")!, StringComparer.Ordinal)
			.ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
		var children = ChildObjects(element).Select(e => Build(e, false)).ToArray();
		var layout = element.Elements().Where(e => e.Name.LocalName == "layout").SelectMany(l => l.Elements()).Where(e => e.Name.LocalName == "property" && e.Attribute("name") != null)
			.GroupBy(e => (string)e.Attribute("name")!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);
		var className = isTemplate ? (string?)element.Attribute("parent") ?? "GtkWidget" : (string?)element.Attribute("class") ?? "GObject";
		return new(id, className, properties, children, root, layout);
	}

	/// <summary>Sets, or with a null <paramref name="value"/> resets, a property. Reset removes the
	/// <c>&lt;property&gt;</c> so GTK's own default applies (no default value is ever written).
	/// GtkBuilder treats '-' and '_' in property names alike, so either spelling finds an existing
	/// entry. A NEW user-visible string gets <c>translatable="yes"</c>, as Stetic and Glade do;
	/// an existing entry keeps its translatable/context/comments attributes.</summary>
	public bool SetProperty(string id, string name, string? value, bool translatable = false)
	{
		var element = Find(id); if (element == null || string.IsNullOrWhiteSpace(name)) return false;
		var property = element.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name));
		// An edit that changes nothing (reset of a default, same value) succeeds without an undo step.
		if (value == null) {
			if (property == null) return true;
			property.Remove();
			return Commit();
		}
		if (property == null) {
			property = new XElement("property", new XAttribute("name", name), value);
			if (translatable) property.Add(new XAttribute("translatable", "yes"));
			element.Add(property);
		}
		else if (property.Value == value) return true;
		else property.Value = value;
		return Commit();
	}

	/// <summary>Sets, or with null resets, a property in the object's &lt;layout&gt; element, creating
	/// the element on first use and removing it when its last property goes.</summary>
	public bool SetLayoutProperty(string id, string name, string? value)
	{
		var element = Find(id); if (element == null || string.IsNullOrWhiteSpace(name)) return false;
		var layout = element.Elements().FirstOrDefault(e => e.Name.LocalName == "layout");
		var property = layout?.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name));
		if (value == null) {
			if (property == null) return true;
			property.Remove();
			if (!layout!.Elements().Any()) layout.Remove();
			return Commit();
		}
		if (property != null) {
			if (property.Value == value) return true;
			property.Value = value;
			return Commit();
		}
		if (layout == null) { layout = new XElement("layout"); element.Add(layout); }
		layout.Add(new XElement("property", new XAttribute("name", name), value));
		return Commit();
	}

	static bool SameName(string? a, string b) => a != null && string.Equals(a.Replace('_', '-'), b.Replace('_', '-'), StringComparison.Ordinal);

	/// <summary>Gives an object another id, or its first one: only this writes an id to an object that had none.</summary>
	public bool Rename(string id, string newId)
	{
		if (!IsIdentifier(newId) || Find(newId) != null) return false;
		var element = Find(id); if (element == null) return false;
		// A template's identity is its C# class name: renaming it is a code refactoring, not a .ui edit.
		if (element.Name.LocalName == "template") return false;
		element.SetAttributeValue("id", newId);
		// Rewrite only properties that REFERENCE an object id. Rewriting every property whose
		// value happened to equal the old id collaterally edited display text (measured: a label
		// reading "runButton" got renamed along with the button).
		// ... and only those that reference THIS object: other references keep their target.
		if (!IsAnonymous(id))
			foreach (var property in document.Descendants().Where(e => IsIdReference(e) && e.Value.Trim() == id))
				property.Value = newId;
		return Commit();
	}

	static readonly HashSet<string> ContainerClasses = GtkDropPlanner.Containers;

	/// <summary>Adds a new <paramref name="className"/> child. A drop resolved by GtkDropPlanner
	/// gives an insertion <paramref name="index"/> among the existing children (a box) or a
	/// grid <paramref name="cell"/>; with neither, the child is appended (and a grid child goes to
	/// the first free row).</summary>
	public bool Add(string parentId, string className, int? index = null, (int Column, int Row)? cell = null)
	{
		Refusal = ""; LastCreatedId = null;
		var parent = Find(parentId); if (parent == null || string.IsNullOrWhiteSpace(className)) return false;
		// GtkBuilder <child> is only valid under container widgets; reject leaf parents instead
		// of generating a document libgtk would refuse to load.
		if ((string?)parent.Attribute("class") is not { } cls || !ContainerClasses.Contains(cls)) return false;
		if (cls == "AdwNavigationView" && className != "AdwNavigationPage") return false;
		if (cls == "AdwNavigationSplitView" && className != "AdwNavigationPage") return false;
		if (cls == "AdwNavigationPage" && parent.Elements().Any(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "child"))) return false;
		className = className.Trim();
		// A column is not a widget: its id reads columnN, not columnViewColumnN.
		var baseName = className == "GtkColumnViewColumn" ? "column"
			: className.StartsWith("Gtk", StringComparison.Ordinal) ? className[3..] : className;
		baseName = char.ToLowerInvariant(baseName[0]) + baseName[1..];
		var id = UniqueId(baseName);
		LastCreatedId = id;
		var child = new XElement("child", new XElement("object", new XAttribute("class", className), new XAttribute("id", id)));
		var created = child.Element("object")!;
		// Starter text is user-visible, so it is translatable from the start (the Properties pad
		// marks new label/title/placeholder text the same way).
		created.Add(StarterProperties(className));
		// A GtkGrid places a child by its <layout>; without one every new child lands on (0, 0)
		// over whatever is there. Append it in column 0 of the first free row instead.
		if ((string?)parent.Attribute("class") == "GtkGrid") {
			var (column, row) = cell ?? (0, NextGridRow(parent));
			created.Add(new XElement("layout",
				new XElement("property", new XAttribute("name", "column"), column.ToString(System.Globalization.CultureInfo.InvariantCulture)),
				new XElement("property", new XAttribute("name", "row"), row.ToString(System.Globalization.CultureInfo.InvariantCulture))));
		}
		// A list/grid/column view without a model and factory renders nothing. A toolbox insert
		// starts with a working inline string list and a label factory, so the control is usable
		// and its Items row edits real data; the source can still replace either by hand.
		if (className is "GtkListView" or "GtkGridView") {
			created.Add(ListModelProperty());
			created.Add(ListFactoryProperty());
		} else if (className == "GtkColumnView") {
			created.Add(ListModelProperty());
			var columnId = UniqueId("column");
			var columnNumber = columnId["column".Length..];
			created.Add(new XElement("child",
				new XElement("object", new XAttribute("class", "GtkColumnViewColumn"), new XAttribute("id", columnId),
					new XElement("property", new XAttribute("name", "title"), new XAttribute("translatable", "yes"), "Column " + columnNumber),
					ListFactoryProperty())));
		} else if (className == "GtkColumnViewColumn") {
			var columnNumber = id["column".Length..];
			created.Add(new XElement("property", new XAttribute("name", "title"), new XAttribute("translatable", "yes"), "Column " + columnNumber));
			created.Add(ListFactoryProperty());
		}
		if (cls == "AdwToolbarView") {
			var hasContent = parent.Elements().Any(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "content"));
			var slot = index ?? (hasContent ? 0 : 2);
			if (slot == 2) {
				if (hasContent) { Refusal = "An AdwToolbarView holds one content widget; drop on its top or bottom third for a bar."; return false; }
				parent.Add(new XElement("property", new XAttribute("name", "content"), created));
				return Commit();
			}
			child.SetAttributeValue("type", slot == 0 ? "top" : "bottom");
			parent.Add(child);
			return Commit();
		}
		// A bar packs at the start or end and holds one title or center widget: GtkBuildable's
		// <child type="start|end|title">. The slot is the planner's index (0 start, 1 end, 2 middle).
		// A GtkCenterBox has the same three slots with room for one widget in each; GTK does not lay out
		// a child of it that names no slot.
		if (GtkDropPlanner.MiddleSlots.TryGetValue(cls, out var middle)) {
			string SlotName(int number) => number == 0 ? "start" : number == 1 ? "end" : middle;
			bool Taken(int number) => parent.Elements().Any(e => e.Name.LocalName == "child" && (string?)e.Attribute("type") == SlotName(number) && e.Elements().Any(IsObject));
			var single = cls == "GtkCenterBox";
			var slot = index is >= 0 and <= 2 ? index.Value : 0;
			if (single && index == null) {
				slot = new[] { 0, 2, 1 }.FirstOrDefault(number => !Taken(number), -1);
				if (slot < 0) { Refusal = "A GtkCenterBox holds a start, a center and an end child."; return false; }
			}
			if ((single || slot == 2) && Taken(slot)) {
				Refusal = single ? $"The {SlotName(slot)} of a GtkCenterBox holds one widget."
					: $"A {cls} holds one {middle} widget; drop on its left or right third to pack at the start or end.";
				return false;
			}
			child.SetAttributeValue("type", SlotName(slot));
			parent.Add(child);
			return Commit();
		}
		if (cls == "AdwNavigationPage") {
			parent.Add(new XElement("property", new XAttribute("name", "child"), created));
			return Commit();
		}
		if (cls == "AdwNavigationSplitView") {
			var existing = parent.Elements().Count(e => e.Name.LocalName == "child" && e.Elements().Any(IsObject));
			if (existing >= 2) return false;
			child.SetAttributeValue("type", existing == 0 ? "sidebar" : "content");
		}
		// A GtkStack page is a GtkStackPage meta object holding the widget as its child property.
		// GtkStack's GtkBuildable form takes no child properties, so a bare <child> would add an
		// unnamed, untitled page; the designer always writes a named, titled page instead.
		if (cls == "GtkStack" && className != "GtkStackPage") {
			var pageId = UniqueId("page");
			var number = pageId["page".Length..];
			child.RemoveNodes();
			var page = new XElement("object", new XAttribute("class", "GtkStackPage"), new XAttribute("id", pageId),
				new XElement("property", new XAttribute("name", "name"), pageId),
				new XElement("property", new XAttribute("name", "title"), new XAttribute("translatable", "yes"), "Page " + number),
				new XElement("property", new XAttribute("name", "child"), created));
			child.Add(page);
		}
		// An AdwTabView page is an AdwTabPage object holding the widget as its child property: the
		// view's builder form adds a page object, not a bare widget (the same shape as a GtkStackPage).
		if (cls == "AdwTabView" && className != "AdwTabPage") {
			var pageId = UniqueId("page");
			var number = pageId["page".Length..];
			child.RemoveNodes();
			child.Add(new XElement("object", new XAttribute("class", "AdwTabPage"), new XAttribute("id", pageId),
				new XElement("property", new XAttribute("name", "title"), new XAttribute("translatable", "yes"), "Page " + number),
				new XElement("property", new XAttribute("name", "child"), created)));
		}
		// A GtkNotebook page is a bare <child> followed by its <child type="tab"> label (a tab label or
		// an action widget is not a page); a new page gets a label of its own, which is an ordinary
		// object the Properties pad edits.
		var isNotebook = cls == "GtkNotebook";
		var siblings = parent.Elements().Where(e => e.Name.LocalName == "child" && e.Elements().Any(IsObject)
			&& (!isNotebook || IsNotebookPage(e))).ToList();
		if (isNotebook) {
			var tabId = UniqueId("tab");
			var tab = new XElement("child", new XAttribute("type", "tab"),
				new XElement("object", new XAttribute("class", "GtkLabel"), new XAttribute("id", tabId),
					new XElement("property", new XAttribute("name", "label"), new XAttribute("translatable", "yes"), "Page " + (siblings.Count + 1))));
			if (index is { } slot && slot >= 0 && slot < siblings.Count) { siblings[slot].AddBeforeSelf(child); siblings[slot].AddBeforeSelf(tab); }
			else { parent.Add(child); parent.Add(tab); }
			return Commit();
		}
		// A GtkPaned has a start and an end child and GTK discards a third with a warning.
		if (cls == "GtkPaned" && !HasRoomFor(parent, new[] { child })) { Refusal = "A GtkPaned holds only a start and an end child."; return false; }
		// A GtkOverlay has one main child, which a second plain child would replace; the others lie over it.
		if (cls == "GtkOverlay" && (siblings.Any(e => e.Attribute("type") == null)
			|| parent.Elements().Any(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "child")))) child.SetAttributeValue("type", "overlay");
		// A GtkColumnView's <child> elements are its columns, not widgets.
		if (cls == "GtkColumnView" && className != "GtkColumnViewColumn") { Refusal = "A GtkColumnView holds columns; add a GtkColumnViewColumn."; return false; }
		// GtkFrame, GtkScrolledWindow, a window and AdwClamp take one child; GtkBuilder would keep
		// only the last one, so refuse instead of writing a document GTK will not load as designed.
		if (!HasRoomFor(parent, new[] { child })) { Refusal = $"A {cls} holds a single child."; return false; }
		if (index is { } at && at >= 0 && at < siblings.Count) siblings[at].AddBeforeSelf(child);
		else parent.Add(child);
		return Commit();
	}

	/// <summary>Adds a GtkNotebook action widget. GTK keeps these outside its pages as a named
	/// <c>action-start</c> or <c>action-end</c> child, so they must not go through <see cref="Add"/>,
	/// which deliberately creates a page and its tab label for every ordinary notebook insert.</summary>
	public bool AddNotebookAction(string notebookId, string className, bool atEnd)
	{
		Refusal = ""; LastCreatedId = null;
		var notebook = Find(notebookId);
		if (notebook == null || (string?)notebook.Attribute("class") != "GtkNotebook") { Refusal = "Select a GtkNotebook to add an action widget."; return false; }
		className = className?.Trim() ?? "";
		if (className.Length == 0) { Refusal = "Choose a widget class for the notebook action."; return false; }
		var baseName = className.StartsWith("Gtk", StringComparison.Ordinal) ? className[3..] : className;
		if (baseName.Length == 0) { Refusal = "Choose a complete widget class for the notebook action."; return false; }
		baseName = char.ToLowerInvariant(baseName[0]) + baseName[1..];
		var id = UniqueId((atEnd ? "end" : "start") + char.ToUpperInvariant(baseName[0]) + baseName[1..]);
		LastCreatedId = id;
		var widget = new XElement("object", new XAttribute("class", className), new XAttribute("id", id));
		if (className == "GtkButton") widget.Add(new XElement("property", new XAttribute("name", "label"), new XAttribute("translatable", "yes"), atEnd ? "End" : "Start"));
		var child = new XElement("child", new XAttribute("type", atEnd ? "action-end" : "action-start"), widget);
		// Keep action-start before pages and action-end after pages. GTK accepts several action
		// widgets per side; their XML order is their visual order.
		if (atEnd) notebook.Add(child);
		else {
			var firstPage = notebook.Elements().FirstOrDefault(IsNotebookPage);
			if (firstPage == null) notebook.AddFirst(child); else firstPage.AddBeforeSelf(child);
		}
		return Commit();
	}

	/// <summary>Adds a new <paramref name="className"/> child where a toolbox drop onto the source text
	/// at <paramref name="offset"/> puts it: into the innermost container holding that point, beside the
	/// child the point is on (see XmlToolboxDropPlanner). False when no container holds the point.</summary>
	public bool AddAt(int offset, string className)
	{
		var point = ICSharpCode.SharpDevelop.Designer.Shell.XmlToolboxDropPlanner.Plan(Text, offset,
			e => e.Name == "object" && e.Attribute("class") is { } cls && ContainerClasses.Contains(cls));
		if (point == null) return false;
		// The planner reads the same text, so the same place in document order is the same object.
		var root = point.Container;
		while (root.Parent != null) root = root.Parent;
		static IEnumerable<ICSharpCode.SharpDevelop.Designer.Shell.XmlMarkupElement> InOrder(ICSharpCode.SharpDevelop.Designer.Shell.XmlMarkupElement e) => e.Children.SelectMany(InOrder).Prepend(e);
		var place = InOrder(root).Where(e => e.Name is "object" or "template").TakeWhile(e => e != point.Container).Count();
		if (Objects(document).ElementAtOrDefault(place) is not { } container || IdOf(container) is not { } containerId) return false;
		// The planner counts every child element; Add counts only the <child> elements that hold an
		// object (not <property>, <layout>, <style>, ...).
		// A notebook's tab labels are not pages: Add indexes pages only (see the notebook branch there).
		var notebook = point.Container.Attribute("class") == "GtkNotebook";
		var index = point.Container.Children.Take(point.ChildIndex).Count(c => c.Name == "child" && c.Children.Any(o => o.Name is "object" or "template")
			&& (!notebook || c.Attribute("type") == null));
		// A slot is start/end/middle, not a position: a point in the container's markup takes the default slot.
		if (GtkDropPlanner.MiddleSlots.ContainsKey((string?)point.Container.Attribute("class") ?? "")) return Add(containerId, className);
		return Add(containerId, className, index);
	}

	/// <summary>What a new widget starts with, so that it shows on the canvas and does something: its text, a range to move in,
	/// a dialog for a dialog button, an open expander or revealer whose child can be seen, the stack a switcher belongs to.</summary>
	IEnumerable<XElement> StarterProperties(string className)
	{
		static XElement Set(string name, object value) => new("property", new XAttribute("name", name), value);
		static XElement Text(string name, string value) => new("property", new XAttribute("name", name), new XAttribute("translatable", "yes"), value);
		static XElement Inline(string cls, params object[] content) => new("object", new XAttribute("class", cls), content);
		switch (className) {
			case "GtkButton": case "GtkLabel": case "GtkToggleButton": case "GtkMenuButton": case "GtkFrame":
				return new[] { Text("label", className[3..]) };
			case "GtkLinkButton": return new[] { Text("label", "LinkButton"), Set("uri", "https://www.gtk.org") };
			case "GtkExpander": return new[] { Text("label", "Expander"), Set("expanded", "True") };
			case "GtkRevealer": return new[] { Set("reveal-child", "True") };
			case "GtkSearchBar": return new[] { Set("search-mode-enabled", "True") };
			case "GtkEntry": return new[] { Text("placeholder-text", "Entry") };
			case "GtkTextView": return new[] { Set("height-request", "80") }; // GTK gives an empty one no height
			case "GtkSearchEntry": return new[] { Text("placeholder-text", "Search") };
			case "GtkEditableLabel": case "GtkInscription": return new[] { Text("text", className[3..]) };
			case "GtkScale":
				return new[] { Set("adjustment", Inline("GtkAdjustment", Set("upper", "100"), Set("step-increment", "1"), Set("page-increment", "10"), Set("value", "50"))) };
			case "GtkLevelBar": return new[] { Set("value", "0.5") };
			case "GtkSpinner": return new[] { Set("spinning", "True") };
			case "GtkDrawingArea": return new[] { Set("content-width", "100"), Set("content-height", "100") };
			case "GtkColorDialogButton": return new[] { Set("dialog", Inline("GtkColorDialog")) };
			case "GtkFontDialogButton": return new[] { Set("dialog", Inline("GtkFontDialog")) };
			case "GtkStackSwitcher": case "GtkStackSidebar":
				var stack = document.Descendants().FirstOrDefault(e => IsObject(e) && (string?)e.Attribute("class") == "GtkStack" && !string.IsNullOrEmpty((string?)e.Attribute("id")));
				return stack == null ? Array.Empty<XElement>() : new[] { Set("stack", (string)stack.Attribute("id")!) };
			default: return Array.Empty<XElement>();
		}
	}

	/// <summary>The first row below every existing child (row + row-span; GTK's defaults 0 and 1).</summary>
	static int NextGridRow(XElement grid)
	{
		static int Read(XElement? layout, string name, int fallback)
			=> int.TryParse(layout?.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name))?.Value,
				System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
		var next = 0;
		foreach (var obj in grid.Elements().Where(e => e.Name.LocalName == "child").SelectMany(c => c.Elements().Where(IsObject))) {
			var layout = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "layout");
			next = Math.Max(next, Read(layout, "row", 0) + Math.Max(1, Read(layout, "row-span", 1)));
		}
		return next;
	}

	public bool Remove(string id)
	{
		var element = Find(id); if (element == null || Roots.Any(r => r.Id == id)) return false;
		var child = element.Parent; if (child?.Name.LocalName != "child") return false;
		// A notebook page takes its tab label with it; a label alone can go (GTK shows "Page N").
		if (child.Parent is { } owner && (string?)owner.Attribute("class") == "GtkNotebook" && IsNotebookPage(child)
			&& TabAfter(child) is { } tab)
			tab.Remove();
		child.Remove(); return Commit();
	}

	/// <summary>Removes several objects as one undo step, or none of them: <paramref name="failed"/> is the one that cannot go.
	/// An object that goes with another one of the list (inside it, or the tab label of a page) is no failure.</summary>
	public bool Remove(IReadOnlyCollection<string> ids, out string? failed)
	{
		string? refused = failed = ids.FirstOrDefault(id => Find(id) == null);
		if (refused != null || ids.Count == 0) return false;
		var removed = Batch(() => ids.All(id => {
			if (Find(id) == null || Remove(id)) return true;
			refused = id;
			return false;
		}));
		failed = refused;
		return removed;
	}

	/// <summary>The selected objects as GtkBuilder <c>&lt;child&gt;</c> snippets (the object with its
	/// packing/layout), for the clipboard. An object whose ancestor is also selected travels inside
	/// it; a top-level object has no &lt;child&gt; wrapper and is not copyable.</summary>
	public IReadOnlyList<string>? CopySnippets(IReadOnlyCollection<string> ids)
	{
		var wrappers = new List<XElement>();
		foreach (var id in ids) {
			var element = Find(id);
			if (element?.Parent is not { Name.LocalName: "child" } wrapper || element.Name.LocalName == "template") return null;
			wrappers.Add(wrapper);
		}
		return wrappers.Where(w => !wrappers.Any(other => other != w && w.Ancestors().Contains(other)))
			.Select(w => w.ToString(SaveOptions.DisableFormatting)).ToArray();
	}

	/// <summary>The objects a container holds as its content: not a title bar or another child with a type.</summary>
	static IEnumerable<XElement> Held(XElement container) => container.Elements()
		.Where(e => IsContent(e) || e.Name.LocalName == "property" && (string?)e.Attribute("name") is { } name
			&& (SameName(name, "child") || SameName(name, "start-child") || SameName(name, "end-child")))
		.SelectMany(e => e.Elements().Where(IsObject));

	static bool IsContent(XElement e) => e.Name.LocalName == "child" && e.Attribute("type") == null;

	/// <summary>Whether a container takes these <c>&lt;child&gt;</c> elements too. One with a type, such as a title bar, has a
	/// place of its own.</summary>
	static bool HasRoomFor(XElement container, IEnumerable<XElement> children)
		=> children.Count(IsContent) is var count && (count == 0 || (string?)container.Attribute("class") switch {
			"GtkPaned" => Held(container).Count() + count <= GtkDropPlanner.PanedCapacity,
			{ } cls when GtkDropPlanner.SingleChildClasses.Contains(cls) => Held(container).Count() + count <= 1,
			_ => true
		});

	/// <summary>Pastes <c>&lt;child&gt;</c> snippets into <paramref name="targetId"/>, or its nearest
	/// container ancestor when the target is a leaf, after <paramref name="afterId"/>'s child when
	/// given (Duplicate) and otherwise at the end. Every pasted object id that the document already
	/// uses is made unique (<c>button1</c> becomes <c>button2</c>), and id-reference properties
	/// inside the paste follow the rename. All snippets are one undo step; <paramref name="created"/>
	/// lists the pasted top-level object ids.</summary>
	public bool Paste(string targetId, IReadOnlyList<string> snippets, out List<string> created, string? afterId = null)
	{
		created = new List<string>(); Refusal = "";
		var target = Find(targetId);
		while (target != null && !((string?)target.Attribute("class") is { } cls && ContainerClasses.Contains(cls)))
			target = target.Ancestors().FirstOrDefault(IsObject);
		if (target == null || snippets.Count == 0) return false;
		var parsed = new List<XElement>();
		try {
			foreach (var snippet in snippets) {
				var child = XElement.Parse(snippet, LoadOptions.PreserveWhitespace);
				if (child.Name.LocalName != "child" || child.Elements().Count(IsObject) != 1 || child.Descendants().Any(e => e.Name.LocalName == "template")) return false;
				parsed.Add(child);
			}
		} catch (XmlException) { return false; }
		// GTK keeps only the last child of a full container: the paste goes into the container it holds instead.
		while (!HasRoomFor(target, parsed)) {
			if (afterId != null || Held(target).ToList() is not [var only] || (string?)only.Attribute("class") is not { } held || !ContainerClasses.Contains(held)) {
				Refusal = $"A {(string?)target.Attribute("class")} has no room for the paste.";
				return false;
			}
			target = only;
		}
		var used = new HashSet<string>(document.Descendants().Where(e => e.Name.LocalName == "object").Select(e => (string?)e.Attribute("id")).OfType<string>(), StringComparer.Ordinal);
		// One map for the whole paste: a reference from one pasted snippet to an object in another
		// (a label and its mnemonic widget copied together) follows that object's rename too.
		var renames = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var child in parsed) {
			foreach (var obj in child.Descendants().Where(e => e.Name.LocalName == "object")) {
				if ((string?)obj.Attribute("id") is not { } id) continue;
				var unique = id;
				if (!used.Add(id)) {
					var stem = id.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
					var n = 1; while (!used.Add(stem + n)) n++;
					unique = stem + n;
				}
				renames[id] = unique;
				obj.SetAttributeValue("id", unique);
			}
		}
		foreach (var property in parsed.SelectMany(child => child.Descendants()).Where(IsIdReference))
			if (renames.TryGetValue(property.Value.Trim(), out var renamed)) property.Value = renamed;
		var anchor = afterId == null || afterId == PasteFirst ? null : Find(afterId)?.Parent;
		// Pasting or duplicating after a notebook page lands after that page's tab: between them the
		// copy would take the original's tab label (GtkBuilder pairs a tab with the page before it).
		if (anchor != null && (string?)target.Attribute("class") == "GtkNotebook" && IsNotebookPage(anchor) && TabAfter(anchor) is { } anchorTab) anchor = anchorTab;
		if (anchor?.Name.LocalName == "child" && anchor.Parent == target) anchor.AddAfterSelf(parsed);
		else if (afterId == PasteFirst && target.Elements().FirstOrDefault(e => e.Name.LocalName == "child") is { } first) first.AddBeforeSelf(parsed);
		else target.Add(parsed);
		// A snippet has the indentation of its source; its last line, "</child>", tells how far that was.
		foreach (var child in parsed)
			if (IsBlank(child.LastNode) && ((XText)child.LastNode!).Value is var last && last.LastIndexOf('\n') is >= 0 and var at)
				child.AddAnnotation(new Moved(last[(at + 1)..]));
		var objects = parsed.Select(child => child.Elements().First(IsObject)).ToList();
		if (!Commit()) return false;
		// An object pasted without an id has its name since the commit.
		created.AddRange(objects.Select(IdOf).OfType<string>());
		return true;
	}

	/// <summary>Pass as <c>afterId</c> to <see cref="Paste"/> to insert before the container's first child.</summary>
	public const string PasteFirst = "$first";

	/// <summary>Wraps sibling objects in a new <paramref name="className"/> placed where the first
	/// of them (in document order) was, keeping their order - the WPF/WinUI designers' Wrap. All ids
	/// must be direct &lt;child&gt; objects of one parent; a single-child container (GtkFrame) takes
	/// exactly one. A child's &lt;layout&gt; is read by the OLD parent's layout manager (a GtkGrid
	/// cell, a GtkFixed position), so the wrapper takes over the first child's and the wrapped
	/// children drop theirs. One undo step; <paramref name="created"/> is the wrapper's id.</summary>
	public bool Wrap(IReadOnlyCollection<string> ids, string className, out string created)
	{
		created = "";
		if (ids.Count == 0 || className is not ("GtkBox" or "GtkFrame") || className == "GtkFrame" && ids.Count != 1)
			return false;
		var wrappers = new List<XElement>();
		foreach (var id in ids) {
			if (Find(id) is not { Parent: { Name.LocalName: "child" } child } || child.Elements().Count(IsObject) != 1)
				return false;
			wrappers.Add(child);
		}
		var parent = wrappers[0].Parent;
		if (parent == null || wrappers.Any(w => w.Parent != parent) || wrappers.Distinct().Count() != wrappers.Count)
			return false;
		var ordered = parent.Elements().Where(wrappers.Contains).ToList();
		var name = UniqueId(className[3..].ToLowerInvariant());
		var container = new XElement("object", new XAttribute("class", className), new XAttribute("id", name));
		if (className == "GtkBox")
			container.Add(new XElement("property", new XAttribute("name", "orientation"), "vertical"));
		if (ordered[0].Elements().First(IsObject).Elements().FirstOrDefault(e => e.Name.LocalName == "layout") is { } layout)
			container.Add(new XElement(layout));
		var replacement = new XElement("child", container);
		ordered[0].AddAfterSelf(replacement); // after: the white space before it says how far it is indented
		foreach (var child in ordered) {
			TakeOut(child);
			child.Elements().First(IsObject).Elements().Where(e => e.Name.LocalName == "layout").Remove();
			container.Add(child);
		}
		created = name;
		return Commit();
	}

	static readonly HashSet<string> SingleChildClasses = GtkDropPlanner.SingleChildClasses;

	/// <summary>Replaces a placed container with its &lt;child&gt; objects at its position (the
	/// WPF/WinUI designers' Unwrap). Refused for a root, a container holding objects other than
	/// &lt;child&gt; ones (a property-held child has no &lt;child&gt; slot to move), an empty one, or
	/// several children into a single-child parent. A lone child inherits the container's
	/// &lt;layout&gt;; children drop the layout that addressed the removed container. One undo step.</summary>
	/// <summary>The element whose &lt;items&gt; the Items row edits: a GtkStringList itself, an
	/// inline GtkStringList held by a widget's <c>model</c> property, or a GtkDropDown that has no
	/// model yet (<see cref="SetItems"/> gives it one). A model reference (a property whose value is an
	/// id) or another model class is not editable from the widget.</summary>
	static XElement? ItemsHolder(XElement element)
	{
		var className = (string?)element.Attribute("class");
		if (className == "GtkStringList") return element;
		var modelProperty = element.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "model"));
		if (modelProperty != null) {
			// The model may sit behind wrappers (a selection model, a sort or filter model, a slice): follow their
			// own `model` properties down to the string list.
			var model = modelProperty.Elements().FirstOrDefault(IsObject);
			while (model != null && (string?)model.Attribute("class") is { } modelClass && ModelWrappers.Contains(modelClass))
				model = ModelOf(model);
			return model != null && (string?)model.Attribute("class") == "GtkStringList" ? model : null;
		}
		return className == "GtkDropDown" ? element : null;
	}

	/// <summary>List-model classes that wrap another model through their own <c>model</c> property.</summary>
	static readonly HashSet<string> ModelWrappers = new(StringComparer.Ordinal) {
		"GtkNoSelection", "GtkSingleSelection", "GtkMultiSelection", "GtkSortListModel", "GtkFilterListModel",
		"GtkSliceListModel", "GtkSelectionFilterModel", "GtkFlattenListModel", "GtkMapListModel"
	};

	/// <summary>The selection models a list, grid or column view can use, in the order the Selection menu lists them.</summary>
	public static readonly string[] SelectionModels = { "GtkNoSelection", "GtkSingleSelection", "GtkMultiSelection" };
	static readonly HashSet<string> ListViewClasses = new(StringComparer.Ordinal) { "GtkListView", "GtkGridView", "GtkColumnView" };
	/// <summary>Properties only <c>GtkSingleSelection</c> has; they go when it becomes another selection model.</summary>
	static readonly string[] SingleSelectionProperties = { "autoselect", "can-unselect", "selected" };

	static XElement? ModelProperty(XElement element)
		=> element.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "model"));

	static XElement? ModelOf(XElement element) => ModelProperty(element)?.Elements().FirstOrDefault(IsObject);

	/// <summary>The selection model a list, grid or column view is currently set to, or null: a view with no model, a
	/// model reference, or a model that is not a selection model (e.g. a bare string list, which GTK rejects).</summary>
	public string? GetSelectionModel(string id)
	{
		var element = Find(id);
		if (element == null || !ListViewClasses.Contains((string?)element.Attribute("class") ?? "")) return null;
		return SelectionModelObject(element) is { } model ? (string?)model.Attribute("class") : null;
	}

	/// <summary>The selection model object of a list view: the inline <c>model</c> object, or the object a text reference
	/// names, when it is a selection model; otherwise null.</summary>
	XElement? SelectionModelObject(XElement view)
	{
		var property = ModelProperty(view);
		if (property == null) return null;
		var model = property.Elements().FirstOrDefault(IsObject);
		if (model == null && property.Value.Trim() is { Length: > 0 } reference) model = Find(reference);
		return model != null && SelectionModels.Contains((string?)model.Attribute("class") ?? "") ? model : null;
	}

	/// <summary>Makes the view's selection model <paramref name="selectionClass"/> (<c>GtkNoSelection</c>,
	/// <c>GtkSingleSelection</c> or <c>GtkMultiSelection</c>), as one undo step. The inner model and any wrappers are kept;
	/// the single-selection-only properties go when it stops being single. A view whose model is not a selection model
	/// (a bare <c>GtkStringList</c> from an older document, or a model reference) gets one wrapped around it. Refused
	/// for an unknown class, an object that is not a list/grid/column view, or a view with no model at all.</summary>
	public bool SetSelectionModel(string id, string selectionClass)
	{
		var element = Find(id);
		if (!SelectionModels.Contains(selectionClass)) { Refusal = $"{selectionClass} is not a selection model (GtkNoSelection, GtkSingleSelection or GtkMultiSelection)."; return false; }
		if (element == null || !ListViewClasses.Contains((string?)element.Attribute("class") ?? "")) { Refusal = "Only a GtkListView, GtkGridView or GtkColumnView has a selection model."; return false; }
		var property = ModelProperty(element);
		if (property == null) { Refusal = "The view has no model to select from."; return false; }
		// An inline selection model, or a reference to one defined elsewhere (the class of the shared object changes).
		if (SelectionModelObject(element) is { } selection) {
			if ((string?)selection.Attribute("class") == selectionClass) return true;
			selection.SetAttributeValue("class", selectionClass);
			if (selectionClass != "GtkSingleSelection")
				selection.Elements().Where(e => e.Name.LocalName == "property" && SingleSelectionProperties.Any(n => SameName((string?)e.Attribute("name"), n))).ToList().ForEach(e => e.Remove());
			return Commit();
		}
		var current = ModelOf(element);
		// Wrap whatever the property holds: an object, or a reference to one.
		var wrapper = new XElement("object", new XAttribute("class", selectionClass), new XAttribute("id", UniqueId("selection")));
		var inner = new XElement("property", new XAttribute("name", "model"));
		if (current != null) { current.Remove(); inner.Add(current); }
		else if (property.Value.Trim().Length > 0) inner.Add(property.Value.Trim());
		else { Refusal = "The view has no model to select from."; return false; }
		wrapper.Add(inner);
		property.RemoveNodes();
		property.Add(wrapper);
		return Commit();
	}

	public const string Sorting = "sort";
	public const string Filtering = "filter";

	/// <summary>A string-list row's expression: the item's <c>string</c> (the item is a <c>GtkStringObject</c>).</summary>
	static XElement StringExpression(string propertyName)
		=> new("property", new XAttribute("name", propertyName),
			new XElement("lookup", new XAttribute("type", "GtkStringObject"), new XAttribute("name", "string")));

	static XElement ItemExpression(string propertyName, string itemType, string itemProperty)
		=> new("property", new XAttribute("name", propertyName),
			new XElement("lookup", new XAttribute("type", itemType), new XAttribute("name", itemProperty)));

	/// <summary>The sort or filter change a Model submenu command stands for: <c>model-add-sort</c>, <c>model-remove-sort</c>,
	/// <c>model-add-filter</c> and <c>model-remove-filter</c> map to (<see cref="Sorting"/> or <see cref="Filtering"/>, add or remove);
	/// null for any other command.</summary>
	public static (string Kind, bool Add)? ModelCommand(string command) => command switch {
		"model-add-sort" => (Sorting, true),
		"model-remove-sort" => (Sorting, false),
		"model-add-filter" => (Filtering, true),
		"model-remove-filter" => (Filtering, false),
		_ => null
	};

	/// <summary>The classes that hold a list-item <c>factory</c>: a list view, a grid view and a column view's column.</summary>
	static readonly HashSet<string> FactoryOwners = new(StringComparer.Ordinal) { "GtkListView", "GtkGridView", "GtkColumnViewColumn" };
	public const string BuilderFactory = "GtkBuilderListItemFactory";
	public const string SignalFactory = "GtkSignalListItemFactory";

	/// <summary>The factory class a Factory submenu command stands for: <c>factory-GtkBuilderListItemFactory</c> and
	/// <c>factory-GtkSignalListItemFactory</c> map to their class; null for any other command.</summary>
	public static string? FactoryCommand(string command) => command switch {
		"factory-" + BuilderFactory => BuilderFactory,
		"factory-" + SignalFactory => SignalFactory,
		_ => null
	};

	static XElement? FactoryProperty(XElement owner)
		=> owner.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "factory"));

	/// <summary>The class of the inline factory object of a list view, grid view or column, or null (none, a reference, or not such an object).</summary>
	public string? GetFactoryClass(string id)
	{
		var owner = Find(id);
		if (owner == null || !FactoryOwners.Contains((string?)owner.Attribute("class") ?? "")) return null;
		return FactoryProperty(owner)?.Elements().FirstOrDefault(IsObject) is { } factory ? (string?)factory.Attribute("class") : null;
	}

	/// <summary>Switches the object's list-item factory between a <c>GtkBuilderListItemFactory</c> (the XML cell template), a
	/// <c>GtkSignalListItemFactory</c> (cells built in code from its <c>setup</c> and <c>bind</c> signals), or a registered custom
	/// list-item factory GType, as one undo step. The
	/// signal factory gets <c>setup</c> and <c>bind</c> handlers named <c>&lt;factoryId&gt;_setup</c> / <c>_bind</c>, which the signal
	/// wiring turns into method stubs and connections. Switching back drops the factory's signals from the document, not the
	/// methods from the user's class. Refused for an unknown class, an object that has no factory (a column view's factories
	/// are its columns'), or a factory that is a reference to an object defined elsewhere; choosing the current class is a no-op.</summary>
	public bool SetFactoryClass(string id, string factoryClass)
	{
		factoryClass = (factoryClass ?? "").Trim();
		if (factoryClass == "GtkListItemFactory") { Refusal = "GtkListItemFactory is abstract; choose GtkBuilderListItemFactory, GtkSignalListItemFactory, or a registered concrete subclass."; return false; }
		if (factoryClass != BuilderFactory && factoryClass != SignalFactory && !IsIdentifier(factoryClass)) { Refusal = $"'{factoryClass}' is not a list-item factory GType name (letters, digits and underscores)."; return false; }
		var owner = Find(id);
		var ownerClass = owner == null ? "" : (string?)owner.Attribute("class") ?? "";
		if (ownerClass == "GtkColumnView") { Refusal = "A GtkColumnView's factories belong to its columns: select a column."; return false; }
		if (owner == null || !FactoryOwners.Contains(ownerClass)) { Refusal = "Only a GtkListView, GtkGridView or GtkColumnViewColumn has a list-item factory."; return false; }
		var property = FactoryProperty(owner);
		var current = property?.Elements().FirstOrDefault(IsObject);
		if (current != null && (string?)current.Attribute("class") == factoryClass) return true;
		if (property != null && current == null && property.Value.Trim().Length > 0) { Refusal = "The factory is a reference to an object defined elsewhere; switch it there."; return false; }
		XElement factory;
		if (factoryClass == BuilderFactory) factory = ListFactoryProperty().Elements().First();
		else if (factoryClass == SignalFactory) {
			var factoryId = UniqueId("signalFactory");
			factory = new XElement("object", new XAttribute("class", SignalFactory), new XAttribute("id", factoryId),
				new XElement("signal", new XAttribute("name", "setup"), new XAttribute("handler", factoryId + "_setup")),
				new XElement("signal", new XAttribute("name", "bind"), new XAttribute("handler", factoryId + "_bind")));
		} else factory = new XElement("object", new XAttribute("class", factoryClass), new XAttribute("id", UniqueId("listItemFactory")));
		if (property == null) { property = new XElement("property", new XAttribute("name", "factory")); owner.Add(property); }
		property.RemoveNodes();
		property.Add(factory);
		return Commit();
	}

	public const string StringListModel = "GtkStringList";
	public const string ListStoreModel = "GListStore";

	/// <summary>The data model class a Model data submenu command stands for: <c>model-data-GtkStringList</c> and
	/// <c>model-data-GListStore</c> map to their class; null for any other command.</summary>
	public static string? ModelDataCommand(string command) => command switch {
		"model-data-" + StringListModel => StringListModel,
		"model-data-" + ListStoreModel => ListStoreModel,
		_ => null
	};

	/// <summary>The innermost model of a list view's inline chain (below any selection, sort, filter or other wrapper) and the
	/// property that holds it; null when the chain ends in a reference, or there is no model.</summary>
	(XElement Holder, XElement Model)? InnermostModel(XElement view)
	{
		var holder = ModelProperty(view);
		var model = holder?.Elements().FirstOrDefault(IsObject);
		while (holder != null && model != null && ModelWrappers.Contains((string?)model.Attribute("class") ?? "")) {
			holder = ModelProperty(model);
			model = holder?.Elements().FirstOrDefault(IsObject);
		}
		return holder != null && model != null ? (holder, model) : null;
	}

	/// <summary>The class of the list view's innermost inline data model (<c>GtkStringList</c>, <c>GListStore</c> or another), or null.</summary>
	public string? GetModelData(string id)
		=> Find(id) is { } view && ListViewClasses.Contains((string?)view.Attribute("class") ?? "") && InnermostModel(view) is { } inner ? (string?)inner.Model.Attribute("class") : null;

	/// <summary>Whether the list view's items are strings: a <c>GtkStringList</c>, or a <c>GListStore</c> whose item type is
	/// <c>GtkStringObject</c> (the type the starter cell and the generated sorters and filters read). A model reference is
	/// not known to be anything else, so it counts as strings; no model at all does not.</summary>
	bool ItemsAreStrings(XElement view)
	{
		var property = ModelProperty(view);
		if (property == null) return false;
		if (property.Elements().FirstOrDefault(IsObject) == null) return true; // a reference: assumed
		if (InnermostModel(view) is not { } inner) return true;              // a chain ending in a reference
		return (string?)inner.Model.Attribute("class") switch {
			StringListModel => true,
			ListStoreModel => (ItemTypeOf(inner.Model) ?? "GObject") == "GtkStringObject",
			_ => false
		};
	}

	static string? ItemTypeOf(XElement store)
		=> store.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "item-type"))?.Value.Trim();

	/// <summary>Switches the list view's innermost inline data model between a <c>GtkStringList</c> (strings in the document) and a
	/// <c>GListStore</c> (filled by code: GtkBuilder cannot add items to a store, so only its <c>item-type</c> is declared), as one
	/// undo step. The new model keeps the old one's id, so references to it stay valid; a store starts as <c>GtkStringObject</c>
	/// items, which the starter cell, sorters and filters read, and a string list starts with two items. Going to a store drops
	/// the string items (undo restores them). Refused for an unknown class, an object that is not a list view, or a view
	/// with no inline model (a reference is switched where it is defined); the class already in use is a no-op.</summary>
	public bool SetModelData(string id, string modelClass)
	{
		if (modelClass != StringListModel && modelClass != ListStoreModel) { Refusal = $"{modelClass} is not a data model the designer switches to (GtkStringList or GListStore)."; return false; }
		var view = Find(id);
		if (view == null || !ListViewClasses.Contains((string?)view.Attribute("class") ?? "")) { Refusal = "Only a GtkListView, GtkGridView or GtkColumnView has a data model."; return false; }
		if (InnermostModel(view) is not { } inner) { Refusal = "The view has no inline model to switch (a model reference is edited where it is defined)."; return false; }
		if ((string?)inner.Model.Attribute("class") == modelClass) return true;
		var modelId = (string?)inner.Model.Attribute("id") is { } old ? new XAttribute("id", old) : null;
		XElement replacement;
		if (modelClass == ListStoreModel)
			replacement = new XElement("object", new XAttribute("class", ListStoreModel), modelId,
				new XElement("property", new XAttribute("name", "item-type"), "GtkStringObject"));
		else
			replacement = new XElement("object", new XAttribute("class", StringListModel), modelId,
				new XElement("items", new XElement("item", new XAttribute("translatable", "yes"), "Item 1"), new XElement("item", new XAttribute("translatable", "yes"), "Item 2")));
		inner.Holder.RemoveNodes();
		inner.Holder.Add(replacement);
		return Commit();
	}

	/// <summary>The <c>GListStore</c> a list view's chain ends in, or the object itself when it is a store.</summary>
	XElement? ListStoreOf(XElement element)
	{
		if ((string?)element.Attribute("class") == ListStoreModel) return element;
		return ListViewClasses.Contains((string?)element.Attribute("class") ?? "") && InnermostModel(element) is { } inner
			&& (string?)inner.Model.Attribute("class") == ListStoreModel ? inner.Model : null;
	}

	/// <summary>The <c>item-type</c> of a <c>GListStore</c> (selected as itself, or reached from its list view): a GType name, "" when
	/// it is not set (GObject, the default), null when there is no store.</summary>
	public string? GetItemType(string id)
		=> Find(id) is { } element && ListStoreOf(element) is { } store ? ItemTypeOf(store) ?? "" : null;

	/// <summary>Sets a list store's <c>item-type</c> to a GType name (a type the application registers before the UI is built,
	/// or one of GTK's, such as <c>GtkStringObject</c>), as one undo step; an empty name removes it (GObject). Refused for a name
	/// that is not a GType identifier, or when there is no store.</summary>
	public bool SetItemType(string id, string typeName)
	{
		typeName = (typeName ?? "").Trim();
		if (typeName.Length > 0 && !IsIdentifier(typeName)) { Refusal = $"'{typeName}' is not a GType name (letters, digits and underscores)."; return false; }
		if (Find(id) is not { } element || ListStoreOf(element) is not { } store) { Refusal = "There is no GListStore to set an item type on."; return false; }
		var property = store.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "item-type"));
		if ((property?.Value.Trim() ?? "") == typeName) return true;
		property?.Remove();
		if (typeName.Length > 0) store.AddFirst(new XElement("property", new XAttribute("name", "item-type"), typeName));
		return Commit();
	}

	/// <summary>Returns the item property used by the selected builder factory, sorter or filter. String lists always use
	/// <c>string</c>; a custom object store returns null until its property is chosen.</summary>
	public string? GetItemProperty(string id)
	{
		if (Find(id) is not { } element) return null;
		var view = ListViewClasses.Contains((string?)element.Attribute("class") ?? "") ? element : ColumnViewOf(element);
		if (view == null) return null;
		if (ItemsAreStrings(view)) return "string";
		return ExpressionOf(view)?.Property;
	}

	/// <summary>Sets the property of a non-string <c>GListStore</c> item that its builder factory, string sorter and string
	/// filter read. The same typed lookup is written everywhere, keeping the item presentation, filtering and sorting in
	/// agreement. The application must register the selected item GType before loading the UI.</summary>
	public bool SetItemProperty(string id, string propertyName)
	{
		propertyName = (propertyName ?? "").Trim();
		if (!IsGObjectPropertyName(propertyName)) { Refusal = $"'{propertyName}' is not a property name (letters, digits, underscores and hyphens)."; return false; }
		if (Find(id) is not { } selected) { Refusal = "There is no selected list model to set an item property on."; return false; }
		var view = ListViewClasses.Contains((string?)selected.Attribute("class") ?? "") ? selected : ColumnViewOf(selected);
		if (view == null || ListStoreOf(view) is not { } store) { Refusal = "Choose a list, grid or column view backed by an inline GListStore."; return false; }
		var itemType = ItemTypeOf(store);
		if (string.IsNullOrWhiteSpace(itemType) || itemType == "GtkStringObject") { Refusal = "Set the GListStore item type to the application's GType before choosing its property."; return false; }
		var owners = (string?)selected.Attribute("class") == "GtkColumnViewColumn"
			? new[] { selected }
			: (string?)view.Attribute("class") == "GtkColumnView"
				? view.Elements("child").Elements("object").Where(column => (string?)column.Attribute("class") == "GtkColumnViewColumn").ToArray()
				: FactoryOwners.Contains((string?)view.Attribute("class") ?? "") ? new[] { view } : Array.Empty<XElement>();
		if (owners.Length == 0) { Refusal = "The selected view has no item factory to bind to the object's property."; return false; }
		if (owners.Any(owner => FactoryElement(owner) is not { })) { Refusal = "A typed item property needs a GtkBuilderListItemFactory; switch the selected factory from signals to a builder template first."; return false; }
		foreach (var owner in owners) SetFactoryTemplate(owner, ItemFactoryTemplate(itemType, propertyName));
		foreach (var expression in ExpressionsIn(view)) SetExpression(expression, itemType, propertyName);
		return Commit();
	}

	static (string Type, string Property)? ExpressionOf(XElement view)
	{
		var lookup = ExpressionsIn(view).Select(expression => expression.Elements().FirstOrDefault(e => e.Name.LocalName == "lookup"))
			.FirstOrDefault(lookup => lookup?.Attribute("type") != null && lookup.Attribute("name") != null);
		if (lookup != null) return ((string)lookup.Attribute("type")!, (string)lookup.Attribute("name")!);
		var owners = (string?)view.Attribute("class") == "GtkColumnView"
			? view.Elements("child").Elements("object").Where(column => (string?)column.Attribute("class") == "GtkColumnViewColumn")
			: FactoryOwners.Contains((string?)view.Attribute("class") ?? "") ? new[] { view } : Array.Empty<XElement>();
		foreach (var owner in owners) {
			var bytes = FactoryElement(owner)?.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "bytes"))?.Value;
			if (string.IsNullOrWhiteSpace(bytes)) continue;
			try {
				var itemLookup = XDocument.Parse(bytes).Descendants("lookup").FirstOrDefault(e => e.Attribute("type") != null && e.Attribute("name") != null);
				if (itemLookup != null) return ((string)itemLookup.Attribute("type")!, (string)itemLookup.Attribute("name")!);
			} catch (XmlException) { }
		}
		return null;
	}

	static IEnumerable<XElement> ExpressionsIn(XElement view)
		=> view.DescendantsAndSelf("object").Where(o => (string?)o.Attribute("class") is "GtkStringSorter" or "GtkStringFilter")
			.SelectMany(o => o.Elements().Where(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "expression")));

	static void SetExpression(XElement expression, string itemType, string itemProperty)
	{
		expression.RemoveNodes();
		expression.Add(new XElement("lookup", new XAttribute("type", itemType), new XAttribute("name", itemProperty)));
	}

	XElement? DisplayExpression(XElement view, string propertyName)
	{
		if (ItemsAreStrings(view)) return StringExpression(propertyName);
		var itemType = ListStoreOf(view) is { } store ? ItemTypeOf(store) : null;
		return ExpressionOf(view) is { } expression && expression.Type == itemType ? ItemExpression(propertyName, expression.Type, expression.Property) : null;
	}

	/// <summary>The column view that owns a <c>GtkColumnViewColumn</c> object, or null.</summary>
	XElement? ColumnViewOf(XElement column)
		=> (string?)column.Attribute("class") == "GtkColumnViewColumn" && column.Parent is { Name.LocalName: "child" } wrapper
			&& wrapper.Parent is { } view && (string?)view.Attribute("class") == "GtkColumnView" ? view : null;

	/// <summary>The sort-column command a context-menu entry stands for: <c>column-sortable-on</c> is true, <c>column-sortable-off</c>
	/// is false; null for any other command.</summary>
	public static bool? ColumnSortCommand(string command) => command switch {
		"column-sortable-on" => true,
		"column-sortable-off" => false,
		_ => null
	};

	/// <summary>Whether a <c>GtkColumnViewColumn</c> has a sorter (its header then sorts the view); null when the object is not a
	/// column of a column view.</summary>
	public bool? GetColumnSortable(string id)
		=> Find(id) is { } column && ColumnViewOf(column) != null
			? column.Elements().Any(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "sorter"))
			: null;

	/// <summary>Makes a column sortable or not, as one undo step. Sortable gives the column a <c>GtkStringSorter</c> on the item's
	/// string and makes sure the view's model chain has a sort model driven by the column view's own sorter (it adds one with
	/// <see cref="AddModelWrapper"/> when the model is inline and has none; a model reference is assumed to be wired where it is
	/// defined). The sorter is generated for string lists: when the inline chain ends in another model class the item type is
	/// unknown and the column is refused, to set its sorter in the source. Not sortable removes the column's sorter and leaves the
	/// sort model, which other columns may use. Refused for an object that is not a column of a column view.</summary>
	public bool SetColumnSortable(string id, bool sortable)
	{
		var column = Find(id);
		if (column == null || ColumnViewOf(column) is not { } view) { Refusal = "Only a GtkColumnViewColumn of a GtkColumnView can be sortable."; return false; }
		var existing = column.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "sorter"));
		if (!sortable) {
			if (existing == null) return true;
			existing.Remove();
			return Commit();
		}
		if (existing != null) return true;
		var chain = GetModelChain(IdOf(view) ?? "");
		var expression = DisplayExpression(view, "expression");
		if (expression == null) {
			Refusal = $"The view's items are {(chain == null ? "unknown" : chain[^1])}, not strings: set an item property before adding a column sorter.";
			return false;
		}
		var needsSortModel = chain != null && !chain.Contains("GtkSortListModel");
		var viewId = IdOf(view) ?? "";
		return Batch(() => {
			column.Add(new XElement("property", new XAttribute("name", "sorter"),
				new XElement("object", new XAttribute("class", "GtkStringSorter"), new XAttribute("id", UniqueId("stringSorter")), expression)));
			return Commit() && (!needsSortModel || AddModelWrapper(viewId, Sorting));
		});
	}

	/// <summary>The classes of a list, grid or column view's model chain, outermost first (for example
	/// <c>GtkSingleSelection, GtkSortListModel, GtkFilterListModel, GtkStringList</c>); it stops at the first model that is
	/// not an inline object or not a wrapper. Null when the object is not a list view or has no model.</summary>
	public IReadOnlyList<string>? GetModelChain(string id)
	{
		var element = Find(id);
		if (element == null || !ListViewClasses.Contains((string?)element.Attribute("class") ?? "")) return null;
		var chain = new List<string>();
		for (var model = ModelOf(element); model != null; model = ModelWrappers.Contains((string?)model.Attribute("class") ?? "") ? ModelOf(model) : null)
			chain.Add((string?)model.Attribute("class") ?? "");
		return chain.Count == 0 ? null : chain;
	}

	/// <summary>The property that holds the model a sort or filter wrapper goes around, and that model: below the view's
	/// selection model (if any), so the chain reads selection, sort, filter, data. <paramref name="below"/> names the
	/// wrapper classes to step over first (the sort model, when a filter is being added beneath it).</summary>
	(XElement Holder, XElement? Model) WrapPoint(XElement view, params string[] below)
	{
		var holder = ModelProperty(view)!;
		var model = holder.Elements().FirstOrDefault(IsObject);
		while (model != null && (string?)model.Attribute("class") is { } name && (SelectionModels.Contains(name) || below.Contains(name))) {
			// A wrapper with no model of its own has nothing to wrap; look, never add a property to it.
			if (ModelProperty(model) is not { } next) return (holder, null);
			holder = next;
			model = holder.Elements().FirstOrDefault(IsObject);
		}
		return (holder, model);
	}

	/// <summary>Puts a <c>GtkSortListModel</c> (<paramref name="kind"/> <see cref="Sorting"/>) or a <c>GtkFilterListModel</c>
	/// (<see cref="Filtering"/>) into the view's model chain as one undo step: selection, sort, filter, data - the filter
	/// narrows the data and the sort orders what is left. A sort model gets a <c>GtkStringSorter</c> on the item's string (a
	/// <c>GtkColumnView</c>'s gets the view's own sorter, so its column headers drive it), a filter model a
	/// <c>GtkStringFilter</c> on the item's string (its <c>search</c> is set by code). Refused when the view has no inline
	/// model to wrap, or the chain already has one of that kind.</summary>
	public bool AddModelWrapper(string id, string kind)
	{
		var view = Find(id);
		if (kind != Sorting && kind != Filtering) { Refusal = $"'{kind}' is not a model wrapper (sort or filter)."; return false; }
		if (view == null || !ListViewClasses.Contains((string?)view.Attribute("class") ?? "")) { Refusal = "Only a GtkListView, GtkGridView or GtkColumnView has a model chain."; return false; }
		var chain = GetModelChain(id);
		if (chain == null) { Refusal = "The view has no inline model to sort or filter (a model reference is edited where it is defined)."; return false; }
		var className = kind == Sorting ? "GtkSortListModel" : "GtkFilterListModel";
		if (chain.Contains(className)) { Refusal = $"The view's model already has a {className}."; return false; }
		// The sort model of a column view names the view.
		if (kind == Sorting && (string?)view.Attribute("class") == "GtkColumnView" && IsAnonymous(id)) {
			Refusal = "The sort model has to name the GtkColumnView, which has no ID. Give it one in the Properties pad first.";
			return false;
		}
		// A string sorter or filter reads the item's string; a column view's sort model is driven by its own sorter and reads nothing.
		var expression = DisplayExpression(view, "expression");
		if (expression == null && !(kind == Sorting && (string?)view.Attribute("class") == "GtkColumnView")) {
			Refusal = "The view's items are not strings: set an item property before adding the sort or filter model.";
			return false;
		}
		var (holder, model) = kind == Sorting ? WrapPoint(view) : WrapPoint(view, "GtkSortListModel");
		if (model == null) { Refusal = "The view has no model to wrap."; return false; }
		var wrapper = new XElement("object", new XAttribute("class", className), new XAttribute("id", UniqueId(kind == Sorting ? "sortModel" : "filterModel")));
		var inner = new XElement("property", new XAttribute("name", "model"));
		model.Remove();
		inner.Add(model);
		wrapper.Add(inner);
		if (kind == Filtering) {
			var filter = new XElement("object", new XAttribute("class", "GtkStringFilter"), new XAttribute("id", UniqueId("stringFilter")),
				expression!, new XElement("property", new XAttribute("name", "ignore-case"), "true"));
			wrapper.Add(new XElement("property", new XAttribute("name", "filter"), filter));
		} else if ((string?)view.Attribute("class") == "GtkColumnView") {
			// The column headers' sorter drives the model: <binding name="sorter"><lookup name="sorter">columnView</lookup>.
			wrapper.Add(new XElement("binding", new XAttribute("name", "sorter"), new XElement("lookup", new XAttribute("name", "sorter"), id)));
		} else {
			wrapper.Add(new XElement("property", new XAttribute("name", "sorter"),
				new XElement("object", new XAttribute("class", "GtkStringSorter"), new XAttribute("id", UniqueId("stringSorter")), expression!)));
		}
		holder.RemoveNodes();
		holder.Add(wrapper);
		return Commit();
	}

	/// <summary>Takes the sort (or filter) model out of the view's chain, leaving what it wrapped where it was, as one undo
	/// step. Refused when the chain has none.</summary>
	public bool RemoveModelWrapper(string id, string kind)
	{
		var view = Find(id);
		if (kind != Sorting && kind != Filtering) { Refusal = $"'{kind}' is not a model wrapper (sort or filter)."; return false; }
		if (view == null || !ListViewClasses.Contains((string?)view.Attribute("class") ?? "")) { Refusal = "Only a GtkListView, GtkGridView or GtkColumnView has a model chain."; return false; }
		var className = kind == Sorting ? "GtkSortListModel" : "GtkFilterListModel";
		var holder = ModelProperty(view);
		var model = holder?.Elements().FirstOrDefault(IsObject);
		while (holder != null && model != null) {
			if ((string?)model.Attribute("class") == className) {
				var innerProperty = ModelProperty(model);
				var inner = innerProperty?.Elements().FirstOrDefault(IsObject);
				var reference = innerProperty?.Nodes().OfType<XText>().Select(t => t.Value.Trim()).FirstOrDefault(t => t.Length > 0);
				// A wrapper with nothing inside leaves nothing to put back: the property goes, not an empty one.
				if (inner == null && reference == null) holder.Remove();
				else {
					holder.RemoveNodes();
					if (inner != null) holder.Add(new XElement(inner)); else holder.Add(reference!);
				}
				return Commit();
			}
			if (!ModelWrappers.Contains((string?)model.Attribute("class") ?? "")) break;
			holder = ModelProperty(model);
			model = holder?.Elements().FirstOrDefault(IsObject);
		}
		Refusal = $"The view's model has no {className} to remove.";
		return false;
	}

	/// <summary>The class whose items the Items row edits for <paramref name="id"/>, or null.</summary>
	public string? ItemsModelClass(string id)
	{
		var element = Find(id);
		return element == null ? null : (string?)ItemsHolder(element)?.Attribute("class");
	}

	public IReadOnlyList<string>? GetItems(string id)
	{
		var element = Find(id);
		var holder = element == null ? null : ItemsHolder(element);
		if (holder == null) return null;
		return holder.Elements().Where(e => e.Name.LocalName == "items").SelectMany(i => i.Elements())
			.Where(e => e.Name.LocalName == "item").Select(e => e.Value).ToList();
	}

	/// <summary>Replaces the items holder's <c>&lt;items&gt;</c> with <paramref name="items"/>, in
	/// order, as one undo step. An entry with a SourceIndex keeps that item element's attributes
	/// (translatable, context, comments) with the new text; a new entry is <c>translatable="yes"</c>
	/// like other user-visible strings; an empty list removes <c>&lt;items&gt;</c>. A drop-down without a
	/// model gets an inline GtkStringList: GTK refuses <c>&lt;items&gt;</c> in the drop-down itself, which
	/// earlier versions of the designer wrote, so an edit also moves such a list into the model.</summary>
	public bool SetItems(string id, IReadOnlyList<(int SourceIndex, string Text)> items)
	{
		var element = Find(id);
		var holder = element == null ? null : ItemsHolder(element);
		if (holder == null) return false;
		var current = holder.Elements().Where(e => e.Name.LocalName == "items").SelectMany(i => i.Elements())
			.Where(e => e.Name.LocalName == "item").Select(e => e.Value).ToList();
		var sources = items.Where(item => item.SourceIndex >= 0).Select(item => item.SourceIndex).ToList();
		if (sources.Any(index => index >= current.Count) || sources.Distinct().Count() != sources.Count) return false;
		var oldItems = holder.Elements().Where(e => e.Name.LocalName == "items").SelectMany(i => i.Elements())
			.Where(e => e.Name.LocalName == "item").ToList();
		var rebuilt = items.Select(item => {
			var copy = item.SourceIndex >= 0 ? new XElement(oldItems[item.SourceIndex]) : new XElement("item", new XAttribute("translatable", "yes"));
			copy.Value = item.Text ?? "";
			return copy;
		}).ToList();
		if (rebuilt.Select(e => e.ToString()).SequenceEqual(oldItems.Select(e => e.ToString()))) return true;
		var lists = holder.Elements().Where(e => e.Name.LocalName == "items").ToList();
		if ((string?)holder.Attribute("class") == "GtkDropDown") {
			var model = rebuilt.Count == 0 ? null : new XElement("property", new XAttribute("name", "model"),
				new XElement("object", new XAttribute("class", "GtkStringList"), new XAttribute("id", UniqueId("listModel")), new XElement("items", rebuilt)));
			if (model != null && lists.Count > 0) { lists[0].ReplaceWith(model); lists.RemoveAt(0); }
			else if (model != null) holder.Add(model);
			lists.ForEach(list => list.Remove());
		}
		else if (rebuilt.Count == 0) lists.ForEach(list => list.Remove());
		else if (lists.Count == 0) holder.Add(new XElement("items", rebuilt));
		else {
			lists.Skip(1).ToList().ForEach(list => list.Remove());
			lists[0].ReplaceNodes(rebuilt);
		}
		return Commit();
	}

	/// <summary>The CSS classes the object's <c>&lt;style&gt;</c> gives it, in order.</summary>
	public IReadOnlyList<string> GetStyleClasses(string id)
		=> Find(id) is { } element ? StyleClassElements(element).Select(e => (string?)e.Attribute("name") ?? "").ToList() : Array.Empty<string>();

	static List<XElement> StyleClassElements(XElement element)
		=> element.Elements().Where(e => e.Name.LocalName == "style").SelectMany(s => s.Elements()).Where(e => e.Name.LocalName == "class").ToList();

	/// <summary>Replaces the object's style classes, in order, as one undo step. An entry with a SourceIndex keeps that
	/// element; the last class takes an otherwise empty <c>&lt;style&gt;</c> with it.</summary>
	public bool SetStyleClasses(string id, IReadOnlyList<(int SourceIndex, string Text)> classes)
	{
		Refusal = "";
		if (Find(id) is not { } element) return false;
		var old = StyleClassElements(element);
		var sources = classes.Where(c => c.SourceIndex >= 0).Select(c => c.SourceIndex).ToList();
		if (sources.Any(index => index >= old.Count) || sources.Distinct().Count() != sources.Count) return false;
		var names = classes.Select(c => c.Text.Trim()).ToList();
		if (names.FirstOrDefault(n => n.Length == 0 || n.Any(c => c == '.' || char.IsWhiteSpace(c))) is { } bad) {
			Refusal = bad.Length == 0 ? "A style class needs a name." : $"'{bad}' is not a style class: write one name per entry, without a dot or spaces.";
			return false;
		}
		if (names.GroupBy(n => n, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } repeated) {
			Refusal = $"The style class '{repeated.Key}' is listed twice.";
			return false;
		}
		if (names.SequenceEqual(old.Select(e => (string?)e.Attribute("name") ?? ""), StringComparer.Ordinal)) return true;
		var rebuilt = classes.Select((c, i) => {
			var entry = c.SourceIndex >= 0 ? new XElement(old[c.SourceIndex]) : new XElement("class");
			entry.SetAttributeValue("name", names[i]);
			return entry;
		}).ToList();
		var style = old.FirstOrDefault()?.Parent ?? element.Elements().FirstOrDefault(e => e.Name.LocalName == "style");
		if (style == null && rebuilt.Count > 0) element.Add(style = new XElement("style"));
		// Kept in the place of the old entries, so the comments and line breaks around them stay.
		for (var i = 0; i < Math.Min(old.Count, rebuilt.Count); i++) old[i].ReplaceWith(rebuilt[i]);
		foreach (var gone in old.Skip(rebuilt.Count)) {
			if (gone.PreviousNode is XText space && string.IsNullOrWhiteSpace(space.Value)) space.Remove();
			gone.Remove();
		}
		if (rebuilt.Count > old.Count) {
			if (old.Count > 0) {
				var last = rebuilt[old.Count - 1];
				var separator = (last.PreviousNode as XText)?.Value;
				foreach (var added in rebuilt.Skip(old.Count)) {
					last.AddAfterSelf(added);
					if (separator != null && string.IsNullOrWhiteSpace(separator)) added.AddBeforeSelf(new XText(separator));
					last = added;
				}
			} else style!.Add(rebuilt);
		}
		foreach (var empty in element.Elements().Where(e => e.Name.LocalName == "style" && !e.Nodes().Any(n => n is not XText)).ToList()) empty.Remove();
		return Commit();
	}

	/// <summary>The &lt;bytes&gt; template of the object's GtkBuilderListItemFactory (the cell
	/// markup a list/grid/column view builds for each item), or null when it has no such factory.</summary>
	public string? GetFactoryTemplate(string id)
		=> FactoryElement(id)?.Elements()
			.FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "bytes"))?.Value;

	/// <summary>Replaces the factory template as one undo step. The text must parse as XML, because
	/// GtkBuilder hands it straight to a nested builder.</summary>
	public bool SetFactoryTemplate(string id, string template)
	{
		var factory = FactoryElement(id);
		if (factory == null || string.IsNullOrWhiteSpace(template)) return false;
		try { XDocument.Parse(template); }
		catch (XmlException ex) { Refusal = "The factory template is not valid XML: " + ex.Message; return false; }
		var property = factory.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "bytes"));
		if (property != null) {
			if (property.Value == template) return true;
			property.Value = template;
		} else factory.Add(new XElement("property", new XAttribute("name", "bytes"), template));
		return Commit();
	}

	static void SetFactoryTemplate(XElement owner, string template)
	{
		var factory = FactoryElement(owner)!;
		var property = factory.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "bytes"));
		if (property == null) factory.Add(new XElement("property", new XAttribute("name", "bytes"), template));
		else property.Value = template;
	}

	static XElement? MenuProperty(XElement element)
		=> element.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "menu-model"));

	/// <summary>The menu definition (<c>&lt;menu&gt;</c>) of the object's <c>menu-model</c> property: inside the property, or the
	/// one beside the objects that it names. GtkBuilder parses menus as XML tags, not as a Gio.Menu object.</summary>
	static XElement? MenuElement(XElement element)
		=> MenuProperty(element) is not { } property ? null
			: property.Elements().FirstOrDefault(e => e.Name.LocalName == "menu")
				?? element.Document?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "menu" && (string?)e.Attribute("id") == property.Value.Trim());

	/// <summary>The menu as a tree of items, sections and submenus (the shared designer menu model);
	/// each entry's <c>SourceIndex</c> is its index among its parent's entries. Null when the object
	/// has no menu.</summary>
	public IReadOnlyList<DesignerMenuNode>? GetMenuItems(string id)
		=> Find(id) is { } element && MenuElement(element) is { } menu ? ReadMenuEntries(menu) : null;

	static List<DesignerMenuNode> ReadMenuEntries(XElement container)
		=> MenuEntries(container).Select((entry, index) => {
			var node = new DesignerMenuNode { SourceIndex = index, Kind = entry.Name.LocalName, Label = MenuAttribute(entry, "label") };
			if (node.IsContainer) node.Children = ReadMenuEntries(entry);
			else { node.Action = MenuAttribute(entry, "action"); node.Target = MenuAttribute(entry, "target"); node.State = MenuAttribute(entry, "state"); }
			return node;
		}).ToList();

	static List<XElement> MenuEntries(XElement container)
		=> container.Elements().Where(e => DesignerMenuNode.IsKnownKind(e.Name.LocalName)).ToList();

	/// <summary>Replaces the menu's entries as one undo step. An entry with a SourceIndex of the same
	/// kind keeps that entry's other attributes and unmodelled children; an object without a menu gets one; an empty action removes the
	/// action attribute. False for an unknown kind, an out-of-range or repeated source index, or an
	/// item that holds children.</summary>
	public bool SetMenuItems(string id, IReadOnlyList<DesignerMenuNode> items)
	{
		Refusal = "";
		if (Find(id) is not { } element) return false;
		var menu = MenuElement(element);
		var property = MenuProperty(element);
		if (menu == null && property != null && property.Value.Trim() is { Length: > 0 } name) {
			Refusal = $"The menu '{name}' is not in this file.";
			return false;
		}
		var isNew = menu == null;
		if (isNew && items.Count == 0) return true;
		menu ??= new XElement("menu");
		var old = MenuEntries(menu);
		var rebuilt = RebuildMenuEntries(items, old);
		if (rebuilt == null) return false;
		// Compared as a model, not as text: the document keeps whitespace between elements, so a rebuilt
		// section never serialises equal to its original even when nothing changed.
		if (SameMenu(items, ReadMenuEntries(menu))) return true;
		old.ForEach(entry => entry.Remove());
		menu.Add(rebuilt);
		if (isNew) {
			if (property == null) element.AddFirst(property = new XElement("property", new XAttribute("name", "menu-model")));
			property.Add(menu);
		}
		return Commit();
	}

	static bool SameMenu(IReadOnlyList<DesignerMenuNode> edited, IReadOnlyList<DesignerMenuNode> current)
		=> edited.Count == current.Count && edited.Select((node, index) => node.SourceIndex == index && node.Kind == current[index].Kind
			&& node.Label == current[index].Label && (node.IsContainer ? SameMenu(node.Children, current[index].Children) : node.Action == current[index].Action && node.Target == current[index].Target && node.State == current[index].State)).All(same => same);

	static List<XElement>? RebuildMenuEntries(IReadOnlyList<DesignerMenuNode> nodes, IReadOnlyList<XElement> old)
	{
		var sources = nodes.Where(node => node.SourceIndex >= 0).Select(node => node.SourceIndex).ToList();
		if (sources.Any(index => index >= old.Count) || sources.Distinct().Count() != sources.Count) return null;
		var result = new List<XElement>();
		foreach (var node in nodes) {
			if (!DesignerMenuNode.IsKnownKind(node.Kind) || (!node.IsContainer && node.Children.Count > 0)) return null;
			var source = node.SourceIndex >= 0 && old[node.SourceIndex].Name.LocalName == node.Kind ? old[node.SourceIndex] : null;
			var copy = source != null ? new XElement(source) : new XElement(node.Kind);
			SetMenuAttribute(copy, "label", node.Label);
			if (node.IsContainer) {
				var oldChildren = MenuEntries(copy);
				var children = RebuildMenuEntries(node.Children, oldChildren);
				if (children == null) return null;
				oldChildren.ForEach(entry => entry.Remove());
				copy.Add(children);
			} else { SetMenuAttribute(copy, "action", node.Action); SetMenuAttribute(copy, "target", node.Target); SetMenuAttribute(copy, "state", node.State); }
			result.Add(copy);
		}
		return result;
	}

	static string MenuAttribute(XElement item, string name)
		=> item.Elements().FirstOrDefault(e => e.Name.LocalName == "attribute" && (string?)e.Attribute("name") == name)?.Value ?? "";

	static void SetMenuAttribute(XElement item, string name, string value)
	{
		var attribute = item.Elements().FirstOrDefault(e => e.Name.LocalName == "attribute" && (string?)e.Attribute("name") == name);
		if (string.IsNullOrEmpty(value)) attribute?.Remove();
		else if (attribute == null) item.Add(new XElement("attribute", new XAttribute("name", name), value));
		else attribute.Value = value;
	}

	/// <summary>The inline GtkBuilderListItemFactory held by the object's <c>factory</c> property.</summary>
	XElement? FactoryElement(string id)
		=> Find(id) is { } element ? FactoryElement(element) : null;

	static XElement? FactoryElement(XElement element)
	{
		var property = element?.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), "factory"));
		var factory = property?.Elements().FirstOrDefault(IsObject);
		return factory != null && (string?)factory.Attribute("class") == "GtkBuilderListItemFactory" ? factory : null;
	}

	public bool Unwrap(string id)
	{
		if (Find(id) is not { Parent: { Name.LocalName: "child", Parent: { } parent } wrapper } container)
			return false;
		var children = container.Elements().Where(e => e.Name.LocalName == "child" && e.Elements().Any(IsObject)).ToList();
		var heldObjects = container.Elements().Where(e => e.Name.LocalName == "property").SelectMany(p => p.Elements()).Any(IsObject);
		if (children.Count == 0 || heldObjects || children.Any(c => c.Elements().Count(IsObject) != 1)
			|| (string?)parent.Attribute("class") is { } parentClass && SingleChildClasses.Contains(parentClass) && children.Count != 1)
			return false;
		var layout = container.Elements().FirstOrDefault(e => e.Name.LocalName == "layout");
		foreach (var child in children) {
			TakeOut(child);
			var obj = child.Elements().First(IsObject);
			obj.Elements().Where(e => e.Name.LocalName == "layout").Remove();
			if (children.Count == 1 && layout != null)
				obj.Add(new XElement(layout));
			wrapper.AddBeforeSelf(child);
		}
		wrapper.Remove();
		return Commit();
	}

	/// <summary>Opens an empty row above (or column left of) a GtkGrid child: the child and every sibling placed at or
	/// after that line shift by one, and a sibling spanning the line grows by one. One undo step.</summary>
	public bool InsertGridTrack(string id, bool row)
	{
		if (Find(id) is not { Parent: { Name.LocalName: "child", Parent: { } grid } } child || (string?)grid.Attribute("class") != "GtkGrid")
			return false;
		var position = row ? "row" : "column";
		var span = position + "-span";
		int Read(XElement obj, string name, int fallback)
		{
			var value = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "layout")?.Elements()
				.FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name));
			return value != null && int.TryParse(value.Value, out var n) ? n : fallback;
		}
		void Write(XElement obj, string name, int value)
		{
			var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
			var layout = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "layout");
			if (layout == null) { layout = new XElement("layout"); obj.Add(layout); }
			var property = layout.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name));
			if (property == null) layout.Add(new XElement("property", new XAttribute("name", name), text));
			else property.Value = text;
		}
		var line = Read(child, position, 0);
		var siblings = grid.Elements().Where(e => e.Name.LocalName == "child").SelectMany(e => e.Elements().Where(IsObject)).ToList();
		foreach (var sibling in siblings) {
			var start = Read(sibling, position, 0);
			var length = Read(sibling, span, 1);
			if (start >= line) Write(sibling, position, start + 1);
			else if (start + length > line) Write(sibling, span, length + 1);
		}
		return Commit();
	}

	/// <summary>Deletes the grid row (or column) the given GtkGrid child sits in, as one undo step: children lying wholly
	/// inside it are removed with it, a child spanning it shrinks by one, and later children shift back by one.</summary>
	public bool DeleteGridTrack(string id, bool row)
	{
		if (Find(id) is not { Parent: { Name.LocalName: "child", Parent: { } grid } } child || (string?)grid.Attribute("class") != "GtkGrid")
			return false;
		var position = row ? "row" : "column";
		var span = position + "-span";
		int Read(XElement obj, string name, int fallback)
		{
			var value = obj.Elements().FirstOrDefault(e => e.Name.LocalName == "layout")?.Elements()
				.FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name));
			return value != null && int.TryParse(value.Value, out var n) ? n : fallback;
		}
		void Write(XElement obj, string name, int value)
		{
			var layout = obj.Elements().First(e => e.Name.LocalName == "layout");
			var property = layout.Elements().FirstOrDefault(e => e.Name.LocalName == "property" && SameName((string?)e.Attribute("name"), name));
			var text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
			if (property == null) layout.Add(new XElement("property", new XAttribute("name", name), text));
			else property.Value = text;
		}
		var line = Read(child, position, 0);
		foreach (var holder in grid.Elements().Where(e => e.Name.LocalName == "child" && e.Elements().Any(IsObject)).ToList()) {
			var sibling = holder.Elements().First(IsObject);
			var start = Read(sibling, position, 0);
			var length = Read(sibling, span, 1);
			if (start == line && length == 1) holder.Remove();
			else if (start > line) Write(sibling, position, start - 1);
			else if (start <= line && line < start + length) Write(sibling, span, length - 1);
		}
		return Commit();
	}

	public bool SetSignal(string id, string signalName, string handlerName)
	{
		var element = Find(id);
		if (element == null || string.IsNullOrWhiteSpace(signalName) || !IsIdentifier(handlerName)) return false;
		var signal = element.Elements().FirstOrDefault(e => e.Name.LocalName == "signal" && (string?)e.Attribute("name") == signalName);
		if (signal == null) element.Add(new XElement("signal", new XAttribute("name", signalName), new XAttribute("handler", handlerName)));
		else signal.SetAttributeValue("handler", handlerName);
		return Commit();
	}

	public IReadOnlyDictionary<string, string> GetSignals(string id)
	{
		var element = Find(id);
		return element == null ? new Dictionary<string, string>() : element.Elements()
			.Where(e => e.Name.LocalName == "signal" && e.Attribute("name") != null)
			.GroupBy(e => (string)e.Attribute("name")!, StringComparer.Ordinal)
			.ToDictionary(g => g.Key, g => (string?)g.Last().Attribute("handler") ?? "", StringComparer.Ordinal);
	}

	/// <summary>A notebook page is a bare <c>&lt;child&gt;</c>; <c>type="tab"</c> is a tab label and
	/// <c>type="action-start|action-end"</c> an action widget, neither of which is a page.</summary>
	static bool IsNotebookPage(XElement child) => child.Attribute("type") == null;

	/// <summary>The <c>&lt;child type="tab"&gt;</c> label right after a notebook page. Whitespace between
	/// elements is preserved in the document, so this looks at the next element, not the next node.</summary>
	static XElement? TabAfter(XElement page)
		=> page.ElementsAfterSelf().FirstOrDefault() is { } next && next.Name.LocalName == "child" && (string?)next.Attribute("type") == "tab" ? next : null;

	public bool Reorder(string id, int delta)
	{
		var element = Find(id); var wrapper = element?.Parent; var parent = wrapper?.Parent;
		if (wrapper?.Name.LocalName != "child" || parent == null || delta == 0) return false;
		// A notebook page travels with the <child type="tab"> label that follows it, so a move counts
		// pages only; a tab label has no position of its own.
		var notebook = (string?)parent.Attribute("class") == "GtkNotebook";
		if (notebook && !IsNotebookPage(wrapper)) return false;
		var siblings = parent.Elements().Where(e => e.Name.LocalName == "child" && e.Elements().Any(IsObject)
			&& (!notebook || IsNotebookPage(e))).ToList();
		var oldIndex = siblings.IndexOf(wrapper); var newIndex = Math.Clamp(oldIndex + delta, 0, siblings.Count - 1);
		if (oldIndex < 0 || newIndex == oldIndex) return false;
		var moving = new List<XElement> { wrapper };
		if (notebook && TabAfter(wrapper) is { } tab) moving.Add(tab);
		moving.ForEach(TakeOut);
		if (newIndex >= siblings.Count - 1) parent.Add(moving);
		// Moving down lands after the page that was at newIndex (and after that page's tab); moving up lands before it.
		else if (delta > 0) ((notebook ? TabAfter(siblings[newIndex]) : null) ?? siblings[newIndex]).AddAfterSelf(moving);
		else siblings[newIndex].AddBeforeSelf(moving);
		return Commit();
	}

	public bool Undo() => Move(undo, redo);
	public bool Redo() => Move(redo, undo);
	bool Move(List<Snapshot> from, List<Snapshot> to)
	{
		if (from.Count == 0) return false;
		to.Add(new(Text, committedNames));
		var (text, names) = from[^1];
		from.RemoveAt(from.Count - 1);
		Text = text;
		return Parse(names);
	}
	/// <summary>Runs several edits as one undo step: when they all succeed the history entries they added collapse into
	/// the first; when one fails or throws the document, undo and redo history are restored (a throw is rethrown).</summary>
	public bool Batch(Func<bool> edits)
	{
		var mark = undo.Count;
		var start = new Snapshot(Text, committedNames);
		var redoBefore = redo.ToList();
		void Rollback()
		{
			if (undo.Count > mark) undo.RemoveRange(mark, undo.Count - mark);
			redo.Clear(); redo.AddRange(redoBefore);
			Text = start.Text;
			Parse(start.Names);
		}
		bool succeeded;
		try { succeeded = edits(); }
		catch { Rollback(); throw; }
		if (!succeeded) { Rollback(); return false; }
		if (undo.Count > mark + 1) undo.RemoveRange(mark + 1, undo.Count - mark - 1);
		return true;
	}

	bool Commit()
	{
		undo.Add(new(Text, committedNames)); redo.Clear();
		// What this edit added gets its names here, so that an edit can still ask for them.
		NameObjects();
		var names = Names();
		Text = Serialize();
		return Parse(names);
	}

	/// <summary>The edited document in the spelling of the text it came from: its declaration, line ends and form of an empty
	/// element. An edit must not show up as a change of every line.</summary>
	string Serialize()
	{
		LayOutNewElements();
		using var text = new Utf8StringWriter();
		var settings = new XmlWriterSettings { OmitXmlDeclaration = document.Declaration == null, NewLineChars = Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n", ConformanceLevel = ConformanceLevel.Document };
		using (var writer = XmlWriter.Create(text, settings)) document.Save(writer);
		var result = text.ToString();
		if (Declaration.Match(Text) is { Success: true } written) result = Declaration.Replace(result, _ => written.Value, 1);
		if (!Text.Contains("\" />", StringComparison.Ordinal) && Text.Contains("\"/>", StringComparison.Ordinal))
			result = SpacedEmptyElement.Replace(result, match => match.Value == "\" />" ? "\"/>" : match.Value);
		return KeepQuotes(Text, result);
	}

	/// <summary>Gives the lines this edit did not change back their &amp;quot; and &amp;apos;, which the writer replaces with
	/// the characters they stand for.</summary>
	static string KeepQuotes(string before, string after)
	{
		static string Plain(string line) => line.Replace("&quot;", "\"", StringComparison.Ordinal).Replace("&apos;", "'", StringComparison.Ordinal);
		var written = before.Split('\n').Where(line => line != Plain(line)).GroupBy(Plain, StringComparer.Ordinal)
			.ToDictionary(group => group.Key, group => new Queue<string>(group), StringComparer.Ordinal);
		if (written.Count == 0) return after;
		return string.Join('\n', after.Split('\n').Select(line => written.TryGetValue(Plain(line), out var lines) && lines.TryDequeue(out var original) ? original : line));
	}
	static readonly Regex Declaration = new(@"^<\?xml[^>]*\?>", RegexOptions.CultureInvariant);
	// Comments and CDATA are matched to be passed over.
	static readonly Regex SpacedEmptyElement = new(@"<!--.*?-->|<!\[CDATA\[.*?\]\]>|"" />", RegexOptions.CultureInvariant | RegexOptions.Singleline);

	/// <summary>An element this edit moves or pastes, and how far it was indented.</summary>
	sealed record Moved(string? Indent);

	/// <summary>Removes an element that goes to another place of the document, where <see cref="LayOutNewElements"/> gives it
	/// its line.</summary>
	static void TakeOut(XElement element)
	{
		element.RemoveAnnotations<Moved>();
		element.AddAnnotation(new Moved(Indent(element)));
		element.Remove();
	}

	static bool IsBlank(XNode? node) => node is XText { NodeType: XmlNodeType.Text or XmlNodeType.Whitespace } text && string.IsNullOrWhiteSpace(text.Value);

	/// <summary>The white space before an element that starts its line; null for one that does not.</summary>
	static string? Indent(XElement e)
		=> e.PreviousNode is XText { Value: var before } && before.LastIndexOf('\n') is >= 0 and var at && string.IsNullOrWhiteSpace(before) ? before[(at + 1)..] : null;

	/// <summary>Puts each element this edit added or moved on a line of its own, below its siblings, and takes away the empty line
	/// of one it removed. Everything else has line information from the text and stays as it is written.</summary>
	void LayOutNewElements()
	{
		// Two texts side by side are what a removed element leaves; reading a document gives none.
		foreach (var blank in document.DescendantNodes().Where(node => IsBlank(node) && IsBlank(node.NextNode)).ToList()) blank.Remove();
		if (!Text.Contains('\n')) return;
		var unit = document.Root!.Elements().Select(Indent).FirstOrDefault(indent => indent != null) is { Length: > 0 } first ? first : "  ";
		foreach (var added in document.Root!.Descendants().Where(e => !((IXmlLineInfo)e).HasLineInfo() || e.Annotation<Moved>() != null).ToList()) {
			if (added.Parent is not { } parent || parent.Nodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value))) continue;
			var outer = parent == document.Root ? "" : Indent(parent);
			if (outer == null) continue;
			var line = "\n" + outer + unit;
			if (added.PreviousNode is XText before) { if (!before.Value.Contains('\n') || added.NextNode == null) before.Value = line; }
			else added.AddBeforeSelf(new XText(line));
			if (added.NextNode == null) added.AddAfterSelf(new XText("\n" + outer));
			else if (added.NextNode is XElement) added.AddAfterSelf(new XText(line));
			// The lines inside a moved element follow it to its new depth.
			if (added.Annotation<Moved>()?.Indent is { } from && Indent(added) is { } to && from != to)
				foreach (var inner in added.DescendantNodes().Where(node => IsBlank(node) && node.Parent!.HasElements).Cast<XText>().ToList())
					inner.Value = inner.Value.Replace("\n" + from, "\n" + to, StringComparison.Ordinal);
			added.RemoveAnnotations<Moved>();
		}
	}
	XElement? Find(string id) => document.Descendants().FirstOrDefault(IsObjectWithId(id));
	static Func<XElement, bool> IsObjectWithId(string id) => e => IsObject(e) && IdOf(e) == id;
	static bool IsObject(XElement e) => e.Name.LocalName is "object" or "template";
	// GtkBuilder properties whose value is a reference to ANOTHER object's id (as opposed to
	// display text that may coincidentally equal one). Extend as new referencing properties are
	// supported by the designer.
	static readonly HashSet<string> IdReferenceProperties = new(StringComparer.Ordinal)
		{ "member-name", "target", "menu-model", "widget", "popover", "action-widget", "mnemonic-widget", "view", "stack" };
	/// <summary>A property that names another object: one of the list, or one whose type in the catalogue is an object
	/// (adjustment, group, model ...). A property that holds its object inline is none.</summary>
	static bool IsIdReference(XElement e)
		=> e.Name.LocalName == "property" && !e.HasElements && ((string?)e.Attribute("name"))?.Replace('_', '-') is { } name
		   && (IdReferenceProperties.Contains(name) || e.Parent is { } owner && IsObject(owner)
		       && GtkGirCatalog.Catalog?.FindProperty((string?)owner.Attribute(owner.Name.LocalName == "template" ? "parent" : "class") ?? "", name)?.Kind == GirValueKind.Reference);
	/// <summary>The objects of the document that object-valued properties can name.</summary>
	public GtkReferenceTargets ReferenceTargets(GirCatalog catalog) => new(document, catalog);
	string UniqueId(string prefix) { for (var i = 1; ; i++) if (Find(prefix + i) == null) return prefix + i; }

	/// <summary>The starter model for a list/grid/column view: a <c>GtkSingleSelection</c> around an inline string list
	/// whose items the Properties pad can edit. The wrapper is required: GtkListView, GtkGridView and GtkColumnView
	/// take a <c>GtkSelectionModel</c>, and a bare <c>GtkStringList</c> is not one.</summary>
	XElement ListModelProperty()
	{
		var selectionId = UniqueId("selection");
		var modelId = UniqueId("listModel");
		return new XElement("property", new XAttribute("name", "model"),
			new XElement("object", new XAttribute("class", "GtkSingleSelection"), new XAttribute("id", selectionId),
				new XElement("property", new XAttribute("name", "model"),
					new XElement("object", new XAttribute("class", "GtkStringList"), new XAttribute("id", modelId),
						new XElement("items",
							new XElement("item", new XAttribute("translatable", "yes"), "Item 1"),
							new XElement("item", new XAttribute("translatable", "yes"), "Item 2"))))));
	}

	/// <summary>A GtkBuilderListItemFactory whose cell is a label bound to the item's string, so a
	/// starter list view shows its rows without any C# code.</summary>
	static XElement ListFactoryProperty() => new("property", new XAttribute("name", "factory"),
		new XElement("object", new XAttribute("class", "GtkBuilderListItemFactory"),
			new XElement("property", new XAttribute("name", "bytes"), ListItemFactoryTemplate)));

	const string ListItemFactoryTemplate = "<interface><template class=\"GtkListItem\"><property name=\"child\"><object class=\"GtkLabel\"><binding name=\"label\"><lookup name=\"string\" type=\"GtkStringObject\"><lookup name=\"item\">GtkListItem</lookup></lookup></binding></object></property></template></interface>";
	static string ItemFactoryTemplate(string itemType, string itemProperty)
		=> $"<interface><template class=\"GtkListItem\"><property name=\"child\"><object class=\"GtkLabel\"><binding name=\"label\"><lookup name=\"{itemProperty}\" type=\"{itemType}\"><lookup name=\"item\">GtkListItem</lookup></lookup></binding></object></property></template></interface>";
	static bool IsIdentifier(string value) => !string.IsNullOrWhiteSpace(value) && (char.IsLetter(value[0]) || value[0] == '_') && value.Skip(1).All(c => char.IsLetterOrDigit(c) || c == '_');
	static bool IsGObjectPropertyName(string value) => !string.IsNullOrWhiteSpace(value) && (char.IsLetter(value[0]) || value[0] == '_') && value.Skip(1).All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
	sealed class Utf8StringWriter : StringWriter { public override System.Text.Encoding Encoding => new System.Text.UTF8Encoding(false); }
}
