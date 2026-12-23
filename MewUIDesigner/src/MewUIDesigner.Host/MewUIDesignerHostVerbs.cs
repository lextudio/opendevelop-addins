// What the generic design view of an extension-declared designer (OpenDevelop's ContributedDesignerViewContent) asks of
// a host beyond the shared document verbs (protocol v72): the toolbox and control concepts in the handshake, the
// MewUI-specific context-menu commands (alignment, Grid track units, wrap and unwrap) as host verbs, and drop planning
// for the canvas and the source pane. The MewUI designer's own view did all of this in the IDE; these calls let the
// generic view do it with no MewUI code in the IDE. See OpenDevelop doc/technotes/designer-extensibility.md.

using System.Globalization;
using ICSharpCode.SharpDevelop.Designer.Remote;
using ICSharpCode.SharpDevelop.Designer.Shell;
using LeXtudio.MewUI.Xaml;
using StreamJsonRpc;

namespace ICSharpCode.MewUIDesigner.Host;

sealed partial class MewUIDesignerHostService
{
	/// <summary>Every non-root control the MXAML catalog accepts, in Toolbox order: a container in the document model
	/// that the Toolbox cannot author (as Canvas once was) would be a gap.</summary>
	public static readonly string[] ToolNames = { "StackPanel", "Grid", "DockPanel", "WrapPanel", "Canvas", "Border", "ScrollViewer", "GroupBox", "Expander", "TabControl", "TabItem", "ContentControl", "Label", "TextBlock", "Button", "TextBox", "PasswordBox", "MultiLineTextBox", "NumericUpDown", "CheckBox", "RadioButton", "ToggleSwitch", "Slider", "ProgressBar", "ProgressRing", "ComboBox", "ListBox", "DatePicker", "Calendar", "Image", "Separator" };

	/// <summary>MewUI control names to OpenDevelop's shared control concepts, so Toolbox and Document Outline rows get the
	/// same glyphs and groups as every other framework's. MewUI names its controls after the WPF ones it mirrors, so the
	/// map is almost identity; it lives here because it tracks MewUI, not OpenDevelop.</summary>
	static readonly Dictionary<string, string> ControlConcepts = new(StringComparer.Ordinal) {
		{ "StackPanel", "Stack" }, { "Grid", "Grid" }, { "DockPanel", "Dock" }, { "WrapPanel", "Stack" }, { "Border", "Border" },
		{ "ScrollViewer", "Scroll" }, { "Canvas", "Canvas" }, { "Panel", "Container" }, { "Expander", "Expander" }, { "Popup", "Popup" },
		{ "ToolTip", "Popup" }, { "ContextMenu", "Popup" },
		{ "Label", "Label" }, { "TextBlock", "Label" }, { "TextBox", "Text Input" }, { "MultiLineTextBox", "Text Input" }, { "PasswordBox", "Password" },
		{ "Button", "Button" }, { "ToggleButton", "Toggle Button" }, { "ToggleSwitch", "Toggle Button" }, { "CheckBox", "Check Box" }, { "RadioButton", "Radio Button" },
		{ "ComboBox", "Combo Box" }, { "ListBox", "List Box" }, { "ListView", "List View" }, { "TreeView", "Tree View" },
		{ "TabControl", "Tab" }, { "Slider", "Slider" }, { "NumericUpDown", "Numeric" }, { "AutoCompleteBox", "Auto Complete" },
		{ "DatePicker", "Calendar" }, { "Calendar", "Calendar" }, { "ColorPicker", "Expander Input" },
		{ "ProgressBar", "Progress" }, { "ProgressRing", "Progress" }, { "Image", "Image" },
	};

	const string Runtime = "MewUI MXAML model";

	static DesignerCapabilities Capabilities() => new() {
		Runtime = Runtime,
		Toolbox = ToolNames.Select(type => new DesignerToolboxItemInfo { Name = type, TypeName = type, DisplayName = type, Category = "MewUI" }).ToList(),
		ControlConcepts = new Dictionary<string, string>(ControlConcepts, StringComparer.Ordinal),
	};

	/// <summary>An element the document can address: an unnamed element has a "#path" id and cannot be edited by name.</summary>
	static bool IsNamedId(string id) => !string.IsNullOrEmpty(id) && id[0] != '#';

	static MxamlObject? ParentOf(MxamlObject root, MxamlObject child)
		=> root.DescendantsAndSelf().FirstOrDefault(candidate => candidate.Children.Contains(child));

	#region Drops

	/// <summary>The smallest named container under the point that takes another child: a panel takes any number, a
	/// content host only its first. A StackPanel is index-addressed: the element goes before the first laid-out child
	/// whose middle is past the point along the stack, and the indicator is a line at that gap. Any other container
	/// appends, so the indicator outlines it.</summary>
	[JsonRpcMethod("design/plan-drop")]
	public DesignerDropTarget? PlanDrop(string sessionId, string documentId, long baseVersion, string typeName, double x, double y)
	{
		EnsureSession(sessionId);
		var session = Get(documentId); EnsureVersion(session, baseVersion);
		if (!ToolNames.Contains(typeName, StringComparer.Ordinal)) return null;
		var target = session.Document.Root.DescendantsAndSelf()
			.Where(o => IsNamedId(o.Name) && AcceptsChild(o) && session.Bounds.TryGetValue(o.Name, out var b) && b.Width > 0 && b.Height > 0
				&& x >= b.X && y >= b.Y && x <= b.X + b.Width && y <= b.Y + b.Height)
			.OrderBy(o => session.Bounds[o.Name].Width * session.Bounds[o.Name].Height)
			.FirstOrDefault();
		if (target == null) return null;
		var bounds = session.Bounds[target.Name];
		if (target.Type == "StackPanel")
			return PlanStackDrop(session, target, bounds.X, bounds.Y, bounds.Width, bounds.Height, x, y);
		return new DesignerDropTarget { ContainerId = target.Name, Arrangement = MewUIControlCatalog.IsPanel(target.Type) ? "Stack" : "Content",
			Indicator = new[] { bounds.X, bounds.Y, bounds.Width, bounds.Height } };
	}

	/// <summary>The insertion index in a StackPanel and a 2-unit line across the panel at that gap. Children without a
	/// laid-out size (collapsed, or not rendered yet) keep their place in the count but do not decide it.</summary>
	static DesignerDropTarget PlanStackDrop(DocumentSession session, MxamlObject panel, double px, double py, double pw, double ph, double x, double y)
	{
		var horizontal = string.Equals(panel.FindAttribute("Orientation")?.Value, "Horizontal", StringComparison.Ordinal);
		var index = panel.Children.Count;
		double? edge = null;
		for (var i = 0; i < panel.Children.Count; i++) {
			if (!session.Bounds.TryGetValue(panel.Children[i].Name, out var b) || b.Width <= 0 || b.Height <= 0) continue;
			var start = horizontal ? b.X : b.Y;
			var size = horizontal ? b.Width : b.Height;
			if ((horizontal ? x : y) < start + size / 2) { index = i; edge = start; break; }
			edge = start + size;
		}
		var at = edge ?? (horizontal ? px : py);
		var line = horizontal ? new[] { at - 1, py, 2, ph } : new[] { px, at - 1, pw, 2 };
		return new DesignerDropTarget { ContainerId = panel.Name, Index = index, Arrangement = "Stack", Indicator = line };
	}

	static bool AcceptsChild(MxamlObject container) => MxamlDocument.AcceptsChild(container);

	static readonly HashSet<string> SourcePanelTypes = new(StringComparer.Ordinal) { "StackPanel", "Grid", "DockPanel", "WrapPanel", "Canvas", "TabControl" };
	static readonly HashSet<string> SourceContentTypes = new(StringComparer.Ordinal) { "Window", "Border", "ScrollViewer", "GroupBox", "TabItem", "ContentControl" };

	/// <summary>A toolbox item dropped onto the .mxaml source beside the designer: an element on a line of its own in
	/// the innermost container holding the drop point - a panel takes any number of children, a content control
	/// (Border, ScrollViewer, Window, ...) only its first. Property elements (&lt;Grid.RowDefinitions&gt;) are not content.</summary>
	[JsonRpcMethod("design/plan-source-drop")]
	public string? PlanSourceDrop(string sessionId, string documentId, string text, int offset, string typeName)
	{
		EnsureSession(sessionId);
		if (!ToolNames.Contains(typeName, StringComparer.Ordinal)) return null;
		var point = XmlToolboxDropPlanner.Plan(text, offset, element => !element.IsEmpty
			&& (SourcePanelTypes.Contains(element.Name) || SourceContentTypes.Contains(element.Name) && !element.Children.Any(c => !c.Name.Contains('.'))));
		if (point == null) return null;
		var (at, inserted) = XmlToolboxDropPlanner.InsertElement(text, point, "<" + typeName + " />");
		return text.Insert(at, inserted);
	}

	#endregion

	#region Verbs

	sealed record VerbContext(DocumentSession Session, string SessionId, string DocumentId, long BaseVersion, IReadOnlyList<MxamlObject> Selected)
	{
		public MxamlObject Root => Session.Document.Root;
		public bool AllNamed => Selected.All(o => IsNamedId(o.Name));
		public MxamlObject? SharedParent
		{
			get {
				var parents = Selected.Select(o => ParentOf(Root, o)).Distinct().ToList();
				return parents.Count == 1 ? parents[0] : null;
			}
		}
		/// <summary>The single selected element and its parent, when that parent is a named Grid.</summary>
		public (MxamlObject Child, MxamlObject Grid)? GridCell
			=> Selected.Count == 1 && ParentOf(Root, Selected[0]) is { Type: "Grid" } grid && IsNamedId(grid.Name) ? (Selected[0], grid) : null;
	}

	sealed record Verb(string Text, Func<VerbContext, bool> Applies, Func<MewUIDesignerHostService, VerbContext, DesignerSessionState> Run, string Description = "");

	static readonly string[] WrapContainers = { "StackPanel", "Grid", "Border" };

	// The headers match the shared context-menu vocabulary (DesignerStandardCommands): '/' opens a submenu.
	static readonly Verb[] Verbs = BuildVerbs();

	static Verb[] BuildVerbs()
	{
		var verbs = new List<Verb>();
		foreach (var (axis, values) in new[] { ("Horizontal", new[] { "Left", "Center", "Right", "Stretch" }), ("Vertical", new[] { "Top", "Center", "Bottom", "Stretch" }) })
			foreach (var value in values) {
				var property = axis + "Alignment";
				verbs.Add(new Verb(axis + " Alignment/" + value, context => context.Selected.Count > 0 && context.AllNamed,
					(service, context) => service.SetPropertyMany(context.SessionId, context.DocumentId, context.BaseVersion, context.Selected.Select(o => o.Name).ToArray(), property, value)));
			}
		foreach (var (track, isRow) in new[] { ("Row", true), ("Column", false) })
			foreach (var (header, unit) in new[] { ("Fixed", "Pixel"), ("Star", "Star"), ("Auto", "Auto") })
				verbs.Add(new Verb("Grid " + track + "/" + header, context => context.GridCell != null,
					(service, context) => {
						var (child, grid) = context.GridCell!.Value;
						var index = int.TryParse(child.FindAttribute("Grid." + track)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? Math.Max(0, parsed) : 0;
						var state = service.SetGridTrackUnit(context.SessionId, context.DocumentId, context.BaseVersion, grid.Name, isRow, index, unit);
						if (state.Accepted) state.CreatedElementId = child.Name;
						return state;
					}));
		foreach (var container in WrapContainers)
			verbs.Add(new Verb("Wrap/" + container,
				context => context.Selected.Count > 0 && context.AllNamed && context.SharedParent != null && context.Selected.All(o => o != context.Root)
					&& (container != "Border" || context.Selected.Count == 1),
				(service, context) => service.WrapElements(context.SessionId, context.DocumentId, context.BaseVersion, context.Selected.Select(o => o.Name).ToArray(), container)));
		verbs.Add(new Verb("Unwrap",
			context => context.Selected.Count == 1 && context.AllNamed && context.Selected[0] != context.Root && context.Selected[0].Children.Count > 0,
			(service, context) => {
				var children = context.Selected[0].Children.Select(c => c.Name).Where(IsNamedId).ToList();
				var state = service.UnwrapElement(context.SessionId, context.DocumentId, context.BaseVersion, context.Selected[0].Name);
				if (state.Accepted) state.CreatedElementIds = children;
				return state;
			}));
		return verbs.ToArray();
	}

	VerbContext? Context(string sessionId, string documentId, long baseVersion, string elementId, string[]? elementIds)
	{
		EnsureSession(sessionId);
		var session = Get(documentId); EnsureVersion(session, baseVersion);
		var ids = elementIds is { Length: > 0 } ? elementIds : string.IsNullOrEmpty(elementId) ? Array.Empty<string>() : new[] { elementId };
		var byId = new Dictionary<string, MxamlObject>(StringComparer.Ordinal);
		void Index(MxamlObject o, string path)
		{
			byId[string.IsNullOrEmpty(o.Name) ? "#" + path : o.Name] = o;
			for (var i = 0; i < o.Children.Count; i++) Index(o.Children[i], path + "," + i);
		}
		Index(session.Document.Root, "0");
		var selected = ids.Select(id => byId.GetValueOrDefault(id)).OfType<MxamlObject>().ToList();
		return selected.Count == 0 ? null : new VerbContext(session, sessionId, documentId, baseVersion, selected);
	}

	[JsonRpcMethod("design/list-verbs")]
	public DesignerVerbs ListVerbs(string sessionId, string documentId, long baseVersion, string elementId, string[]? elementIds = null)
	{
		var result = new DesignerVerbs { Accepted = true };
		if (Context(sessionId, documentId, baseVersion, elementId, elementIds) is not { } context) return result;
		for (var index = 0; index < Verbs.Length; index++)
			if (Verbs[index].Applies(context))
				result.Items.Add(new DesignerVerbInfo { Index = index, Text = Verbs[index].Text, Description = Verbs[index].Description, Enabled = true, Visible = true });
		return result;
	}

	[JsonRpcMethod("design/invoke-verb")]
	public DesignerSessionState InvokeVerb(string sessionId, string documentId, long baseVersion, string elementId, int verbIndex, string[]? elementIds = null, string? argument = null)
	{
		var context = Context(sessionId, documentId, baseVersion, elementId, elementIds);
		if (context == null || verbIndex < 0 || verbIndex >= Verbs.Length || !Verbs[verbIndex].Applies(context))
			return Refusal(documentId, "That command does not apply to the selection.");
		return Verbs[verbIndex].Run(this, context);
	}

	/// <summary>An edit refused without changing the document: same version, not accepted, with the reason.</summary>
	DesignerSessionState Refusal(string documentId, string error)
	{
		var state = State(Get(documentId));
		state.Accepted = false;
		state.Error = error;
		return state;
	}

	#endregion
}
