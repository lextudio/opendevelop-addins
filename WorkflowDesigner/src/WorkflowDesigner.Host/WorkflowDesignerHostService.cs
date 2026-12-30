using System.Activities;
using System.Reflection;
using System.Security.Cryptography;
using ICSharpCode.SharpDevelop.Designer.Remote;
using StreamJsonRpc;
using Engine = RehostedWorkflowDesigner.Engine;
using WorkflowSession = RehostedWorkflowDesigner.Engine.WorkflowSession;

namespace ICSharpCode.WorkflowDesigner.Host;

/// <summary>The designer protocol over the workflow engine in externals/Rehosted-Workflow-Designer: this class owns the
/// open documents, their versions and the project's assemblies; editing, expressions and running are the engine's.</summary>
sealed class WorkflowDesignerHostService : IDesignerChildService
{
	readonly string expectedToken;
	readonly ManualResetEventSlim shutdown = new(false);
	readonly DesignerDocumentRegistry<DocumentSession> documents = new();
	string sessionId = "";

	public WorkflowDesignerHostService(string expectedToken) => this.expectedToken = expectedToken;

	[JsonRpcMethod("initialize")]
	public HostHandshake Initialize(string token, int protocolVersion, string sessionId)
	{
		if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(expectedToken), Convert.FromHexString(token)))
			throw new UnauthorizedAccessException();
		if (protocolVersion != DesignerProtocol.Version) throw new NotSupportedException();
		documents.Initialize(sessionId);
		this.sessionId = sessionId;
		return new HostHandshake { ProtocolVersion = DesignerProtocol.Version, Runtime = "CoreWF ActivityBuilder", ProcessId = Environment.ProcessId, SessionId = sessionId };
	}

	// Since DesignerProtocol v3 (OpenDevelop d25ca8ee7c) the common client sends the document and
	// an optional presenter viewport together as session/open|update's single "request" argument.
	// Workflow activities are laid out by the addin's own canvas, so the viewport is not consumed.
	[JsonRpcMethod("session/open")] public DesignerSessionState Open(DesignerDocumentRequest request) => Load(request.Snapshot);
	[JsonRpcMethod("session/update")] public DesignerSessionState Update(DesignerDocumentRequest request) => Load(request.Snapshot);

	[JsonRpcMethod("design/capabilities")]
	public DesignerCapabilities GetCapabilities(string sessionId, string documentId)
	{
		return Capabilities(Get(sessionId, documentId).Snapshot);
	}

	[JsonRpcMethod("workflow/refresh-capabilities")]
	public DesignerCapabilities RefreshCapabilities(string sessionId, string documentId, DesignerDocumentSnapshot snapshot)
	{
		var session = Get(sessionId, documentId);
		// A project build changes the activity assemblies, not the in-memory XAML document.
		// Keep its undo history and unsaved edits intact while refreshing only the safe metadata
		// consumed by the toolbox/expression catalog.
		session.Snapshot.ProjectFileName = snapshot.ProjectFileName;
		session.Snapshot.TargetFramework = snapshot.TargetFramework;
		session.Snapshot.ProjectAssemblyPath = snapshot.ProjectAssemblyPath;
		session.Snapshot.ReferencedAssemblyPaths = snapshot.ReferencedAssemblyPaths;
		session.Snapshot.ProjectCodeMode = snapshot.ProjectCodeMode;
		session.Engine.ReferencesChanged();
		return Capabilities(session.Snapshot);
	}

	DesignerCapabilities Capabilities(DesignerDocumentSnapshot snapshot)
	{
		return new DesignerCapabilities {
			Runtime = "CoreWF ActivityBuilder", Version = typeof(Activity).Assembly.GetName().Version?.ToString() ?? "", SessionId = sessionId,
			Toolbox = WorkflowSession.BuiltInToolbox()
				.Concat(string.Equals(snapshot.ProjectCodeMode, "Enabled", StringComparison.OrdinalIgnoreCase) ? ProjectActivities(snapshot) : Enumerable.Empty<Engine.DesignerToolboxItemInfo>())
				.OrderBy(item => item.Category, StringComparer.Ordinal).ThenBy(item => item.DisplayName, StringComparer.Ordinal)
				.Select(item => item.ToProtocol()).ToList()
		};
	}

	/// <summary>The project's assemblies that a workflow can use when it runs in this host. Assemblies that
	/// the host has itself, such as CoreWF, are left out: a second copy would have different types.</summary>
	static IEnumerable<Assembly> LoadedProjectAssemblies(DesignerDocumentSnapshot snapshot)
	{
		if (!string.Equals(snapshot.ProjectCodeMode, "Enabled", StringComparison.OrdinalIgnoreCase)) return Array.Empty<Assembly>();
		return snapshot.ReferencedAssemblyPaths.Append(snapshot.ProjectAssemblyPath)
			.Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path) && !File.Exists(Path.Combine(AppContext.BaseDirectory, Path.GetFileName(path))))
			.Select(LoadProjectAssembly).OfType<Assembly>().ToArray();
	}

	static IEnumerable<Engine.DesignerToolboxItemInfo> ProjectActivities(DesignerDocumentSnapshot snapshot)
	{
		var paths = new[] { snapshot.ProjectAssemblyPath }.Concat(snapshot.ReferencedAssemblyPaths)
			.Where(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path) && path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase);
		foreach (var path in paths) {
			var assembly = LoadProjectAssembly(path);
			if (assembly == null) continue;
			var category = string.Equals(path, snapshot.ProjectAssemblyPath, StringComparison.OrdinalIgnoreCase) ? "Project" : "Referenced activity";
			foreach (var item in WorkflowSession.ToolboxOf(assembly, category)) yield return item;
		}
	}

	static readonly Dictionary<string, (DateTime Stamp, Assembly? Assembly)> projectAssemblies = new(StringComparer.OrdinalIgnoreCase);
	static readonly HashSet<string> projectProbePaths = new(StringComparer.OrdinalIgnoreCase);
	static bool projectResolverInstalled;

	/// <summary>Loads a project or referenced assembly for the toolbox. The bytes are read rather
	/// than <c>Assembly.LoadFrom</c>-ed for two reasons: LoadFrom keeps the build output locked,
	/// and it returns the assembly already loaded from that path, so a rebuilt project kept
	/// showing its previous activity list until the host restarted. Results are cached per
	/// (path, write time) so a refresh that changed nothing does not reload anything.</summary>
	static Assembly? LoadProjectAssembly(string path)
	{
		DateTime stamp;
		try { stamp = File.GetLastWriteTimeUtc(path); } catch { return null; }
		lock (projectAssemblies) {
			if (projectAssemblies.TryGetValue(path, out var cached) && cached.Stamp == stamp) return cached.Assembly;
			InstallProjectAssemblyResolver(Path.GetDirectoryName(path));
			Assembly? assembly = null;
			try { assembly = Assembly.Load(File.ReadAllBytes(path)); }
			catch (Exception exception) {
				// A referenced assembly the designer cannot read is not fatal - the rest of the
				// toolbox still works - but silently dropping it made a missing custom activity
				// impossible to explain.
				Console.Error.WriteLine("WorkflowDesigner: could not load activities from " + path + ": " + exception.Message);
			}
			projectAssemblies[path] = (stamp, assembly);
			return assembly;
		}
	}

	/// <summary>Lets a byte-loaded project assembly find its own dependencies, which sit next to
	/// the file it was read from rather than next to the designer host.</summary>
	static void InstallProjectAssemblyResolver(string? probePath)
	{
		if (!string.IsNullOrEmpty(probePath)) projectProbePaths.Add(probePath!);
		if (projectResolverInstalled) return;
		projectResolverInstalled = true;
		AppDomain.CurrentDomain.AssemblyResolve += (_, args) => {
			var simpleName = new AssemblyName(args.Name).Name;
			if (string.IsNullOrEmpty(simpleName)) return null;
			string[] directories;
			lock (projectAssemblies) directories = projectProbePaths.ToArray();
			foreach (var directory in directories) {
				var candidate = Path.Combine(directory, simpleName + ".dll");
				if (!File.Exists(candidate)) continue;
				try { return Assembly.Load(File.ReadAllBytes(candidate)); } catch { }
			}
			return null;
		};
	}

	DesignerSessionState Load(DesignerDocumentSnapshot snapshot)
	{
		documents.ValidateSession(snapshot.SessionId);
		var file = snapshot.Files.FirstOrDefault(f => f.Kind == "Designer") ?? snapshot.Files.FirstOrDefault();
		var session = documents.GetOrAdd(snapshot.SessionId, snapshot.DocumentId, () => new DocumentSession(snapshot.DocumentId));
		// The new text gets a new engine. A run of the old text must not go on where nobody can stop it.
		session.Engine.CancelRun();
		var breakpoints = session.Engine.GetDebugState().BreakpointElementIds;
		var text = file?.Text ?? "";
		session.Ignorable = IgnorableMarkup.TakeOut(ref text);
		session.Engine = new WorkflowSession(text);
		session.FirstVersion = snapshot.Version;
		session.FileName = file?.FileName ?? snapshot.DesignerFileName;
		session.Snapshot = snapshot;
		foreach (var id in breakpoints)
			try { session.Engine.ToggleBreakpoint(id); } catch (InvalidOperationException) { } // no such activity any more
		return State(session, session.Engine.GetState());
	}

	DesignerSessionState Edit(string sessionId, string documentId, long baseVersion, Func<WorkflowSession, Engine.DesignerSessionState> change)
	{
		var session = Get(sessionId, documentId, baseVersion);
		return State(session, change(session.Engine));
	}

	DesignerSessionState State(DocumentSession session, Engine.DesignerSessionState state)
	{
		session.Version = session.FirstVersion + state.Version;
		return new DesignerSessionState {
			SessionId = sessionId, DocumentId = session.DocumentId, Version = session.Version,
			Accepted = state.Accepted, Error = state.Error, CanUndo = state.CanUndo, CanRedo = state.CanRedo, CreatedElementId = state.CreatedElementId,
			RootType = state.Tree?.Type ?? "", ComponentCount = state.Tree?.Count() ?? 0, Tree = state.Tree?.ToProtocol()
		};
	}

	[JsonRpcMethod("design/set-property")]
	public DesignerSessionState SetProperty(string sessionId, string documentId, long baseVersion, string elementId, string propertyName, string value) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.SetProperty(elementId, propertyName, value));

	[JsonRpcMethod("design/rename")]
	public DesignerSessionState Rename(string sessionId, string documentId, long baseVersion, string elementId, string newName) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.SetProperty(elementId, "$displayName", newName));

	// dropTarget is the shared-protocol hint a layout-structured container uses to choose an index
	// or cell. The add-in's canvas does not send one that a workflow could use, so it is accepted and ignored.
	[JsonRpcMethod("design/add-element")]
	public DesignerSessionState AddElement(string sessionId, string documentId, long baseVersion, string parentId, DesignerToolboxItemInfo item, string proposedName, double x, double y, DesignerDropTarget? dropTarget = null) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.AddElement(parentId, string.IsNullOrEmpty(item.TypeName) ? item.Name : item.TypeName));

	[JsonRpcMethod("design/delete-elements")]
	public DesignerSessionState DeleteElements(string sessionId, string documentId, long baseVersion, string[] elementIds) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.DeleteElements(elementIds));

	[JsonRpcMethod("design/copy-elements")]
	public bool CopyElements(string sessionId, string documentId, string[] elementIds) => Get(sessionId, documentId).Engine.CopyElements(elementIds);

	[JsonRpcMethod("design/cut-elements")]
	public DesignerSessionState CutElements(string sessionId, string documentId, long baseVersion, string[] elementIds) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.CutElements(elementIds));

	[JsonRpcMethod("design/paste-elements")]
	public DesignerSessionState PasteElements(string sessionId, string documentId, long baseVersion, string parentId) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.PasteElements(parentId));

	[JsonRpcMethod("workflow/move-element")]
	public DesignerSessionState MoveElement(string sessionId, string documentId, long baseVersion, string elementId, int offset) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.MoveElement(elementId, offset));

	[JsonRpcMethod("design/undo")]
	public DesignerSessionState Undo(string sessionId, string documentId, long baseVersion) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.Undo());

	[JsonRpcMethod("design/redo")]
	public DesignerSessionState Redo(string sessionId, string documentId, long baseVersion) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.Redo());

	[JsonRpcMethod("session/flush")]
	public DesignerEditSet Flush(string sessionId, string documentId, long baseVersion)
	{
		var session = Get(sessionId, documentId, baseVersion);
		return new DesignerEditSet {
			SessionId = sessionId, DocumentId = documentId, BaseVersion = session.Version,
			Files = { new DesignerSourceFileSnapshot { FileName = session.FileName, Kind = "Designer", Text = session.Ignorable.PutBack(session.Engine.ToXaml()) } }
		};
	}

	[JsonRpcMethod("session/close")]
	public object Close(string sessionId, string documentId)
	{
		documents.ValidateSession(sessionId);
		documents.Remove(sessionId, documentId, _ => { });
		return new();
	}

	[JsonRpcMethod("workflow/get-arguments")]
	public List<WorkflowArgumentInfo> GetArguments(string sessionId, string documentId) => Get(sessionId, documentId).Engine.GetArguments().Select(item => item.ToProtocol()).ToList();

	[JsonRpcMethod("workflow/add-argument")]
	public DesignerSessionState AddArgument(string sessionId, string documentId, long baseVersion, string name, string typeName, string defaultValue, string direction = "In") =>
		Edit(sessionId, documentId, baseVersion, engine => engine.AddArgument(name, typeName, defaultValue, direction));

	[JsonRpcMethod("workflow/remove-argument")]
	public DesignerSessionState RemoveArgument(string sessionId, string documentId, long baseVersion, string name) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.RemoveArgument(name));

	[JsonRpcMethod("workflow/update-argument")]
	public DesignerSessionState UpdateArgument(string sessionId, string documentId, long baseVersion, string oldName, string newName, string typeName, string defaultValue, string direction = "In") =>
		Edit(sessionId, documentId, baseVersion, engine => engine.UpdateArgument(oldName, newName, typeName, defaultValue, direction));

	[JsonRpcMethod("workflow/get-variables")]
	public List<WorkflowVariableInfo> GetVariables(string sessionId, string documentId) => Get(sessionId, documentId).Engine.GetVariables().Select(item => item.ToProtocol()).ToList();

	[JsonRpcMethod("workflow/get-variable-scopes")]
	public List<WorkflowVariableInfo> GetVariableScopes(string sessionId, string documentId) => Get(sessionId, documentId).Engine.GetVariableScopes().Select(item => item.ToProtocol()).ToList();

	[JsonRpcMethod("workflow/add-variable")]
	public DesignerSessionState AddVariable(string sessionId, string documentId, long baseVersion, string name, string typeName, string defaultValue, string scopeId = "") =>
		Edit(sessionId, documentId, baseVersion, engine => engine.AddVariable(name, typeName, defaultValue, scopeId));

	[JsonRpcMethod("workflow/update-variable")]
	public DesignerSessionState UpdateVariable(string sessionId, string documentId, long baseVersion, string oldName, string newName, string typeName, string defaultValue, string scopeId = "") =>
		Edit(sessionId, documentId, baseVersion, engine => engine.UpdateVariable(oldName, newName, typeName, defaultValue, scopeId));

	[JsonRpcMethod("workflow/remove-variable")]
	public DesignerSessionState RemoveVariable(string sessionId, string documentId, long baseVersion, string name, string scopeId = "") =>
		Edit(sessionId, documentId, baseVersion, engine => engine.RemoveVariable(name, scopeId));

	[JsonRpcMethod("workflow/get-imports")]
	public List<string> GetImports(string sessionId, string documentId) => Get(sessionId, documentId).Engine.GetImports();

	[JsonRpcMethod("workflow/add-import")]
	public DesignerSessionState AddImport(string sessionId, string documentId, long baseVersion, string namespaceName) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.AddImport(namespaceName));

	[JsonRpcMethod("workflow/remove-import")]
	public DesignerSessionState RemoveImport(string sessionId, string documentId, long baseVersion, string namespaceName) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.RemoveImport(namespaceName));

	[JsonRpcMethod("workflow/validate-expression")]
	public WorkflowExpressionValidation ValidateExpression(string sessionId, string documentId, string expression, string? elementId = null, string? propertyName = null)
	{
		var session = Get(sessionId, documentId);
		using var references = ProjectReferences.For(session.Snapshot).Use();
		return session.Engine.ValidateExpression(expression, elementId, propertyName).ToProtocol();
	}

	[JsonRpcMethod("workflow/validate")]
	public WorkflowValidationResult ValidateWorkflow(string sessionId, string documentId, long baseVersion)
	{
		var session = Get(sessionId, documentId, baseVersion);
		using var references = ProjectReferences.For(session.Snapshot).Use();
		return session.Engine.ValidateWorkflow().ToProtocol();
	}

	[JsonRpcMethod("workflow/complete-expression")]
	public WorkflowExpressionCompletion CompleteExpression(string sessionId, string documentId, string expression, string prefix, string? elementId = null)
	{
		var session = Get(sessionId, documentId);
		using var references = ProjectReferences.For(session.Snapshot).Use();
		return new WorkflowExpressionCompletion { Items = session.Engine.CompleteExpression(expression, prefix, elementId) };
	}

	// Keep the service implementation synchronous for direct host tests, but never execute it on
	// StreamJsonRpc's dispatch path. A breakpoint deliberately waits for a later Continue/Step
	// request on the very same connection; a synchronous RPC handler would starve that request and
	// turn every real designer breakpoint into a 30-second timeout.
	[JsonRpcMethod("workflow/run")]
	public Task<WorkflowRunResult> RunRpc(string sessionId, string documentId, long baseVersion, Dictionary<string, string>? inputs = null)
		=> Task.Run(() => Run(sessionId, documentId, baseVersion, inputs));

	public WorkflowRunResult Run(string sessionId, string documentId, long baseVersion, Dictionary<string, string>? inputs = null)
	{
		var session = Get(sessionId, documentId, baseVersion);
		// The expressions run in this process, so they compile against the assemblies loaded here.
		Engine.ExpressionReferences.RunAssemblies = LoadedProjectAssemblies(session.Snapshot).ToArray();
		try { return session.Engine.Run(inputs).ToProtocol(); }
		finally { Engine.ExpressionReferences.RunAssemblies = null; }
	}

	[JsonRpcMethod("workflow/cancel-run")]
	public bool CancelRun(string sessionId, string documentId) => Get(sessionId, documentId).Engine.CancelRun();

	[JsonRpcMethod("workflow/toggle-breakpoint")]
	public WorkflowDebugState ToggleBreakpoint(string sessionId, string documentId, string elementId) => Get(sessionId, documentId).Engine.ToggleBreakpoint(elementId).ToProtocol();

	[JsonRpcMethod("workflow/get-debug-state")]
	public WorkflowDebugState GetDebugState(string sessionId, string documentId) => Get(sessionId, documentId).Engine.GetDebugState().ToProtocol();

	[JsonRpcMethod("workflow/continue")]
	public bool ContinueRun(string sessionId, string documentId) => Get(sessionId, documentId).Engine.ContinueRun();

	[JsonRpcMethod("workflow/resume-bookmark")]
	public bool ResumeBookmark(string sessionId, string documentId, string bookmarkName, string? value = null) => Get(sessionId, documentId).Engine.ResumeBookmark(bookmarkName, value);

	[JsonRpcMethod("workflow/step")]
	public bool StepRun(string sessionId, string documentId) => Get(sessionId, documentId).Engine.StepRun();

	[JsonRpcMethod("workflow/step-over")]
	public bool StepOverRun(string sessionId, string documentId) => Get(sessionId, documentId).Engine.StepOverRun();

	[JsonRpcMethod("workflow/step-out")]
	public bool StepOutRun(string sessionId, string documentId) => Get(sessionId, documentId).Engine.StepOutRun();

	[JsonRpcMethod("workflow/connect-flow")]
	public DesignerSessionState ConnectFlow(string sessionId, string documentId, long baseVersion, string sourceId, string targetId) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.ConnectFlow(sourceId, targetId));

	[JsonRpcMethod("workflow/connect-flow-decision")]
	public DesignerSessionState ConnectFlowDecision(string sessionId, string documentId, long baseVersion, string sourceId, string targetId, bool trueBranch) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.ConnectFlowDecision(sourceId, targetId, trueBranch));

	[JsonRpcMethod("workflow/set-flow-start")]
	public DesignerSessionState SetFlowStart(string sessionId, string documentId, long baseVersion, string elementId) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.SetFlowStart(elementId));

	[JsonRpcMethod("workflow/disconnect-flow")]
	public DesignerSessionState DisconnectFlow(string sessionId, string documentId, long baseVersion, string sourceId, string branch) =>
		Edit(sessionId, documentId, baseVersion, engine => engine.DisconnectFlow(sourceId, branch));

	DocumentSession Get(string sessionId, string documentId)
	{
		documents.ValidateSession(sessionId);
		return documents.Get(sessionId, documentId);
	}

	DocumentSession Get(string sessionId, string documentId, long baseVersion)
	{
		var session = Get(sessionId, documentId);
		if (baseVersion != session.Version) throw new InvalidOperationException($"Stale version {baseVersion}; current is {session.Version}.");
		return session;
	}

	[JsonRpcMethod("ping")] public object Ping() => new();
	[JsonRpcMethod("shutdown")] public object Shutdown() { documents.CloseAll(_ => { }); shutdown.Set(); return new(); }
	public void WaitForShutdown() => shutdown.Wait();
	public void OnParentDisconnected() => shutdown.Set();

	sealed class DocumentSession
	{
		public DocumentSession(string documentId) => DocumentId = documentId;
		public string DocumentId { get; }
		public WorkflowSession Engine { get; set; } = new("");
		public IgnorableMarkup Ignorable { get; set; } = IgnorableMarkup.None;
		public string FileName = "";
		public DesignerDocumentSnapshot Snapshot { get; set; } = new();
		/// <summary>The version of the text that was opened. The engine counts its edits from 0.</summary>
		public long FirstVersion;
		public long Version;
	}
}
