using System;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace OpenDevelop.VersoNotebook
{
	[Contribution]
	public sealed class VersoNotebookExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("OpenDevelop.VersoNotebook", new Version(0, 1), "LeXtudio", "Verso Notebooks",
				"Opens Verso (.verso) and Jupyter (.ipynb) notebooks and runs their cells with the Verso engine."),
			// The notebook view is a WPF control of this assembly (UI side). The kernels run in Verso.Host, a process
			// of its own, reached only through IVersoNotebookSession.
			RequiresInProcessHosting = true,
		};

		[Contribution]
		public static FileType Notebooks { get; } = new("OpenDevelop.VersoNotebook.Notebooks", "Verso Notebooks", ".verso", ".ipynb") {
			MimeType = "application/json",
		};
	}

	/// <summary>Opens .verso and .ipynb files as a list of cells.</summary>
	[Contribution]
	public sealed class VersoNotebookEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Verso Notebook", ".verso", ".ipynb");

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> Task.FromResult<RemoteUserControl>(new NotebookControl(new NotebookDocumentModel(Extensibility)));

		internal const string Xaml = """
			<vn:NotebookPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			                  xmlns:vn="clr-namespace:OpenDevelop.VersoNotebook;assembly=OpenDevelop.VersoNotebook" />
			""";
	}

	/// <summary>The document's text plus the extensibility object the panel needs to find the .NET SDK.</summary>
	public sealed class NotebookDocumentModel : TextDocumentModel
	{
		internal NotebookDocumentModel(OpenDevelopExtensibility extensibility)
		{
			Extensibility = extensibility;
		}

		internal OpenDevelopExtensibility Extensibility { get; }

		/// <summary>Raised when the document's view is closed: the panel stops its Verso.Host then.</summary>
		internal event EventHandler Closed;

		internal void Close() => Closed?.Invoke(this, EventArgs.Empty);
	}

	/// <summary>The editor's content; the IDE disposes it when the document is closed.</summary>
	sealed class NotebookControl : RemoteUserControl
	{
		readonly NotebookDocumentModel model;

		public NotebookControl(NotebookDocumentModel model) : base(model, VersoNotebookEditor.Xaml)
		{
			this.model = model;
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
				model.Close();
			base.Dispose(disposing);
		}
	}
}
