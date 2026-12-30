using System;

namespace ICSharpCode.WorkflowDesigner;

/// <summary>What the workflow engine does not know of a file: its line ends and its XML declaration.</summary>
static class FileFormat
{
	/// <summary>Gives the text that the engine wrote the form of the text that it was made from.</summary>
	public static string Restore(string text, string original)
	{
		if (!text.StartsWith("<?xml", StringComparison.Ordinal) && original.StartsWith("<?xml", StringComparison.Ordinal)) {
			var end = original.IndexOf("?>", StringComparison.Ordinal) + 2;
			while (end < original.Length && char.IsWhiteSpace(original[end])) end++;
			text = original[..end] + text;
		}
		text = text.TrimEnd() + original[original.TrimEnd().Length..];
		if (original.Contains('\n')) text = text.ReplaceLineEndings(original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
		return text;
	}
}
