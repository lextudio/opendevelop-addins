using System.Reflection;
using Microsoft.CodeAnalysis;
using AssemblyReference = System.Activities.Expressions.AssemblyReference;
using HostReferences = ICSharpCode.WorkflowDesigner.Host.ProjectReferences;

namespace RehostedWorkflowDesigner.Engine;

// What this host adds to the engine in externals/Rehosted-Workflow-Designer, whose sources are compiled into it.

/// <summary>Takes the place of the engine's own ExpressionReferences.cs, which is not compiled. The engine's app checks
/// expressions against the assemblies it ships with; this host checks them against the open project.</summary>
static class ExpressionReferences
{
	static readonly AsyncLocal<IReadOnlyList<Assembly>?> runAssemblies = new();

	/// <summary>The project assemblies that a run started from here compiles its expressions against.</summary>
	public static IReadOnlyList<Assembly>? RunAssemblies { set => runAssemblies.Value = value; }

	public static IReadOnlyList<MetadataReference> For(IEnumerable<Assembly> activityLibraries) => HostReferences.Current.Metadata.ToList();

	public static List<AssemblyReference> ForRun(IEnumerable<Assembly> activityLibraries) =>
		(runAssemblies.Value ?? Array.Empty<Assembly>()).Select(assembly => new AssemblyReference { Assembly = assembly }).ToList();
}

public sealed partial class WorkflowSession
{
	internal static IEnumerable<DesignerToolboxItemInfo> BuiltInToolbox() => StandardActivities().Concat(VirtualToolboxItems());

	internal static IEnumerable<DesignerToolboxItemInfo> ToolboxOf(Assembly assembly, string category) =>
		ActivityTypes(assembly).Select(type => ToolboxItem(type, category));

	/// <summary>A build of the project can change the types that completion offers.</summary>
	internal void ReferencesChanged() { lock (documentGate) completionTypeNames = null; }
}
