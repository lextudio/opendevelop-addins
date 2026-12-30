// What the generic design view of an extension-declared designer (OpenDevelop's ContributedDesignerViewContent) asks of
// a host beyond the shared document verbs (protocol v72): the GTK-specific context-menu commands as host verbs, drop
// planning, source-pane drops, the per-document toolbox and the files the preview reads. The GTK designer's own view
// does all of this in the IDE today; these calls let the generic view do it with no GTK code in the IDE.
// See OpenDevelop doc/technotes/designer-extensibility.md.

using System.Globalization;
using ICSharpCode.GtkDesigner;
using ICSharpCode.SharpDevelop.Designer.Remote;
using StreamJsonRpc;

namespace ICSharpCode.GtkDesigner.Host;

sealed partial class GtkDesignerHostService
{
	static readonly string[] DesignThemeNames = { "Light", "Dark" };
	static readonly string[] WrapContainers = { "GtkBox", "GtkFrame" };
	static readonly string[] ListViews = { "GtkListView", "GtkGridView", "GtkColumnView" };
	static readonly string[] FactoryOwners = { "GtkListView", "GtkGridView", "GtkColumnViewColumn" };

	/// <summary>The v72 additions to a session state, filled in once for every state the host returns.</summary>
	void Describe(DocumentSession session, DesignerSessionState state, bool rendered)
	{
		state.RenderPending = !rendered && state.Render?.Sequence != session.Version;
		state.SupportsThemeSwitch = true;
		state.DesignThemes = DesignThemeNames;
		state.DesignTheme = session.Theme;
		state.Toolbox = ToolboxFor(session.Editor.Text);
		state.PreviewInputs = PreviewInputsFor(session.FileName);
		// GtkBuilder's <interface> holding several top-level objects is a wrapper, not an object to design.
		if (state.Tree is { Id: "$interface" } wrapper) wrapper.IsDesignable = false;
	}

	static List<DesignerToolboxItemInfo> ToolboxFor(string text)
	{
		static DesignerToolboxItemInfo Item(string type, string group) => new() { Name = type, TypeName = type, DisplayName = GtkToolbox.DisplayName(type), Category = group };
		var items = GtkToolbox.ToolNames.Select(type => Item(type, GtkToolbox.GtkGroup)).ToList();
		if (GtkToolbox.RequiresAdw(text)) items.AddRange(GtkToolbox.AdwToolNames.Select(type => Item(type, GtkToolbox.AdwGroup)));
		return items;
	}

	/// <summary>The stylesheets, GResource manifests (and the files they list) and custom-widget declarations and
	/// assemblies beside the document: none is part of the GtkBuilder source, but each changes the preview. A changed
	/// assembly or declaration needs a new host, since an assembly cannot be unloaded.</summary>
	static List<DesignerPreviewInput> PreviewInputsFor(string uiFileName)
	{
		var inputs = new List<DesignerPreviewInput>();
		var directory = string.IsNullOrEmpty(uiFileName) ? null : Path.GetDirectoryName(uiFileName);
		if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return inputs;
		void Add(string path, bool restarts) => inputs.Add(new DesignerPreviewInput { Path = Path.GetFullPath(path), RestartsHost = restarts });
		Add(Path.ChangeExtension(uiFileName, ".css"), false);
		Add(Path.Combine(directory, "style.css"), false);
		Add(Path.Combine(directory, ".gtkdesigner.json"), true);
		try {
			foreach (var manifest in Directory.EnumerateFiles(directory, "*.gresource.xml", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.Ordinal)) {
				Add(manifest, false);
				try {
					var root = Path.GetDirectoryName(manifest)!;
					foreach (var file in System.Xml.Linq.XDocument.Load(manifest).Descendants("file"))
						if (file.Value.Trim() is { Length: > 0 } name) Add(Path.Combine(root, name), false);
				} catch { /* the preview reports an unreadable manifest when it loads it */ }
			}
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
		foreach (var assembly in GtkCustomWidgetPreview.Load(uiFileName, new List<string>()).Assemblies) Add(assembly, true);
		return inputs.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => new DesignerPreviewInput { Path = g.Key, RestartsHost = g.Any(i => i.RestartsHost) }).ToList();
	}

	#region Drops

	[JsonRpcMethod("design/plan-drop")]
	public DesignerDropTarget? PlanDrop(string sessionId, string documentId, long baseVersion, string typeName, double x, double y)
	{
		EnsureSession(sessionId);
		var session = Get(documentId); EnsureVersion(session, baseVersion);
		if (!GtkToolbox.IsToolName(typeName, GtkToolbox.RequiresAdw(session.Editor.Text))) return null;
		var tree = State(session, false).Tree;
		var root = tree?.Id == "$interface" ? tree.Children.FirstOrDefault(child => child.Id == PreviewRoot(session)?.Id) : tree;
		return root == null ? null : ToDropTarget(GtkDropPlanner.Plan(ToDropNode(root), x, y));
	}

	/// <summary>A toolbox item dropped onto the .ui source beside the designer: the same insertion a designer drop
	/// makes, planned against the source pane's own text so edits typed there and not yet seen here survive.</summary>
	[JsonRpcMethod("design/plan-source-drop")]
	public string? PlanSourceDrop(string sessionId, string documentId, string text, int offset, string typeName)
	{
		EnsureSession(sessionId);
		if (!GtkToolbox.IsToolName(typeName, GtkToolbox.RequiresAdw(text))) return null;
		var editor = new GtkUiDocumentEditor();
		return editor.Reset(text) && editor.AddAt(offset, typeName) ? editor.Text : null;
	}

	static GtkDropNode ToDropNode(DesignerElementNode n)
	{
		string? Prop(string name) => n.Properties.FirstOrDefault(p => p.Name == name)?.Value;
		int Int(string name, int fallback) => int.TryParse(Prop(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
		return new GtkDropNode(n.Id, n.Type, n.X, n.Y, n.Width, n.Height, n.Children.Select(ToDropNode).ToList(),
			Prop("orientation"), Int("layout:column", 0), Int("layout:row", 0), Int("layout:column-span", 1), Int("layout:row-span", 1));
	}

	/// <summary>The protocol form of a plan: the container plus whichever of index / cell it is addressed by. GTK has no
	/// free positioning, so Rect stays null.</summary>
	static DesignerDropTarget? ToDropTarget(GtkDropPlan? plan)
		=> plan == null ? null : new DesignerDropTarget {
			ContainerId = plan.ContainerId,
			Index = plan.Index,
			Cell = plan.Cell is { } cell ? new DesignerGridCell { Column = cell.Column, Row = cell.Row } : null,
			Arrangement = plan.Cell != null ? DesignerArrangements.Grid : plan.Index != null ? DesignerArrangements.Stack : DesignerArrangements.Freeform,
			Indicator = new[] { plan.Indicator.X, plan.Indicator.Y, plan.Indicator.Width, plan.Indicator.Height },
		};

	#endregion

	#region Verbs

	/// <summary>The selection a verb acts on: the elements as the tree describes them, and the document.</summary>
	sealed record VerbContext(GtkDesignerHostService Service, DocumentSession Session, string SessionId, string DocumentId, long BaseVersion,
		DesignerElementNode Tree, IReadOnlyList<DesignerElementNode> Selected)
	{
		public DesignerElementNode? Single => Selected.Count == 1 ? Selected[0] : null;
		public string? SingleType => Single?.Type;
		public string[] Ids => Selected.Select(n => n.Id).ToArray();

		public DesignerElementNode? ParentOf(DesignerElementNode node) => Flatten(Tree).FirstOrDefault(p => p.Children.Any(c => c.Id == node.Id));

		/// <summary>The single selected element and its parent when the parent is a GtkGrid.</summary>
		public (DesignerElementNode Node, DesignerElementNode Grid)? GridChild
			=> Single is { } node && ParentOf(node) is { Type: "GtkGrid" } grid ? (node, grid) : null;

		public static IEnumerable<DesignerElementNode> Flatten(DesignerElementNode node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));
	}

	/// <summary>One GTK command. <see cref="Applies"/> decides whether it is listed for the selection; <see cref="Enabled"/>
	/// whether it can run; <see cref="Input"/> asks for its argument.</summary>
	sealed record GtkVerb(string Text, Func<VerbContext, bool> Applies, Func<VerbContext, string?, DesignerSessionState> Run,
		Func<VerbContext, bool>? Enabled = null, Func<VerbContext, DesignerVerbInput>? Input = null, string Description = "");

	static readonly GtkVerb[] Verbs = BuildVerbs();

	static GtkVerb[] BuildVerbs()
	{
		var verbs = new List<GtkVerb>();
		foreach (var (axis, property) in new[] { ("Horizontal", "halign"), ("Vertical", "valign") })
			foreach (var value in new[] { "fill", "start", "center", "end" })
				verbs.Add(new($"Align/{axis}: {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(value)}", c => c.Selected.Count > 0,
					(c, _) => c.Service.SetPropertyMany(c.SessionId, c.DocumentId, c.BaseVersion, c.Ids, property, value)));
		foreach (var (text, property, delta) in new[] { ("Grid/Column span +1", "layout:column-span", 1), ("Grid/Column span -1", "layout:column-span", -1),
			("Grid/Row span +1", "layout:row-span", 1), ("Grid/Row span -1", "layout:row-span", -1) })
			verbs.Add(new(text, c => c.GridChild != null, (c, _) => {
				var node = c.GridChild!.Value.Node;
				var next = Math.Max(1, Span(node, property) + delta);
				return c.Service.SetProperty(c.SessionId, c.DocumentId, c.BaseVersion, node.Id, property, next.ToString(CultureInfo.InvariantCulture));
			}, Enabled: c => delta > 0 || Span(c.GridChild!.Value.Node, property) > 1));
		verbs.Add(new("Grid/Insert row above", c => c.GridChild != null, (c, _) => c.Service.InsertGridTrack(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, true)));
		verbs.Add(new("Grid/Insert column left", c => c.GridChild != null, (c, _) => c.Service.InsertGridTrack(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, false)));
		verbs.Add(new("Grid/Delete row", c => c.GridChild != null, (c, _) => c.Service.DeleteGridTrack(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, true)));
		verbs.Add(new("Grid/Delete column", c => c.GridChild != null, (c, _) => c.Service.DeleteGridTrack(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, false)));
		verbs.Add(new("Notebook/Add Start Action Button", c => c.SingleType == "GtkNotebook",
			(c, _) => c.Service.AddNotebookAction(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, "GtkButton", false)));
		verbs.Add(new("Notebook/Add End Action Button", c => c.SingleType == "GtkNotebook",
			(c, _) => c.Service.AddNotebookAction(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, "GtkButton", true)));
		verbs.Add(new("Edit List Item Template...", c => c.Single != null && VerbContext.Flatten(c.Single).Any(n => n.Type == "GtkBuilderListItemFactory"),
			(c, template) => c.Service.SetFactoryTemplate(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, template ?? ""),
			Input: c => new DesignerVerbInput { Title = GtkText.Get("ListItemTemplate", "List item template"), Multiline = true,
				Default = c.Service.FactoryTemplate(c.SessionId, c.DocumentId, c.Single!.Id) ?? "" }));
		verbs.Add(new("List Item Factory/Builder Template", c => FactoryOwners.Contains(c.SingleType),
			(c, _) => c.Service.SetFactoryClass(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, "GtkBuilderListItemFactory")));
		verbs.Add(new("List Item Factory/Signals (code)", c => FactoryOwners.Contains(c.SingleType),
			(c, _) => c.Service.SetFactoryClass(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, GtkUiDocumentEditor.SignalFactory)));
		verbs.Add(new("List Item Factory/Custom Type...", c => FactoryOwners.Contains(c.SingleType),
			(c, factory) => c.Service.SetFactoryClass(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, factory ?? ""),
			Input: c => new DesignerVerbInput { Title = GtkText.Get("ListItemFactory", "List item factory"), Prompt = GtkText.Get("ListItemFactory.Prompt", "Registered GtkListItemFactory GType:"),
				Default = c.Service.FactoryClass(c.SessionId, c.DocumentId, c.Single!.Id) ?? "" }));
		verbs.Add(new("Sort Column/Enable", c => c.SingleType == "GtkColumnViewColumn",
			(c, _) => c.Service.SetColumnSortable(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, true),
			Enabled: c => c.Service.ColumnSortable(c.SessionId, c.DocumentId, c.Single!.Id) == false));
		verbs.Add(new("Sort Column/Disable", c => c.SingleType == "GtkColumnViewColumn",
			(c, _) => c.Service.SetColumnSortable(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, false),
			Enabled: c => c.Service.ColumnSortable(c.SessionId, c.DocumentId, c.Single!.Id) == true));
		foreach (var (text, modelClass) in new[] { ("Model/Data: String List", "GtkStringList"), ("Model/Data: List Store", "GListStore") })
			verbs.Add(new(text, c => ListViews.Contains(c.SingleType),
				(c, _) => c.Service.SetModelData(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, modelClass),
				Enabled: c => c.Service.ModelData(c.SessionId, c.DocumentId, c.Single!.Id) != modelClass));
		verbs.Add(new("Model/Item Type...", c => ListViews.Contains(c.SingleType) || c.SingleType == "GListStore",
			(c, type) => c.Service.SetItemType(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, (type ?? "").Trim()),
			Input: c => new DesignerVerbInput { Title = GtkText.Get("ItemType", "Item type"), Prompt = GtkText.Get("ItemType.Prompt", "GType name of the list store's items (empty for GObject):"),
				Default = c.Service.ItemType(c.SessionId, c.DocumentId, c.Single!.Id) ?? "" }));
		verbs.Add(new("Model/Item Property...", c => ListViews.Contains(c.SingleType) || c.SingleType == "GtkColumnViewColumn",
			(c, property) => c.Service.SetItemProperty(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, property ?? ""),
			Input: c => new DesignerVerbInput { Title = GtkText.Get("ItemProperty", "Item property"), Prompt = GtkText.Get("ItemProperty.Prompt", "Property to show, sort and filter on:"),
				Default = c.Service.ItemProperty(c.SessionId, c.DocumentId, c.Single!.Id) ?? "" }));
		foreach (var (text, kind, add) in new[] { ("Model/Add Sorting", "sort", true), ("Model/Remove Sorting", "sort", false),
			("Model/Add Filtering", "filter", true), ("Model/Remove Filtering", "filter", false) })
			verbs.Add(new(text, c => ListViews.Contains(c.SingleType),
				(c, _) => c.Service.SetModelWrapper(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, kind, add)));
		foreach (var (text, selectionClass) in new[] { ("Selection/None", "GtkNoSelection"), ("Selection/Single", "GtkSingleSelection"), ("Selection/Multiple", "GtkMultiSelection") })
			verbs.Add(new(text, c => ListViews.Contains(c.SingleType),
				(c, _) => c.Service.SetSelectionModel(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id, selectionClass),
				Enabled: c => c.Service.SelectionModel(c.SessionId, c.DocumentId, c.Single!.Id) != selectionClass));
		verbs.Add(new("Edit Menu...", c => c.SingleType is "GtkPopoverMenu" or "GtkMenuButton", (c, outline) => {
			var items = c.Service.MenuItems(c.SessionId, c.DocumentId, c.Single!.Id) ?? new List<DesignerMenuNode>();
			if (DesignerMenuOutline.Parse(outline ?? "", items, out var error) is not { } edited) throw new GtkVerbRefusedException(error);
			return c.Service.SetMenuItems(c.SessionId, c.DocumentId, c.BaseVersion, c.Single.Id, edited.ToList());
		}, Input: c => new DesignerVerbInput { Title = GtkText.Get("MenuItems", "Menu items"), Multiline = true,
			Prompt = GtkText.Get("MenuItems.Prompt", "One entry per line; [section] and [submenu] lines hold the entries indented below them."),
			Default = DesignerMenuOutline.Format(c.Service.MenuItems(c.SessionId, c.DocumentId, c.Single!.Id) ?? new List<DesignerMenuNode>()) }));
		foreach (var container in WrapContainers)
			verbs.Add(new("Wrap/" + container, c => c.Selected.Count > 0 && c.Selected.All(n => c.ParentOf(n) is { } p && p.Id == c.ParentOf(c.Selected[0])?.Id),
				(c, _) => c.Service.WrapElements(c.SessionId, c.DocumentId, c.BaseVersion, c.Ids, container)));
		verbs.Add(new("Unwrap", c => c.Single is { Children.Count: > 0 } node && WrapContainers.Contains(node.Type),
			(c, _) => c.Service.UnwrapElement(c.SessionId, c.DocumentId, c.BaseVersion, c.Single!.Id)));
		return verbs.ToArray();
	}

	static int Span(DesignerElementNode node, string property)
		=> int.TryParse(node.Properties.FirstOrDefault(p => p.Name == property)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 1;

	VerbContext? Context(string sessionId, string documentId, long baseVersion, string elementId, string[]? elementIds)
	{
		EnsureSession(sessionId);
		var session = Get(documentId); EnsureVersion(session, baseVersion);
		var tree = State(session, false).Tree;
		if (tree == null) return null;
		var ids = elementIds is { Length: > 0 } ? elementIds : string.IsNullOrEmpty(elementId) ? Array.Empty<string>() : new[] { elementId };
		var all = VerbContext.Flatten(tree).Where(n => n.Id != "$interface").ToDictionary(n => n.Id, StringComparer.Ordinal);
		var selected = ids.Select(id => all.GetValueOrDefault(id)).OfType<DesignerElementNode>().ToList();
		return selected.Count == 0 ? null : new VerbContext(this, session, sessionId, documentId, baseVersion, tree, selected);
	}

	[JsonRpcMethod("design/list-verbs")]
	public DesignerVerbs ListVerbs(string sessionId, string documentId, long baseVersion, string elementId, string[]? elementIds = null)
	{
		if (Context(sessionId, documentId, baseVersion, elementId, elementIds) is not { } context) return new DesignerVerbs { Accepted = true };
		var result = new DesignerVerbs { Accepted = true };
		for (var index = 0; index < Verbs.Length; index++) {
			var verb = Verbs[index];
			bool applies, enabled;
			try {
				applies = verb.Applies(context);
				enabled = applies && (verb.Enabled?.Invoke(context) ?? true);
			} catch (Exception ex) {
				Console.Error.WriteLine($"GtkDesigner.Host: verb '{verb.Text}' could not be evaluated: {ex.Message}");
				continue;
			}
			if (applies) result.Items.Add(new DesignerVerbInfo { Index = index, Text = GtkText.Menu(verb.Text), Description = verb.Description, Enabled = enabled, Visible = true });
		}
		// Inputs are read only for the verbs listed, after the cheap checks; their defaults are the current values.
		foreach (var item in result.Items)
			if (Verbs[item.Index].Input is { } input) {
				try { item.Input = input(context); } catch (Exception ex) { item.Enabled = false; item.Description = ex.Message; }
			}
		return result;
	}

	[JsonRpcMethod("design/invoke-verb")]
	public DesignerSessionState InvokeVerb(string sessionId, string documentId, long baseVersion, string elementId, int verbIndex, string[]? elementIds = null, string? argument = null)
	{
		var context = Context(sessionId, documentId, baseVersion, elementId, elementIds);
		if (context == null || verbIndex < 0 || verbIndex >= Verbs.Length || !Verbs[verbIndex].Applies(context))
			return Refusal(sessionId, documentId, GtkText.Get("DoesNotApply", "That command does not apply to the selection."));
		var verb = Verbs[verbIndex];
		if (verb.Input != null && argument == null) return Refusal(sessionId, documentId, string.Format(GtkText.Get("NeedsValue", "'{0}' needs a value."), GtkText.Menu(verb.Text)));
		try {
			return verb.Run(context, argument);
		} catch (Exception ex) when (ex is not DesignerStaleVersionException) {
			// GTK's own refusals (no model to select from, an unknown GType, ...) arrive as exceptions; the view shows
			// a refusal under the canvas, as for any other edit.
			return Refusal(sessionId, documentId, ex is GtkVerbRefusedException ? ex.Message : ex.GetBaseException().Message);
		}
	}

	/// <summary>An edit refused without changing the document: same version, not accepted, with the reason.</summary>
	DesignerSessionState Refusal(string sessionId, string documentId, string error)
	{
		var state = State(Get(documentId), false);
		state.Accepted = false;
		state.Error = error;
		return state;
	}

	sealed class GtkVerbRefusedException(string message) : Exception(message);

	#endregion
}
