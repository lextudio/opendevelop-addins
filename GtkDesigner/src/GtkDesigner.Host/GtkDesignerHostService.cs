using System.Security.Cryptography;
using System.Threading;
using System.Xml.Linq;
using ICSharpCode.GtkDesigner;
using ICSharpCode.SharpDevelop.Designer.Remote;
using StreamJsonRpc;

namespace ICSharpCode.GtkDesigner.Host;

sealed partial class GtkDesignerHostService : IDesignerChildService
{
	readonly string expectedToken;
	readonly ManualResetEventSlim shutdown = new(false);
	readonly DesignerDocumentRegistry<DocumentSession> documents = new();
	readonly GLib.MainContext gtkContext = GLib.MainContext.Default();
	readonly int gtkThreadId = Environment.CurrentManagedThreadId;
	readonly System.Collections.Concurrent.ConcurrentQueue<Action> gtkWork = new();
	readonly AutoResetEvent gtkWorkAvailable = new(false);
	string sessionId = "";

	public GtkDesignerHostService(string expectedToken)
	{
		this.expectedToken = expectedToken;
		GtkPropertyMetadata.Preload();
	}

	[JsonRpcMethod("initialize")]
	public HostHandshake Initialize(string token, int protocolVersion, string sessionId)
	{
		DesignerHostHandshakeValidator.Validate(expectedToken, token, protocolVersion);
		documents.Initialize(sessionId);
		this.sessionId = sessionId;
		return new HostHandshake { ProtocolVersion = DesignerProtocol.Version, Runtime = "GTK 4 document model", ProcessId = Environment.ProcessId, SessionId = sessionId,
			Capabilities = new DesignerCapabilities { Runtime = "GTK 4 document model", ControlConcepts = new Dictionary<string, string>(GtkControlConcepts.All, StringComparer.Ordinal) } };
	}

	[JsonRpcMethod("session/open")]
	public DesignerSessionState Open(DesignerDocumentRequest request) => Load(request.Snapshot, create: true);
	[JsonRpcMethod("session/update")]
	public DesignerSessionState Update(DesignerDocumentRequest request) => Load(request.Snapshot, create: false);
	DesignerSessionState Load(DesignerDocumentSnapshot snapshot, bool create)
	{
		EnsureSession(snapshot.SessionId);
		var session = create
			? GetOrCreate(snapshot.DocumentId)
			: Get(snapshot.DocumentId);
		// Version changes go to the child log, which the IDE reports as hostLog: a view that falls behind the host refuses
		// every later refresh as stale (seen on the Linux CI runners), and this says which request moved the host.
		if (session.Version != snapshot.Version) Console.Error.WriteLine($"GtkDesigner.Host: {(create ? "open" : "update")} sets version {session.Version} -> {snapshot.Version}");
		session.Version = snapshot.Version; session.FileName = snapshot.PrimaryFileName;
		session.Editor.Reset(snapshot.Files.FirstOrDefault()?.Text ?? "");
		if (GtkAdwaita.Requires(session.Editor.Text)) OnGtkThread(() => { GtkAdwaita.EnsureInitialized(); return true; });
		return State(session, true);
	}

	[JsonRpcMethod("design/set-property")]
	public DesignerSessionState SetProperty(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string value)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => {
			if (propertyName == "$id") return session.Editor.Rename(elementId, value);
			// Type-checked against the GIR catalogue first, so invalid text never enters the document (a refusal with its reason).
			var (node, parentClass) = Locate(session.Editor, elementId);
			var normalized = GtkPropertyMetadata.Validate(node, propertyName, value, parentClass);
			return propertyName.StartsWith(GtkPropertyMetadata.LayoutPrefix, StringComparison.Ordinal)
				? session.Editor.SetLayoutProperty(elementId, propertyName.Substring(GtkPropertyMetadata.LayoutPrefix.Length), normalized)
				: session.Editor.SetProperty(elementId, propertyName, normalized,
					translatable: node != null && GtkPropertyMetadata.IsTranslatable(node.ClassName, propertyName));
		}, "GTK property mutation was rejected.", session => State(session, false));
	}

	/// <summary>Sets one property on several elements as one transaction (one undo step), each value validated like a single edit.</summary>
	[JsonRpcMethod("design/set-property-many")]
	public DesignerSessionState SetPropertyMany(string sessionId, string documentId, long baseVersion, string[] elementIds, string propertyName, string value)
	{
		if (elementIds == null || elementIds.Length == 0 || propertyName.StartsWith(GtkPropertyMetadata.LayoutPrefix, StringComparison.Ordinal) || propertyName == "$id")
			return documents.Edit(sessionId, documentId, baseVersion, _ => false, "GTK multi-property mutation was rejected: element ids and a plain property are required.", session => State(session, false));
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Batch(() => elementIds.All(id => {
			var (node, parentClass) = Locate(session.Editor, id);
			var normalized = GtkPropertyMetadata.Validate(node, propertyName, value, parentClass);
			return session.Editor.SetProperty(id, propertyName, normalized,
				translatable: node != null && GtkPropertyMetadata.IsTranslatable(node.ClassName, propertyName));
		})), "GTK multi-property mutation was rejected.", session => State(session, false));
	}

	[JsonRpcMethod("design/theme")]
	public DesignerSessionState SetTheme(string sessionId, string documentId, long baseVersion, string theme)
	{
		EnsureSession(sessionId);
		var session = Get(documentId); EnsureVersion(session, baseVersion);
		if (!string.Equals(theme, "Light", StringComparison.OrdinalIgnoreCase) && !string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase))
			throw new ArgumentException("GTK preview theme must be Light or Dark.", nameof(theme));
		session.Theme = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase) ? "Dark" : "Light";
		session.Version++;
		Console.Error.WriteLine($"GtkDesigner.Host: theme {session.Theme} sets version {baseVersion} -> {session.Version}");
		return State(session, true);
	}

	/// <summary>The companion wiring source and typed handler signatures for the document's
	/// &lt;signal&gt; entries (see <see cref="GtkSignalWiring"/>). Needs the GIR catalogue.</summary>
	[JsonRpcMethod("gtk/signal-wiring")]
	public GtkSignalWiringResult SignalWiring(string sessionId, string documentId, string uiFileName, string? namespaceName, string className)
	{
		EnsureSession(sessionId);
		var session = Get(documentId);
		var catalog = GtkPropertyMetadata.Catalog ?? throw new InvalidOperationException(GtkPropertyMetadata.Diagnostic);
		var handlers = GtkSignalWiring.Handlers(session.Editor.Text, catalog).Concat(GtkSignalWiring.MenuActions(session.Editor.Text)).ToList();
		return new GtkSignalWiringResult {
			Source = GtkSignalWiring.GenerateCompanion(uiFileName, namespaceName, className, handlers),
			Handlers = handlers.Select(GtkSignalHandlerInfo.From).ToList()
		};
	}

	/// <summary>Resolves one signal for a document that must not carry a &lt;signal&gt; entry (a
	/// composite template), with the same GIR rules as <see cref="SignalWiring"/>.</summary>
	[JsonRpcMethod("gtk/signal-info")]
	public GtkSignalHandlerInfo SignalInfo(string sessionId, string documentId, string objectId, string objectClass, string signal, string handler)
	{
		EnsureSession(sessionId);
		Get(documentId);
		var catalog = GtkPropertyMetadata.Catalog ?? throw new InvalidOperationException(GtkPropertyMetadata.Diagnostic);
		return GtkSignalHandlerInfo.From(GtkSignalWiring.Describe(objectId, objectClass, signal, handler, catalog));
	}

	/// <summary>The &lt;bytes&gt; template of the selected object's inline GtkBuilderListItemFactory.</summary>
	[JsonRpcMethod("gtk/factory-template")]
	public string? FactoryTemplate(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetFactoryTemplate(elementId);
	}

	/// <summary>Replaces the factory template as one undo step; invalid XML is refused.</summary>
	[JsonRpcMethod("gtk/set-factory-template")]
	public DesignerSessionState SetFactoryTemplate(string sessionId, string documentId, long baseVersion, string elementId, string template)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetFactoryTemplate(elementId, template), "The factory template was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>The selection model (<c>GtkNoSelection</c>, <c>GtkSingleSelection</c>, <c>GtkMultiSelection</c>) of the selected list, grid or column view, or null.</summary>
	[JsonRpcMethod("gtk/selection-model")]
	public string? SelectionModel(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetSelectionModel(elementId);
	}

	/// <summary>Changes the view's selection model as one undo step, wrapping a model that is not one.</summary>
	[JsonRpcMethod("gtk/set-selection-model")]
	public DesignerSessionState SetSelectionModel(string sessionId, string documentId, long baseVersion, string elementId, string selectionClass)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetSelectionModel(elementId, selectionClass), "The selection model was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>The class chain of the selected list, grid or column view's model (selection, sort, filter, data), or null.</summary>
	[JsonRpcMethod("gtk/model-chain")]
	public List<string>? ModelChain(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetModelChain(elementId)?.ToList();
	}

	/// <summary>Adds (or removes) the view's sort or filter model as one undo step.</summary>
	[JsonRpcMethod("gtk/set-model-wrapper")]
	public DesignerSessionState SetModelWrapper(string sessionId, string documentId, long baseVersion, string elementId, string kind, bool add)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => (add ? session.Editor.AddModelWrapper(elementId, kind) : session.Editor.RemoveModelWrapper(elementId, kind)), "The model change was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>Whether a GtkColumnViewColumn has a sorter; null when the object is not a column of a column view.</summary>
	[JsonRpcMethod("gtk/column-sortable")]
	public bool? ColumnSortable(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetColumnSortable(elementId);
	}

	/// <summary>Makes a column sortable or not as one undo step (adding the view's sort model when it needs one).</summary>
	[JsonRpcMethod("gtk/set-column-sortable")]
	public DesignerSessionState SetColumnSortable(string sessionId, string documentId, long baseVersion, string elementId, bool sortable)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetColumnSortable(elementId, sortable), "The column change was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>The class of the inline list-item factory of the selected list view, grid view or column, or null.</summary>
	[JsonRpcMethod("gtk/factory-class")]
	public string? FactoryClass(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetFactoryClass(elementId);
	}

	/// <summary>Switches the list-item factory between the builder-template and signal classes as one undo step.</summary>
	[JsonRpcMethod("gtk/set-factory-class")]
	public DesignerSessionState SetFactoryClass(string sessionId, string documentId, long baseVersion, string elementId, string factoryClass)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetFactoryClass(elementId, factoryClass), "The factory change was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>The class of the selected list view's innermost inline data model (GtkStringList, GListStore, ...), or null.</summary>
	[JsonRpcMethod("gtk/model-data")]
	public string? ModelData(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetModelData(elementId);
	}

	/// <summary>Switches the list view's inline data model between GtkStringList and GListStore as one undo step.</summary>
	[JsonRpcMethod("gtk/set-model-data")]
	public DesignerSessionState SetModelData(string sessionId, string documentId, long baseVersion, string elementId, string modelClass)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetModelData(elementId, modelClass), "The model change was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>The item-type of a GListStore (the object itself, or the one a list view's chain ends in): "" when unset, null when there is no store.</summary>
	[JsonRpcMethod("gtk/item-type")]
	public string? ItemType(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetItemType(elementId);
	}

	/// <summary>Sets a list store's item-type (a GType name; empty removes it) as one undo step.</summary>
	[JsonRpcMethod("gtk/set-item-type")]
	public DesignerSessionState SetItemType(string sessionId, string documentId, long baseVersion, string elementId, string typeName)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetItemType(elementId, typeName), "The item type was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	[JsonRpcMethod("gtk/item-property")]
	public string? ItemProperty(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetItemProperty(elementId);
	}

	[JsonRpcMethod("gtk/set-item-property")]
	public DesignerSessionState SetItemProperty(string sessionId, string documentId, long baseVersion, string elementId, string propertyName)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetItemProperty(elementId, propertyName), "The item property was rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>The selected object's menu entries: items, sections and submenus (a &lt;menu&gt; in its menu-model property).</summary>
	[JsonRpcMethod("gtk/menu-items")]
	public List<DesignerMenuNode>? MenuItems(string sessionId, string documentId, string elementId)
	{
		EnsureSession(sessionId);
		return Get(documentId).Editor.GetMenuItems(elementId)?.ToList();
	}

	/// <summary>Replaces the menu entries as one undo step.</summary>
	[JsonRpcMethod("gtk/set-menu-items")]
	public DesignerSessionState SetMenuItems(string sessionId, string documentId, long baseVersion, string elementId, List<DesignerMenuNode> items)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetMenuItems(elementId, items), "The menu items were rejected.", session => State(session, false), session => session.Editor.Refusal);
	}

	/// <summary>Removes the property so GTK's own default applies - the GIR catalogue is the
	/// defaults model IDesignHostPropertyReset asks for; no default value is ever written.</summary>
	[JsonRpcMethod("design/reset-property")]
	public DesignerSessionState ResetProperty(string sessionId, string documentId, long baseVersion, string elementId, string propertyName)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => propertyName.StartsWith(GtkPropertyMetadata.LayoutPrefix, StringComparison.Ordinal)
			? session.Editor.SetLayoutProperty(elementId, propertyName.Substring(GtkPropertyMetadata.LayoutPrefix.Length), null)
			: session.Editor.SetProperty(elementId, propertyName, null), "GTK property reset was rejected.", session => State(session, false));
	}

	/// <summary>What a property row marked "Suggestions" can name now: theme icons, project images, resource paths.</summary>
	[JsonRpcMethod("design/list-suggestions")]
	public List<string> ListSuggestions(string sessionId, string documentId, string elementId, string propertyName)
	{
		EnsureSession(sessionId);
		var session = Get(documentId);
		if (GtkPropertyMetadata.Catalog is not { } catalog || Locate(session.Editor, elementId).Node is not { } node || catalog.FindProperty(node.ClassName, propertyName) is not { } property) return new();
		return GtkFileSuggestions.KindOf(catalog, node.ClassName, property) switch {
			GtkSuggestionKind.IconName => OnGtkThread(IconNames),
			GtkSuggestionKind.ImageFile => GtkFileSuggestions.ImageFiles(session.FileName).ToList(),
			GtkSuggestionKind.ImageResource => GtkFileSuggestions.ImageResources(session.FileName).ToList(),
			GtkSuggestionKind.ImageFileOrResource => GtkFileSuggestions.ImageFiles(session.FileName)
				.Concat(GtkFileSuggestions.ImageResources(session.FileName).Select(path => "resource://" + path)).ToList(),
			_ => new()
		};
	}

	/// <summary>The icons of the theme the preview draws with, GTK's built-in ones included.</summary>
	static List<string> IconNames()
	{
		if (Gdk.Display.GetDefault() is not { } display) return new();
		return (Gtk.IconTheme.GetForDisplay(display).GetIconNames() ?? Array.Empty<string>()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
	}

	[JsonRpcMethod("design/add-element")]
	public DesignerSessionState AddElement(string sessionId, string documentId, long baseVersion, string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y, DesignerDropTarget dropTarget)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => {
		// A drop carries its design position (a toolbox click sends -1, -1): resolve it with the same
		// planner the IDE drew its indicator from, against GTK's own measured bounds.
		// A dropTarget is the IDE's own resolution of this point (DesignerDropTarget, computed by
		// the same planner against the same snapshot), so prefer it: the client already had to
		// compute it to draw the insertion caret, and recomputing here risks the two disagreeing.
		// A toolbox click has no point and sends none, so the host resolves it itself.
		int? index = dropTarget?.Index; (int, int)? cell = null;
		if (dropTarget?.Cell is { } target) cell = (target.Column, target.Row);
		if (index == null && cell == null && x >= 0 && y >= 0 && PreviewRoot(session) is { } first
			&& GtkDropPlanner.Plan(DropNode(session, first), x, y) is { } plan && plan.ContainerId == parentId) {
			index = plan.Index; cell = plan.Cell;
		}
		return session.Editor.Add(parentId, string.IsNullOrEmpty(item.TypeName) ? item.Name : item.TypeName, index, cell);
		}, "GTK element insertion was rejected.", session => {
			// The created widget, not a page/model wrapper around it: a Stack drop writes a
			// GtkStackPage and a list view a model/factory, and the user asked for the widget.
			var state = State(session, false);
			state.CreatedElementId = session.Editor.LastCreatedId;
			return state;
		}, session => session.Editor.Refusal);
	}

	[JsonRpcMethod("gtk/add-notebook-action")]
	public DesignerSessionState AddNotebookAction(string sessionId, string documentId, long baseVersion, string notebookId, string className, bool atEnd)
	{
		return documents.Edit(sessionId, documentId, baseVersion,
			session => session.Editor.AddNotebookAction(notebookId, className, atEnd),
			"GTK notebook action insertion was rejected.", session => {
				var state = State(session, false); state.CreatedElementId = session.Editor.LastCreatedId; return state;
			}, session => session.Editor.Refusal);
	}

	[JsonRpcMethod("design/delete-elements")]
	public DesignerSessionState DeleteElements(string sessionId, string documentId, long baseVersion, string[] elementIds)
	{
		string? failed = null;
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Remove(elementIds ?? Array.Empty<string>(), out failed), "GTK element deletion was rejected:", session => State(session, false), _ => failed);
	}

	[JsonRpcMethod("design/rename")]
	public DesignerSessionState Rename(string sessionId, string documentId, long baseVersion, string elementId, string newName) => SetProperty(sessionId, documentId, baseVersion, elementId, "$id", newName);
	[JsonRpcMethod("design/set-event")]
	public DesignerSessionState SetEvent(string sessionId, string documentId, long baseVersion, string elementId, string eventName, string handlerName) => documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetSignal(elementId, eventName, handlerName), "GTK signal mutation was rejected.", session => State(session, false));
	[JsonRpcMethod("design/reorder")]
	public DesignerSessionState Reorder(string sessionId, string documentId, long baseVersion, string elementId, int delta) => documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Reorder(elementId, delta), "GTK reorder was rejected.", session => State(session, false));
	/// <summary>The selected objects as GtkBuilder &lt;child&gt; snippets (read-only; the same
	/// contract as the WPF host's copy).</summary>
	[JsonRpcMethod("design/copy-elements")]
	public DesignerCopyResult CopyElements(string sessionId, string documentId, long baseVersion, string[] elementIds)
	{
		EnsureSession(sessionId); var session = Get(documentId); EnsureVersion(session, baseVersion);
		var snippets = session.Editor.CopySnippets(elementIds ?? Array.Empty<string>());
		return snippets == null || snippets.Count == 0
			? new DesignerCopyResult { Error = "Only placed (non-root) GTK objects can be copied." }
			: new DesignerCopyResult { Accepted = true, Snippets = snippets.ToList() };
	}

	/// <summary>Pastes &lt;child&gt; snippets into the target or its nearest container, after
	/// <paramref name="afterId"/> when given; ids are made unique; one undo step.</summary>
	[JsonRpcMethod("design/paste-elements")]
	public DesignerSessionState PasteElements(string sessionId, string documentId, long baseVersion, string targetId, string[] snippets, string? afterId = null)
	{
		List<string> created = new();
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Paste(targetId, snippets ?? Array.Empty<string>(), out created, afterId),
			"The clipboard is not pastable GTK markup for this target.", session => { var state = State(session, false); state.CreatedElementIds = created; return state; }, session => session.Editor.Refusal);
	}

	/// <summary>Wraps sibling objects in a new GtkBox/GtkFrame (the WPF host's wrap contract); the wrapper is CreatedElementId.</summary>
	[JsonRpcMethod("design/wrap-elements")]
	public DesignerSessionState WrapElements(string sessionId, string documentId, long baseVersion, string[] elementIds, string containerType)
	{
		string? created = null;
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Wrap(elementIds ?? Array.Empty<string>(), containerType, out created),
			"GTK wrap was rejected: the objects must be placed siblings, and a GtkFrame takes one.", session => { var state = State(session, false); state.CreatedElementId = created; return state; });
	}

	/// <summary>Replaces a placed container with its children in place (the WPF host's unwrap contract).</summary>
	[JsonRpcMethod("design/unwrap-element")]
	public DesignerSessionState UnwrapElement(string sessionId, string documentId, long baseVersion, string elementId)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Unwrap(elementId),
			"GTK unwrap was rejected: a placed container whose children are all <child> objects is required, and a single-child parent takes one.", session => State(session, false));
	}

	/// <summary>Deletes the grid row or column the element sits in as one transaction.</summary>
	[JsonRpcMethod("design/delete-grid-track")]
	public DesignerSessionState DeleteGridTrack(string sessionId, string documentId, long baseVersion, string elementId, bool isRow)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.DeleteGridTrack(elementId, isRow),
			"GTK grid delete was rejected: a placed child of a GtkGrid is required.", session => State(session, false));
	}

	/// <summary>Opens an empty grid row or column at the element's position as one transaction.</summary>
	[JsonRpcMethod("design/insert-grid-track")]
	public DesignerSessionState InsertGridTrack(string sessionId, string documentId, long baseVersion, string elementId, bool isRow)
	{
		return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.InsertGridTrack(elementId, isRow),
			"GTK grid insert was rejected: a placed child of a GtkGrid is required.", session => State(session, false));
	}

	/// <summary>Commits the shared list editor: a widget's style classes when <paramref name="propertyName"/> names that
	/// row, else the strings of a GtkDropDown or an inline GtkStringList.</summary>
	[JsonRpcMethod("design/set-items")]
	public DesignerSessionState SetItems(string sessionId, string documentId, long baseVersion, string elementId, DesignerCollectionItemEdit[] items, string? propertyName = null)
	{
		var entries = (items ?? Array.Empty<DesignerCollectionItemEdit>()).Select(item => (item.SourceIndex, item.Text ?? "")).ToList();
		if (propertyName == StyleClassesRowName)
			return documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.SetStyleClasses(elementId, entries),
				"GTK style class edit was rejected.", session => State(session, false), session => session.Editor.Refusal);
		return documents.Edit(sessionId, documentId, baseVersion, session => propertyName is null or "$items" && session.Editor.SetItems(elementId, entries),
			"GTK items edit was rejected: an inline GtkStringList or a GtkDropDown without a model, and valid source indexes, are required.", session => State(session, false));
	}

	[JsonRpcMethod("design/hit-test")]
	public DesignerHitTestResult HitTest(string sessionId, string documentId, long baseVersion, double x, double y) { EnsureSession(sessionId); var session = Get(documentId); EnsureVersion(session, baseVersion); var hit = session.NativeBounds.Where(p => x >= p.Value.X && y >= p.Value.Y && x <= p.Value.X + p.Value.Width && y <= p.Value.Y + p.Value.Height).OrderBy(p => p.Value.Width * p.Value.Height).FirstOrDefault(); return string.IsNullOrEmpty(hit.Key) ? new DesignerHitTestResult() : new DesignerHitTestResult { Hit = true, ComponentName = hit.Key, Chain = { hit.Key } }; }
	[JsonRpcMethod("design/undo")]
	public DesignerSessionState Undo(string sessionId, string documentId, long baseVersion) => documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Undo(), "Nothing to undo.", session => State(session, false));
	[JsonRpcMethod("design/redo")]
	public DesignerSessionState Redo(string sessionId, string documentId, long baseVersion) => documents.Edit(sessionId, documentId, baseVersion, session => session.Editor.Redo(), "Nothing to redo.", session => State(session, false));

	[JsonRpcMethod("design/render")]
	public DesignerSessionState RenderDocument(string sessionId, string documentId, long baseVersion) { EnsureSession(sessionId); var session = Get(documentId); EnsureVersion(session, baseVersion); return State(session, true); }

	[JsonRpcMethod("session/flush")]
	public DesignerEditSet Flush(string sessionId, string documentId, long baseVersion)
	{
		EnsureSession(sessionId);
		var session = Get(documentId); EnsureVersion(session, baseVersion);
		return new DesignerEditSet { SessionId = sessionId, DocumentId = documentId, BaseVersion = session.Version,
			Files = { new DesignerSourceFileSnapshot { FileName = session.FileName, Kind = "Designer", Text = session.Editor.Text } } };
	}

	[JsonRpcMethod("session/close")]
	public object Close(string sessionId, string documentId)
	{
		EnsureSession(sessionId);
		documents.Remove(sessionId, documentId, session => OnGtkThread(() => { session.DisposeNative(); session.DisposeResources(); return true; }));
		return new();
	}

	DesignerSessionState State(DocumentSession session, bool renderNative)
	{
		var render = renderNative ? OnGtkThread(() => {
			session.EnsureResources();
			MeasureNativeBounds(session);
			var frame = string.IsNullOrEmpty(session.Editor.Error) ? Render(session, PreviewRoot(session)?.Id) : null;
			session.WindowChrome = DescribeWindowChrome(session.NativeRoot);
			return frame;
		}) : session.CachedRender;
		session.References = GtkPropertyMetadata.Catalog is { } catalog ? session.Editor.ReferenceTargets(catalog) : null;
		var roots = session.Editor.Roots.Select(n => Node(session, n)).ToList();
		var tree = roots.Count == 1 ? roots[0] : new DesignerElementNode { Id = "$interface", Name = "interface", Type = "GtkInterface", Children = roots };
		var result = new DesignerSessionState { SessionId = sessionId, DocumentId = session.DocumentId, Version = session.Version, Accepted = string.IsNullOrEmpty(session.Editor.Error), Error = session.Editor.Error, RootType = tree.Type, ComponentCount = Count(tree), Tree = tree, Render = render, WindowChrome = session.WindowChrome, CanUndo = session.Editor.CanUndo, CanRedo = session.Editor.CanRedo };
		if (!string.IsNullOrEmpty(GtkPropertyMetadata.Diagnostic)) result.Diagnostics.Add(new DesignerDiagnostic { Severity = "Info", Message = GtkPropertyMetadata.Diagnostic });
		if (GtkAdwaita.Requires(session.Editor.Text) && GtkAdwaita.Diagnostic.Length > 0) result.Diagnostics.Add(new DesignerDiagnostic { Severity = "Warning", Message = GtkAdwaita.Diagnostic });
		foreach (var message in session.PreviewDiagnostics.Concat(session.ResourceDiagnostics).Distinct()) result.Diagnostics.Add(new DesignerDiagnostic { Severity = "Warning", Message = message });
		if (!string.IsNullOrEmpty(session.RenderDiagnostic)) result.Diagnostics.Add(new DesignerDiagnostic { Severity = "Warning", Message = session.RenderDiagnostic });
		Describe(session, result, renderNative);
		return result;
	}
	/// <summary>The document as the preview's GtkBuilder gets it: no &lt;signal&gt;s (handlers are C#,
	/// not native symbols) and, with the GIR catalogue, sanitised so a custom widget or an invalid
	/// property becomes a placeholder or is skipped instead of failing the whole document. The
	/// edited document itself is never changed.</summary>
	static string PreviewXml(DocumentSession session)
	{
		var document = XDocument.Parse(session.Editor.Text, LoadOptions.PreserveWhitespace);
		document.Descendants().Where(e => e.Name.LocalName == "signal").Remove();
		session.Editor.NameAnonymousObjects(document);
		var xml = document.ToString(SaveOptions.DisableFormatting);
		var diagnostics = new List<string>();
		var customWidgets = GtkCustomWidgetPreview.Load(session.FileName, diagnostics);
		GtkCustomWidgetLoader.Ensure(customWidgets.Assemblies, diagnostics);
		var runtimeClasses = new GtkRuntimeClasses(GtkCustomWidgetLoader.IsRegistered, GtkParamRanges.HasProperty);
		if (GtkPropertyMetadata.Catalog is { } catalog)
			xml = GtkPreviewSanitizer.Sanitize(xml, catalog, diagnostics, GtkPropertyMetadata.LayoutChildClass, UnavailableReason(session),
				string.IsNullOrEmpty(session.FileName) ? null : Path.GetDirectoryName(session.FileName), PreviewDirectory, customWidgets, runtimeClasses, GlibResources.Exists);
		session.PreviewDiagnostics = diagnostics;
		return xml;
	}

	/// <summary>Why a GIR class cannot be instantiated in this document's preview, or null. Adw
	/// classes need the library to have loaded.</summary>
	static Func<GirClass, string?> UnavailableReason(DocumentSession session)
	{
		return c => GirCatalog.NamespaceOf(c) != "Adw" ? null
			: !GtkAdwaita.Available ? "libadwaita is not available in the designer."
			: null;
	}

	/// <summary>gtk_builder_add_from_string, NOT gtk_builder_new_from_string: the latter treats any
	/// error as fatal (g_error) and aborts the whole host; the former reports a GError, which
	/// Gir.Core raises as an exception the caller turns into a diagnostic.</summary>
	static Gtk.Builder BuildFrom(string xml)
	{
		// From a file, not a string: GtkBuilder loads an image only from a path it resolves against
		// the file it builds from (see GtkPreviewSanitizer.PreviewPath). The file lives in the
		// host's own temp folder, never beside the user's .ui.
		Directory.CreateDirectory(PreviewDirectory);
		var file = Path.Combine(PreviewDirectory, "preview-" + Guid.NewGuid().ToString("N") + ".ui");
		File.WriteAllText(file, xml);
		var builder = Gtk.Builder.New();
		try { builder.AddFromFile(file); return builder; }
		catch { builder.Dispose(); throw; }
		finally { try { File.Delete(file); } catch { } }
	}

	/// <summary>This host's folder for preview .ui files (per process, so pooled hosts do not collide).</summary>
	static readonly string PreviewDirectory = Path.Combine(Path.GetTempPath(), "OpenDevelop-GtkPreview", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));

	DesignerRenderFrame? Render(DocumentSession session, string? rootId)
	{
		session.RenderDiagnostic = "";
		if (string.IsNullOrEmpty(rootId)) return null;
		try {
			var xml = PreviewXml(session);
			var css = ProjectCss(session);
			var resources = session.EnsureResources();
			var renderKey = rootId + ":" + session.Theme + ":" + Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(xml + "\n/* OpenDevelop CSS */\n" + css.Text + "\n/* OpenDevelop resources */\n" + resources)));
			if (session.CachedRenderKey == renderKey && session.CachedRender != null)
				return new DesignerRenderFrame { Sequence = session.Version, Width = session.CachedRender.Width, Height = session.CachedRender.Height, PngBase64 = session.CachedRender.PngBase64 };
			byte[] bytes;
			int width, height;
			try {
				bytes = NativeGtkRenderer.Render(session, xml, rootId, css.Path, session.Theme, resources, out width, out height);
			} finally {
				// The display belongs to the shared GTK host. CSS is needed for native layout and the
				// snapshot only; retaining it afterwards would leak one document's theme into another.
				session.DisposeCss();
			}
			var frame = new DesignerRenderFrame { Sequence = session.Version, Width = width, Height = height, PngBase64 = Convert.ToBase64String(bytes) };
			session.CachedRenderKey = renderKey; session.CachedRender = frame;
			return frame;
		} catch (Exception ex) { session.RenderDiagnostic = ex.Message; return null; }
	}
	/// <summary>
	/// GtkBuilder does not name its application's CSS, so a design document needs a deterministic,
	/// local convention. A sibling <c>MainWindow.css</c> wins; otherwise a sibling
	/// <c>style.css</c> is used. The file is never copied or rewritten: the isolated host reads it
	/// at render time, which keeps a source-editor CSS save followed by Refresh deterministic.
	/// </summary>
	static (string? Path, string Text) ProjectCss(DocumentSession session)
	{
		if (string.IsNullOrWhiteSpace(session.FileName)) return (null, "");
		var directory = Path.GetDirectoryName(session.FileName);
		if (string.IsNullOrWhiteSpace(directory)) return (null, "");
		var stem = Path.GetFileNameWithoutExtension(session.FileName);
		foreach (var candidate in new[] { Path.Combine(directory, stem + ".css"), Path.Combine(directory, "style.css") }.Distinct(StringComparer.OrdinalIgnoreCase)) {
			try {
				if (File.Exists(candidate)) return (candidate, File.ReadAllText(candidate));
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				session.PreviewDiagnostics.Add("Could not read GTK preview CSS '" + candidate + "': " + ex.Message);
			}
		}
		return (null, "");
	}
	/// <summary>
	/// The frame a GtkWindow root would get from the window manager, for the IDE to draw around the
	/// client-area render; null for a non-window root, an undecorated window, or one whose own
	/// <c>titlebar</c> widget (a GtkHeaderBar, say) is part of the design and is rendered as content.
	/// </summary>
	static DesignerWindowChrome? DescribeWindowChrome(Gtk.Widget? root)
	{
		if (root is not Gtk.Window window || !window.GetDecorated() || window.GetTitlebar() != null) return null;
		return new DesignerWindowChrome {
			Platform = DesignerWindowChromePlatforms.Gnome,
			Title = window.GetTitle() ?? "",
			MinimizeBox = true,
			MaximizeBox = window.GetResizable(),
			CloseBox = window.GetDeletable(),
		};
	}

	/// <summary>Body size given to a window preview whose content paints nothing. Measuring such a
	/// window yields zero, and a frame that is all title bar reads as a broken preview rather than
	/// an empty design.</summary>
	const int EmptyWindowWidth = 320;
	const int EmptyWindowHeight = 200;

	/// <summary>The size a window is drawn and measured with: at least its default size, and room for a body below a title bar without content.</summary>
	static (int Width, int Height) WindowSize(Gtk.Window window, int width, int height)
	{
		window.GetDefaultSize(out var defaultWidth, out var defaultHeight);
		if (window.GetChild() == null && window.GetTitlebar() != null) (width, height) = (Math.Max(width, EmptyWindowWidth), Math.Max(height, EmptyWindowHeight));
		return (Math.Max(width, defaultWidth), Math.Max(height, defaultHeight));
	}

	/// <summary>What the preview draws for a root. libadwaita ends the process when an AdwDialog is put into a window by
	/// other means than adw_dialog_present, so its content is taken out of it and drawn at the dialog's content size.</summary>
	static (Gtk.Widget Root, int Width, int Height, bool Dialog) DrawnRoot(Gtk.Widget root)
		=> GtkAdwaita.Available && IsAdwDialog(root) ? TakeDialogContent(root) : (root, 0, 0, false);

	[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
	static (Gtk.Widget, int, int, bool) TakeDialogContent(Gtk.Widget root)
	{
		var dialog = (Adw.Dialog)root;
		var size = (Width: Math.Max(0, dialog.GetContentWidth()), Height: Math.Max(0, dialog.GetContentHeight()));
		if (dialog.GetChild() is not { } content) return (root, size.Width, size.Height, true);
		dialog.SetChild(null);
		return (content, size.Width, size.Height, true);
	}

	/// <summary>In a method of its own, so that nothing loads libadwaita before it is known to be there.</summary>
	[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
	static bool IsAdwDialog(Gtk.Widget widget) => widget is Adw.Dialog;

	static Gdk.RGBA CaptionColor(double r, double g, double b) => new() { Red = (float)r, Green = (float)g, Blue = (float)b, Alpha = 1 };

	static class NativeGtkRenderer
	{
		static readonly object Gate = new();
		static Gsk.CairoRenderer? renderer;

		public static byte[] Render(DocumentSession session, string xml, string rootId, string? cssPath, string theme, string resourceKey, out int width, out int height)
		{
			lock (Gate) {
				dynamic settings = Gtk.Settings.GetDefault();
				var previousTheme = settings.GtkApplicationPreferDarkTheme;
				settings.GtkApplicationPreferDarkTheme = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase);
				try {
					if (session.NativeVersion != session.Version || session.NativeRootId != rootId || session.NativeResourceKey != resourceKey) session.LoadNative(xml, rootId, resourceKey);
					var root = session.NativeRoot ?? throw new InvalidOperationException($"GTK object '{rootId}' is not a widget.");
					// Realizing one without a parent ends the process: its surface belongs to that of its parent.
					if (root is Gtk.Popover) throw new InvalidOperationException("GTK cannot draw a popover that is not inside a window.");
					if (GtkAdwaita.Available && IsAdwDialog(root)) throw new InvalidOperationException("This dialog has no content to draw yet.");
					ApplyCss(session, root, cssPath);
					root.Measure(Gtk.Orientation.Horizontal, -1, out _, out var naturalWidth, out _, out _);
					width = Math.Max(1, naturalWidth);
					root.Measure(Gtk.Orientation.Vertical, width, out _, out var naturalHeight, out _, out _);
					height = Math.Max(1, naturalHeight);
					if (root is Gtk.Window window) (width, height) = WindowSize(window, width, height);
					width = Math.Max(width, session.NativeContentSize.Width); height = Math.Max(height, session.NativeContentSize.Height);
					root.SetSizeRequest(width, height);
					// The window that holds the content: the root itself, or the one around a root that is no window.
					var shell = session.NativeHolder ?? root as Gtk.Window;
					Gtk.Widget top = shell ?? root;
					if (session.NativeHolder != null) {
						top.Measure(Gtk.Orientation.Horizontal, -1, out _, out _, out _, out _);
						top.Measure(Gtk.Orientation.Vertical, width, out _, out _, out _, out _);
					}
					top.Realize();
					top.Allocate(width, height, -1, null);
					// A window is never shown: its content is mapped by hand inside the unmapped window. A shown
					// window, transparent or not, lies over the IDE on X11, and GTK drops the allocation when the
					// window is mapped, so the snapshot below came out empty until the compositor had answered.
					var child = shell?.GetChild();
					// The window's own title bar is part of the design (DescribeWindowChrome draws none then), also without content below it.
					var titlebar = shell?.GetTitlebar();
					var paintTarget = child ?? root;
					var insideWindow = child != null || titlebar != null;
					if (shell == null) {
						if (!root.GetMapped()) root.SetVisible(true);
					} else if (child != null && !child.GetMapped()) child.Map();
					if (titlebar is { } bar && !bar.GetMapped()) bar.Map();
					top.QueueDraw();
					DrainMainContext();
					if (insideWindow) {
						// Whatever ran in the main context can have asked for a new layout, and GTK refuses to
						// snapshot a widget without a current allocation. It has to be measured before it is allocated.
						// With a title bar the window places both, as it did for the bounds of the elements.
						var placed = titlebar == null ? paintTarget : top;
						placed.Measure(Gtk.Orientation.Horizontal, -1, out _, out _, out _, out _);
						placed.Measure(Gtk.Orientation.Vertical, width, out _, out _, out _, out _);
						placed.Allocate(width, height, -1, null);
					}
					// Which object is being rendered, and what the realized widget for it is, decides the frame size:
					// a child has no default size of its own and falls back to its natural size. Traced only when
					// asked for, because a designer that reports a diagnostic per render surfaces it to the user.
					if (Environment.GetEnvironmentVariable("OD_GTK_DUMP_TREE") == "1")
						session.RenderDiagnostic = "render root=" + rootId
							+ " class=" + (session.NativeRoot?.GetType().Name ?? "?")
							+ " size=" + session.NativeRoot?.GetWidth() + "x" + session.NativeRoot?.GetHeight()
							+ " v" + session.Version + "\n"
							+ DescribeWidgetTree(paintTarget, 0)
							+ session.RenderDiagnostic;
					// ToNode, not FreeToNode: gtk_snapshot_free_to_node frees the GtkSnapshot, but its
					// managed wrapper keeps a toggle reference, and releasing that later (from the GC)
					// touched freed memory - a native 0xC0000005 in ToggleRegistration.RemoveToggleRef.
					// ToNode leaves the snapshot alive and the wrapper disposes it normally.
					// WidgetPaintable is the supported GTK4 route for snapshotting a widget at a chosen size, and
					// it is what every non-window root uses - but for a window's content it produces an empty node
					// here, so the frame comes back blank. SnapshotChild is the only route that yields pixels at
					// all, and its node is the one the content last drew.
					Gsk.RenderNode? content;
					using (var snapshot = Gtk.Snapshot.New()) {
						if (insideWindow) {
							if (titlebar != null) top.SnapshotChild(titlebar, snapshot);
							if (child != null) top.SnapshotChild(child, snapshot);
						} else {
							using var paintable = Gtk.WidgetPaintable.New(paintTarget);
							paintable.Snapshot(snapshot, width, height);
						}
						content = snapshot.ToNode();
					}
						// A container whose content paints nothing - an empty box, or an AdwNavigationView
					// with no page yet - yields no node. That is the state right after a widget is
					// dropped from the toolbox, so a window previews its chrome around an empty body at
					// a usable size instead of failing the render and leaving the canvas blank. Any
					// other empty root is a document that cannot be previewed at all and stays an error.
					if (content == null) {
						if (root is not Gtk.Window) throw new InvalidOperationException("GTK produced an empty render node.");
						width = Math.Max(width, EmptyWindowWidth);
						height = Math.Max(height, EmptyWindowHeight);
					}
					// A window's frame belongs to the window manager: the IDE draws it around this
					// client-area render (DescribeWindowChrome), so surface coordinates are client ones.
					var darkChrome = string.Equals(theme, "Dark", StringComparison.OrdinalIgnoreCase);
					Gsk.RenderNode? node;
					using (var frame = Gtk.Snapshot.New()) {
						// The window is opaque. A bare GtkBox draws no background, so without this the
						// canvas's own dotted backdrop shows through the whole design and the preview reads
						// as floating controls rather than a window. WinForms gets this for free from the
						// form's BackColor; here it has to be painted.
						if (root is Gtk.Window || session.NativeIsDialog) {
							var whole = new Graphene.Rect();
							whole.Init(0, 0, width, height);
							frame.AppendColor(darkChrome ? CaptionColor(0.12, 0.12, 0.12) : CaptionColor(1.0, 1.0, 1.0), whole);
						}
						if (content != null) frame.AppendNode(content);
						node = frame.ToNode();
					}
					if (node == null) throw new InvalidOperationException("GTK produced an empty render node.");
					renderer ??= CreateRenderer();
					// The viewport has to be explicit. A node's bounds are the extent of what it drew, not the
					// allocation it drew into: a background-less Box with a label and a button reports 806x62 at
					// (-3, 2.66) - the two rows plus the button's shadow - for content allocated 800x600, and a
					// null viewport renders exactly those bounds. Clip to the allocation instead.
					var viewport = new Graphene.Rect();
					viewport.Init(0, 0, width, height);
					using var texture = renderer.RenderTexture(node, viewport);
					// Whatever GTK produced is what the canvas has to lay out, so report the texture's size and
					// not the size that was requested. A frame that claims more pixels than it carries is what
					// turned a too-small render into a stretched, distorted surface.
					width = Math.Max(1, texture.Width);
					height = Math.Max(1, texture.Height);
					node.Unref();
					var pngPath = Path.Combine(Path.GetTempPath(), "OpenDevelop-GtkPreview-" + Guid.NewGuid().ToString("N") + ".png");
					try {
						if (!texture.SaveToPng(pngPath)) throw new InvalidOperationException("GTK could not encode the preview texture.");
						return File.ReadAllBytes(pngPath);
					} finally { try { File.Delete(pngPath); } catch { } }
				} finally {
					settings.GtkApplicationPreferDarkTheme = previousTheme;
				}
			}
		}

		static void ApplyCss(DocumentSession session, Gtk.Widget root, string? cssPath)
		{
			session.DisposeCss();
			if (string.IsNullOrEmpty(cssPath)) return;
			try {
				// Gir.Core exposes these GTK 4 APIs, but its generated priority enum has changed
				// names across releases. The native value is GTK_STYLE_PROVIDER_PRIORITY_APPLICATION.
				dynamic provider = Gtk.CssProvider.New();
				provider.LoadFromPath(cssPath);
				// A provider added to one widget's StyleContext does not cascade into descendants.
				// Attach it to the display for this render instead; DisposeCss removes it before a
				// different pooled document can be painted.
				dynamic display = root.GetDisplay();
				Gtk.StyleContext.AddProviderForDisplay(display, provider, 600);
				session.CssProvider = provider;
				session.CssDisplay = display;
			} catch (Exception ex) {
				session.PreviewDiagnostics.Add("GTK preview CSS '" + cssPath + "' was ignored: " + ex.GetBaseException().Message);
			}
		}

		static Gsk.CairoRenderer CreateRenderer()
		{
			var value = Gsk.CairoRenderer.New();
			value.Realize(null);
			return value;
		}

			/// <summary>Builds a .ui document the way a preview does and prints what GTK ended up allocating,
		/// without the IDE in the loop. The render path runs inside a child process behind RPC, so a size
		/// that disagrees with the declared default is otherwise only visible as a stretched preview;
		/// this reproduces it in one step and says which of measure, default size or allocate is wrong.
		/// Reached as: GtkDesigner.Host --probe &lt;file.ui&gt; [objectId]</summary>
	/// <summary>Lists the realized widget tree with the size each was actually allocated, which is
		/// what tells a parse problem (a control missing from the tree) apart from a layout one (the control
		/// is there but was given no space).</summary>
		static string DescribeWidgetTree(Gtk.Widget widget, int depth)
		{
			if (depth > 8) return "";
			var line = new System.Text.StringBuilder();
			line.Append(new string(' ', depth * 2)).Append(widget.GetType().Name)
				.Append(" size=").Append(widget.GetWidth()).Append('x').Append(widget.GetHeight()).Append('\n');
			// GTK4 dropped GtkContainer: children are reached through the widget's own first-child /
			// next-sibling chain.
			for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling())
				line.Append(DescribeWidgetTree(child, depth + 1));
			return line.ToString();
		}

		static void DrainMainContext()
		{
			var context = GLib.MainContext.Default();
			for (var iteration = 0; iteration < 8 && context.Pending(); iteration++) context.Iteration(false);
		}
	}
	DesignerElementNode Node(DocumentSession session, GtkUiNode node, string? parentClass = null)
	{
		var described = NodeOf(session, node, parentClass);
		// GTK is loaded once a picture was drawn; without bounds there is nothing to drag.
		if (session.NativeBounds.Count > 0)
			childOrder?.SetValue(described, GtkDropPlanner.ChildOrder(node.ClassName, node.Properties.GetValueOrDefault("orientation"),
				Gtk.Widget.GetDefaultDirection() == Gtk.TextDirection.Rtl));
		return described;
	}
	DesignerElementNode NodeOf(DocumentSession session, GtkUiNode node, string? parentClass) { session.NativeBounds.TryGetValue(node.Id, out var bounds); return new() { Id = node.Id, Name = node.Id, Type = node.ClassName, X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
		// The IDE adds a clicked toolbox item and a paste to the nearest node that says it takes children.
		HasContentCollection = GtkDropPlanner.Containers.Contains(node.ClassName),
		Properties = GtkPropertyMetadata.PropertiesFor(node, parentClass, session.References).Prepend(new DesignerPropertyInfo { Name = "$id", DisplayName = "ID", Value = node.Id, Category = "Identity" })
			.Concat(ItemsRow(session, node)).Concat(StyleClassesRow(session, node)).ToList(),
		Events = EventsOf(session, node),
		Children = node.Children.Select(n => Node(session, n, node.ClassName)).ToList() }; }
	static List<DesignerEventInfo> EventsOf(DocumentSession session, GtkUiNode node)
	{
		var handlers = session.Editor.GetSignals(node.Id);
		var events = GtkPropertyMetadata.SignalsFor(node.ClassName, SignalsFor)
			.Select(name => new DesignerEventInfo { Name = name, Category = GtkText.Get("Signals", "GTK Signals"), Handler = handlers.GetValueOrDefault(name) ?? "" }).ToList();
		var usual = GtkPropertyMetadata.DefaultSignalOf(node.ClassName, SignalsFor);
		if (events.Find(e => e.Name == usual) is { } chosen)
			isDefaultEvent?.SetValue(chosen, true);
		return events;
	}
	// Since OpenDevelop 6.0.1. By name, so that this host can still be built against 6.0.0, where a double click binds nothing.
	static readonly System.Reflection.PropertyInfo? isDefaultEvent = typeof(DesignerEventInfo).GetProperty("IsDefault");
	// Since the version after 6.0.1, also by name: without it a drag takes the place of the sibling it is dropped on.
	static readonly System.Reflection.PropertyInfo? childOrder = typeof(DesignerElementNode).GetProperty("ChildOrder");
	/// <summary>A GtkDropDown's strings as the shared <c>ItemsCollection</c> row (read-only to generic
	/// editing; the list editor commits through design/set-items).</summary>
	static IEnumerable<DesignerPropertyInfo> ItemsRow(DocumentSession session, GtkUiNode node)
	{
		if (session.Editor.GetItems(node.Id) is not { } items) yield break;
		yield return new DesignerPropertyInfo {
			Name = "$items", DisplayName = GtkText.Get("Items", "Items"), Category = session.Editor.ItemsModelClass(node.Id) ?? "GtkDropDown", Kind = "Collection", EditorKind = "ItemsCollection",
			IsReadOnly = true, Value = items.Count == 1 ? GtkText.Get("OneItem", "(1 item)") : string.Format(GtkText.Get("ItemCount", "({0} items)"), items.Count),
			CollectionItems = items.ToList(), ShouldSerialize = items.Count > 0
		};
	}

	const string StyleClassesRowName = "$styleClasses";
	/// <summary>A widget's CSS classes (its <c>&lt;style&gt;</c>) as a second <c>ItemsCollection</c> row.</summary>
	static IEnumerable<DesignerPropertyInfo> StyleClassesRow(DocumentSession session, GtkUiNode node)
	{
		var classes = session.Editor.GetStyleClasses(node.Id);
		if (classes.Count == 0 && GtkPropertyMetadata.Catalog?.IsA(node.ClassName, "GtkWidget") != true) yield break;
		yield return new DesignerPropertyInfo {
			Name = StyleClassesRowName, DisplayName = GtkText.Get("StyleClasses", "Style classes"), Category = "Common", Kind = "Collection", EditorKind = "ItemsCollection",
			Description = GtkText.Get("StyleClasses.Description", "The CSS classes in the object's <style>, such as suggested-action."),
			IsReadOnly = true, Value = string.Join(", ", classes), CollectionItems = classes.ToList(), ShouldSerialize = classes.Count > 0
		};
	}

	/// <summary>The drop planner's view of a node: measured bounds, orientation and grid cell.</summary>
	static GtkDropNode DropNode(DocumentSession session, GtkUiNode node)
	{
		session.NativeBounds.TryGetValue(node.Id, out var b);
		int Layout(string name, int fallback) => node.Layout != null && node.Layout.TryGetValue(name, out var v) && int.TryParse(v, out var i) ? i : fallback;
		return new GtkDropNode(node.Id, node.ClassName, b.X, b.Y, b.Width, b.Height,
			node.Children.Select(c => DropNode(session, c)).ToList(),
			node.Properties.TryGetValue("orientation", out var o) ? o : null,
			Layout("column", 0), Layout("row", 0), Layout("column-span", 1), Layout("row-span", 1));
	}

	static GtkUiNode? PreviewRoot(DocumentSession session) => session.Editor.PreviewRoot(GtkPropertyMetadata.Catalog);

	/// <summary>The node with <paramref name="id"/> and its parent's class (null for a root).</summary>
	static (GtkUiNode? Node, string? ParentClass) Locate(GtkUiDocumentEditor editor, string id)
	{
		foreach (var root in editor.Roots) {
			if (root.Id == id) return (root, null);
			var stack = new Stack<GtkUiNode>(); stack.Push(root);
			while (stack.Count > 0) {
				var parent = stack.Pop();
				foreach (var child in parent.Children) {
					if (child.Id == id) return (child, parent.ClassName);
					stack.Push(child);
				}
			}
		}
		return (null, null);
	}
	static IEnumerable<string> SignalsFor(string type) => type switch {
		"GtkButton" => new[] { "clicked", "activate" },
		"GtkEntry" or "GtkPasswordEntry" => new[] { "activate", "changed" },
		"GtkCheckButton" => new[] { "toggled", "activate" },
		"GtkWindow" or "GtkApplicationWindow" => new[] { "close-request", "show", "hide" },
		_ => new[] { "show", "hide" }
	};
	void MeasureNativeBounds(DocumentSession session)
	{
		session.NativeBounds.Clear(); if (!string.IsNullOrEmpty(session.Editor.Error) || PreviewRoot(session) is not { Id: var rootId }) return;
		try {
			var xml = PreviewXml(session);
			using var builder = BuildFrom(xml); if (builder.GetObject(rootId) is not Gtk.Widget built) return;
			var (root, contentWidth, contentHeight, _) = DrawnRoot(built);
			root.Measure(Gtk.Orientation.Horizontal, -1, out var minWidth, out var naturalWidth, out _, out _); var width = Math.Max(1, naturalWidth);
			root.Measure(Gtk.Orientation.Vertical, width, out var minHeight, out var naturalHeight, out _, out _); var height = Math.Max(1, naturalHeight);
			if (root is Gtk.Window window) (width, height) = WindowSize(window, width, height);
			width = Math.Max(width, contentWidth); height = Math.Max(height, contentHeight);
			root.Allocate(width, height, -1, null); session.NativeBounds[rootId] = (0, 0, width, height);
			foreach (var node in session.Editor.Roots.SelectMany(Flatten)) if (node.Id != rootId && builder.GetObject(node.Id) is Gtk.Widget widget && widget.ComputeBounds(root, out var rect)) session.NativeBounds[node.Id] = (rect.GetX(), rect.GetY(), rect.GetWidth(), rect.GetHeight());
		} catch { session.NativeBounds.Clear(); }
	}
	static IEnumerable<GtkUiNode> Flatten(GtkUiNode node) => new[] { node }.Concat(node.Children.SelectMany(Flatten));
	static int Count(DesignerElementNode node) => 1 + node.Children.Sum(Count);
	T OnGtkThread<T>(Func<T> action)
	{
		if (Environment.CurrentManagedThreadId == gtkThreadId) return action();
		using var completed = new ManualResetEventSlim();
		T? result = default;
		Exception? failure = null;
		gtkWork.Enqueue(() => {
			try { result = action(); } catch (Exception ex) { failure = ex; } finally { completed.Set(); }
		});
		gtkWorkAvailable.Set();
		completed.Wait();
		if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
		return result!;
	}
	void EnsureSession(string candidate) => documents.ValidateSession(candidate);
	DocumentSession GetOrCreate(string documentId) => documents.GetOrAdd(sessionId, documentId, () => new DocumentSession(documentId));
	DocumentSession Get(string documentId) => documents.Get(sessionId, documentId);
	static void EnsureVersion(DocumentSession session, long candidate) { if (candidate != session.Version) throw new DesignerStaleVersionException(candidate, session.Version); }
	[JsonRpcMethod("ping")] public object Ping() => new();
	[JsonRpcMethod("shutdown")] public object Shutdown()
	{
		documents.CloseAll(session => OnGtkThread(() => { session.DisposeNative(); session.DisposeResources(); return true; }));
		shutdown.Set(); gtkWorkAvailable.Set(); return new();
	}
	public void WaitForShutdown()
	{
		// Own the default main context for the host's whole life. Gir.Core releases a GObject
		// wrapper (from the GC finalizer thread too) through MainContext.Invoke, which runs the
		// callback INLINE on the calling thread whenever that thread can acquire the context.
		// This loop only held it during Iteration, so the finalizer thread usually could, and
		// called into GTK concurrently with this thread - a native 0xC0000005 in
		// ToggleRegistration.RemoveToggleRef. Owned here, those releases are queued to the
		// context and run on this thread in the Iteration below.
		var acquired = gtkContext.Acquire();
		try {
			while (!shutdown.IsSet) {
				while (gtkWork.TryDequeue(out var action)) action();
				while (gtkContext.Pending()) gtkContext.Iteration(false);
				gtkWorkAvailable.WaitOne(10);
			}
		} finally {
			if (acquired) gtkContext.Release();
		}
	}
	public void OnParentDisconnected() { shutdown.Set(); gtkWorkAvailable.Set(); }
	sealed class DocumentSession : ISourceModelSession
	{
		public DocumentSession(string documentId) => DocumentId = documentId;
		public string DocumentId { get; }
		public GtkUiDocumentEditor Editor { get; } = new();
		public Dictionary<string, (double X, double Y, double Width, double Height)> NativeBounds { get; } = new(StringComparer.Ordinal);
		public string RenderDiagnostic = "";
		public DesignerWindowChrome? WindowChrome;
		public List<string> PreviewDiagnostics = new();
		public string CachedRenderKey = "";
		public DesignerRenderFrame? CachedRender;
		/// <summary>What the document's object-valued properties can name, for the tree being sent.</summary>
		public GtkReferenceTargets? References;
		public Gtk.Builder? NativeBuilder;
		public Gtk.Widget? NativeRoot;
		/// <summary>The hidden window around a root that is no window: GTK realizes and draws a widget only inside one.</summary>
		public Gtk.Window? NativeHolder;
		public GtkProjectResources? Resources;
		string ResourcesKey = "";
		/// <summary>Diagnostics from the sibling GResource manifests. Replaced on every native load so
		/// a fixed manifest stops reporting the old failure.</summary>
		public List<string> ResourceDiagnostics = new();
		public string NativeResourceKey = "";
		public IDisposable? CssProvider;
		public object? CssDisplay;
		public string NativeRootId = "";
		public (int Width, int Height) NativeContentSize;
		public bool NativeIsDialog;
		public long NativeVersion = -1;
		public string FileName = "";
		public long Version { get; set; }
		public string Theme = "Light";
		public void LoadNative(string xml, string rootId, string resourceKey)
		{
			DisposeNative();
			NativeResourceKey = resourceKey;
			NativeBuilder = BuildFrom(xml);
			NativeRoot = NativeBuilder.GetObject(rootId) as Gtk.Widget;
			if (NativeRoot != null) (NativeRoot, NativeContentSize.Width, NativeContentSize.Height, NativeIsDialog) = DrawnRoot(NativeRoot);
			// A popover is a surface of its own, not content of a window.
			if (NativeRoot != null && NativeRoot is not (Gtk.Window or Gtk.Popover) && !(GtkAdwaita.Available && IsAdwDialog(NativeRoot)) && NativeRoot.GetParent() == null) {
				NativeHolder = Gtk.Window.New();
				NativeHolder.SetDecorated(false);
				NativeHolder.SetChild(NativeRoot);
			}
			NativeRootId = rootId;
			NativeVersion = Version;
		}
		public void DisposeNative()
		{
			DisposeCss();
			if (NativeHolder != null) { NativeHolder.SetChild(null); NativeHolder.Destroy(); NativeHolder = null; }
			else if (NativeRoot is Gtk.Window window) { window.SetVisible(false); window.Destroy(); }
			else if (NativeRoot != null) { NativeRoot.SetVisible(false); NativeRoot.Unrealize(); }
			NativeRoot = null;
			NativeBuilder?.Dispose();
			NativeBuilder = null;
			NativeResourceKey = "";
			NativeVersion = -1;
		}
		/// <summary>Registers the project's resources unless that is done for their present content, and returns the digest.
		/// It must come before every GtkBuilder: GTK ends the process over a picture whose resource is not registered.</summary>
		public string EnsureResources()
		{
			var key = GtkProjectResources.Fingerprint(FileName);
			if (Resources != null && ResourcesKey == key) return key;
			DisposeResources();
			Resources = GtkProjectResources.Load(FileName, ResourceDiagnostics);
			ResourcesKey = key;
			return key;
		}
		public void DisposeResources()
		{
			Resources?.Dispose();
			Resources = null;
			ResourcesKey = "";
			ResourceDiagnostics.Clear();
		}
		public void DisposeCss()
		{
			try {
				if (CssDisplay != null && CssProvider != null) {
					dynamic display = CssDisplay;
					dynamic provider = CssProvider;
					Gtk.StyleContext.RemoveProviderForDisplay(display, provider);
				}
			} catch { }
			try { CssProvider?.Dispose(); } catch { }
			CssProvider = null;
			CssDisplay = null;
		}
	}
}
