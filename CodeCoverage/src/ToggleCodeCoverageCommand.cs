// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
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

using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>Shows or hides code coverage in the editors; checked while it is shown, which a coverage run also turns on.</summary>
	[Contribution]
	public sealed class ToggleCodeCoverageCommand : ToggleCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.CodeCoverage.ToggleCodeCoverage}") {
			Placements = [CodeCoverageExtension.PadToolBar],
			Icon = "CodeCoverage.Icons.16x16.File",
			Order = 10,
		};

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			CodeCoverageService.CodeCoverageHighlightedChanged += UpdateChecked;
			UpdateChecked();
			return Task.CompletedTask;
		}

		void UpdateChecked() => IsChecked = CodeCoverageService.CodeCoverageHighlighted;

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing)
				CodeCoverageService.CodeCoverageHighlightedChanged -= UpdateChecked;
			base.Dispose(isDisposing);
		}

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => CodeCoverageService.CodeCoverageHighlighted = !CodeCoverageService.CodeCoverageHighlighted);
	}
}
