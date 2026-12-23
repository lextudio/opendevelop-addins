using ICSharpCode.SharpDevelop.Designer.Remote;

namespace ICSharpCode.WorkflowDesigner.Host;

static class HostServiceExtensions
{
	/// <summary>Opens a document without a viewport, which the workflow designer does not use.</summary>
	public static DesignerSessionState Open(this WorkflowDesignerHostService service, DesignerDocumentSnapshot snapshot)
		=> service.Open(new DesignerDocumentRequest { Snapshot = snapshot });
}
