using ICSharpCode.SharpDevelop.Designer.Remote;
using Engine = RehostedWorkflowDesigner.Engine;

namespace ICSharpCode.WorkflowDesigner.Host;

/// <summary>Turns the engine's results into the types of the designer protocol.</summary>
static class ProtocolExtensions
{
	public static DesignerElementNode ToProtocol(this Engine.DesignerElementNode node) => new() {
		Id = node.Id, Path = node.Id, Name = node.Name, Type = node.Type,
		Properties = node.Properties.Select(ToProtocol).ToList(), Children = node.Children.Select(ToProtocol).ToList()
	};

	public static int Count(this Engine.DesignerElementNode node) => 1 + node.Children.Sum(Count);

	static DesignerPropertyInfo ToProtocol(Engine.DesignerPropertyInfo property) => new() {
		Name = property.Name, DisplayName = property.DisplayName, Description = property.Description, Category = property.Category,
		TypeName = property.TypeName, Value = property.Value, Kind = property.Kind, AllowedValues = property.AllowedValues, IsReadOnly = property.IsReadOnly
	};

	public static DesignerToolboxItemInfo ToProtocol(this Engine.DesignerToolboxItemInfo item) => new() {
		Name = item.Name, DisplayName = item.DisplayName, Category = item.Category, Template = item.Description, TypeName = item.TypeName,
		XamlNamespace = item.TypeName.Split(',')[0] is var name && name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : ""
	};

	public static WorkflowArgumentInfo ToProtocol(this Engine.WorkflowArgumentInfo argument) => new() {
		Name = argument.Name, TypeName = argument.TypeName, Direction = argument.Direction, DefaultValue = argument.DefaultValue
	};

	public static WorkflowVariableInfo ToProtocol(this Engine.WorkflowVariableInfo variable) => new() {
		Name = variable.Name, TypeName = variable.TypeName, Scope = variable.Scope, ScopeId = variable.ScopeId, DefaultValue = variable.DefaultValue
	};

	public static WorkflowRunResult ToProtocol(this Engine.WorkflowRunResult result) => new() {
		Succeeded = result.Succeeded, Message = result.Message, Outputs = result.Outputs, Trace = result.Trace
	};

	public static WorkflowDebugState ToProtocol(this Engine.WorkflowDebugState state) => new() {
		IsRunning = state.IsRunning, IsPaused = state.IsPaused, IsIdle = state.IsIdle, CurrentElementId = state.CurrentElementId,
		BreakpointElementIds = state.BreakpointElementIds, Inputs = state.Inputs, Trace = state.Trace,
		Bookmarks = state.Bookmarks.Select(bookmark => new WorkflowBookmarkInfo { Name = bookmark.Name, OwnerDisplayName = bookmark.OwnerDisplayName }).ToList(),
		CallStack = state.CallStack.Select(frame => new WorkflowDebugFrame { ElementId = frame.ElementId, DisplayName = frame.DisplayName, TypeName = frame.TypeName }).ToList()
	};

	public static WorkflowExpressionValidation ToProtocol(this Engine.WorkflowExpressionValidation validation) => new() {
		IsValid = validation.IsValid, Diagnostics = validation.Diagnostics,
		Details = validation.Details.Select(detail => new WorkflowExpressionDiagnostic { Code = detail.Code, Message = detail.Message, Line = detail.Line, Column = detail.Column, Length = detail.Length }).ToList()
	};

	public static WorkflowValidationResult ToProtocol(this Engine.WorkflowValidationResult result) => new() {
		IsValid = result.IsValid,
		Diagnostics = result.Diagnostics.Select(diagnostic => new WorkflowValidationDiagnostic { Message = diagnostic.Message, ElementId = diagnostic.ElementId, PropertyName = diagnostic.PropertyName, IsWarning = diagnostic.IsWarning }).ToList()
	};
}
