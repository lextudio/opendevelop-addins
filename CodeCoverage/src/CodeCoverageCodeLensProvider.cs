// Copyright (c) 2025 AlphaSierraPapa for the SharpDevelop Team
//
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>
	/// "N% covered" lens (doc/technotes/openlens.md §10.5), on the methods,
	/// constructors and properties the language service reports.
	///
	/// Sourced entirely from <see cref="CodeCoverageService.Results"/> (the last run's in-memory
	/// results - no persisted cache, matching how the CodeCoverage pad itself works) and refreshed
	/// via <see cref="CodeCoverageService.ResultsChanged"/>, not on every keystroke (doc §10.5/§13).
	///
	/// Matching an element to a <see cref="CodeCoverageMethod"/> is by file + member name only, not by
	/// full symbol signature - overload resolution isn't attempted, so two overloads of the same
	/// name in the same file would be conflated. Good enough for a first cut; doc §17.2 discusses the
	/// same tradeoff for reference counts.
	/// </summary>
	[Contribution]
	public sealed class CodeCoverageCodeLensProvider : ExtensionPart, ICodeLensProvider, ITextViewExtensionConfigurationProvider
	{
		public CodeLensProviderConfiguration CodeLensProviderConfiguration => new("Code coverage") { Priority = 2 };

		public TextViewExtensionConfiguration TextViewExtensionConfiguration => new(".cs", ".vb");

		public Task<CodeLens> TryCreateCodeLensAsync(CodeElement codeElement, CodeElementContext codeElementContext, CancellationToken cancellationToken)
		{
			var kind = codeElement.Kind;
			bool hasCode = kind == CodeElementKind.KnownValues.Method || kind == CodeElementKind.KnownValues.Constructor
				|| kind == CodeElementKind.KnownValues.Property || kind == CodeElementKind.KnownValues.Indexer;
			if (!hasCode || string.IsNullOrEmpty(codeElement.Description))
				return Task.FromResult<CodeLens>(null);
			// Cheap: CodeCoverageService.Results is already in memory.
			var coverage = FindCoverage(codeElementContext.Document.FilePath, MemberName(codeElement));
			return Task.FromResult<CodeLens>(coverage is var (visited, total)
				? new CodeCoverageCodeLens(total == 0 ? "not covered" : (visited * 100 / total) + "% covered") : null);
		}

		// The language service describes a method as "Name(Int32)" and a constructor as "Type()"; the coverage results have
		// "Name" and ".ctor".
		static string MemberName(CodeElement element)
		{
			if (element.Kind == CodeElementKind.KnownValues.Constructor)
				return ".ctor";
			int parameters = element.Description.IndexOf('(');
			return parameters < 0 ? element.Description : element.Description.Substring(0, parameters);
		}

		sealed class CodeCoverageCodeLens(string text) : InvokableCodeLens
		{
			public override Task<CodeLensLabel> GetLabelAsync(CodeElementContext codeElementContext, CancellationToken cancellationToken)
				=> Task.FromResult(new CodeLensLabel { Text = text });

			public override Task ExecuteAsync(CodeElementContext codeElementContext, IClientContext clientContext, CancellationToken cancellationToken)
				=> SD.MainThread.InvokeAsync(() => { CodeCoverageService.CodeCoverageHighlighted = true; });
		}

		static (int Visited, int Total)? FindCoverage(string fileName, string memberName)
		{
			int visited = 0, total = 0;
			bool found = false;
			foreach (var result in CodeCoverageService.Results) {
				foreach (var module in result.Modules) {
					foreach (var method in module.Methods) {
						if (!MatchesMember(method, memberName))
							continue;
						var points = method.GetSequencePoints(fileName);
						if (points.Count == 0)
							continue;
						found = true;
						visited += points.Count(p => p.VisitCount != 0);
						total += points.Count;
					}
				}
			}
			return found ? (visited, total) : null;
		}

		static bool MatchesMember(CodeCoverageMethod method, string memberName)
		{
			if (method.Name == memberName)
				return true;
			// A property element's description is the property's own name ("Foo"), but coverage
			// data is recorded against its compiler-generated get_Foo/set_Foo accessor methods -
			// both accessors count toward the same property's coverage.
			if (method.IsProperty && (method.Name == "get_" + memberName || method.Name == "set_" + memberName))
				return true;
			return false;
		}
	}
}
