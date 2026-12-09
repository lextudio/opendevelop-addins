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

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.UnitTesting;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>
	/// A Run with Code Coverage command, in the IDE's test menus beside the unit testing extension's own run commands.
	/// Like those, it is disabled while tests run: it follows <see cref="ITestService.RunningTestsChanged"/>.
	/// </summary>
	public abstract class CoverageRunCommand : Command
	{
		ITestService testService;

		public override Task InitializeAsync(CancellationToken cancellationToken)
		{
			testService = SD.GetRequiredService<ITestService>();
			testService.RunningTestsChanged += OnRunningTestsChanged;
			UpdateState();
			return Task.CompletedTask;
		}

		void OnRunningTestsChanged(object sender, EventArgs e) => UpdateState();

		void UpdateState() => SetEnabledState(testService.IsRunningTests ? false : null);

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing && testService != null)
				testService.RunningTestsChanged -= OnRunningTestsChanged;
			base.Dispose(isDisposing);
		}

	}

	/// <summary>
	/// Run with Code Coverage in the test context menus (the Unit Tests pad's and the code's), after Run with Debugger,
	/// and on the Unit Tests pad's toolbar between its Run and Stop buttons.
	/// </summary>
	[Contribution]
	public sealed class RunTestWithCodeCoverageCommand : CoverageRunCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.UnitTesting.RunWithCoverage}") {
			Placements = [
				CommandPlacement.KnownPlacements.UnitTestsContextMenu,
				CommandPlacement.KnownPlacements.UnitTestsToolBar.WithInsertPosition(
					insertBefore: typeof(StopTestsCommand).FullName, insertAfter: typeof(RunSelectedTestToolBarCommand).FullName),
			],
			Icon = CodeCoverageExtension.RunIcon,
			EnabledWhen = CodeCoverageExtension.SolutionOpen,
			InsertAfter = typeof(RunSelectedTestWithDebuggerCommand).FullName,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				ITestService testService = SD.GetRequiredService<ITestService>();
				CodeCoverageTestRun.RunTestsWithCoverageAsync(
					TestableCondition.GetTests(testService.OpenSolution, SDExtensibilityHost.CallerOf(context)).ToList());
			});
	}

	/// <summary>Analysis &gt; Test &gt; Run All Tests with Code Coverage: the whole solution's tests.</summary>
	[Contribution]
	public sealed class RunAllTestsWithCodeCoverageCommand : CoverageRunCommand
	{
		public override CommandConfiguration CommandConfiguration => new("${res:ICSharpCode.UnitTesting.RunAllWithCoverage}") {
			Placements = [CommandPlacement.KnownPlacements.TestMenu],
			Icon = CodeCoverageExtension.RunIcon,
			EnabledWhen = CodeCoverageExtension.SolutionOpen,
			InsertAfter = typeof(RunAllTestsInSolutionCommand).FullName,
			InsertBefore = typeof(RunAllTestsInProjectCommand).FullName,
		};

		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				ITestService testService = SD.GetRequiredService<ITestService>();
				if (testService.OpenSolution != null)
					CodeCoverageTestRun.RunTestsWithCoverageAsync(new ITest[] { testService.OpenSolution });
			});
	}
}
