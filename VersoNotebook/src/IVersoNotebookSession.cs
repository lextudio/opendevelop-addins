using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.VersoNotebook
{
	// The notebook view talks to the kernels only through this interface. It keeps to the rules of a Keystone brokered
	// service shared between processes (Task methods with a CancellationToken last, JSON-serializable parameters and
	// results, events, no properties), so the implementation can move into an out-of-process, workspace-side extension
	// (BrokeredServiceConfiguration with a name and version) without changing the view. The spike creates it in process.
	public interface IVersoNotebookSession
	{
		/// <summary>Opens <paramref name="content"/>; <paramref name="filePath"/> picks the format (.verso, .ipynb, .dib).</summary>
		Task<NotebookSnapshot> OpenAsync(string content, string filePath, CancellationToken cancellationToken);

		/// <summary>Inserts a cell at <paramref name="index"/> (type "code" or "markdown").</summary>
		Task<CellSnapshot> InsertCellAsync(int index, string type, string language, CancellationToken cancellationToken);

		Task RemoveCellAsync(string cellId, CancellationToken cancellationToken);

		Task MoveCellAsync(int fromIndex, int toIndex, CancellationToken cancellationToken);

		Task ClearOutputsAsync(CancellationToken cancellationToken);

		Task UpdateSourceAsync(string cellId, string source, CancellationToken cancellationToken);

		Task<CellRunResult> RunCellAsync(string cellId, CancellationToken cancellationToken);

		Task CancelAsync(CancellationToken cancellationToken);

		Task RestartKernelAsync(CancellationToken cancellationToken);

		Task<IReadOnlyList<CompletionEntry>> GetCompletionsAsync(string cellId, string code, int cursorPosition, CancellationToken cancellationToken);

		Task<IReadOnlyList<VariableEntry>> ListVariablesAsync(CancellationToken cancellationToken);

		/// <summary>The notebook serialized in its own file's format.</summary>
		Task<string> SaveAsync(CancellationToken cancellationToken);

		/// <summary>A cell's outputs changed while it runs (stdout, display updates).</summary>
		event EventHandler<CellOutputsChanged> OutputsChanged;

		/// <summary>A cell started or stopped running.</summary>
		event EventHandler<CellStateChanged> StateChanged;
	}

	public sealed record NotebookSnapshot(string DefaultKernel, IReadOnlyList<CellSnapshot> Cells);

	public sealed record CellSnapshot(string Id, string Type, string Language, string Source, IReadOnlyList<CellOutput> Outputs);

	public sealed record CellOutput(string MimeType, string Content, bool IsError, string ErrorName);

	public sealed record CellRunResult(string CellId, string Status, int ExecutionCount, double ElapsedMs, IReadOnlyList<CellOutput> Outputs, string ErrorMessage);

	public sealed record CompletionEntry(string DisplayText, string InsertText, string Kind, string Description);

	public sealed record VariableEntry(string Name, string TypeName, string ValuePreview);

	public sealed record CellOutputsChanged(string CellId, IReadOnlyList<CellOutput> Outputs);

	public sealed record CellStateChanged(string CellId, string State);
}
