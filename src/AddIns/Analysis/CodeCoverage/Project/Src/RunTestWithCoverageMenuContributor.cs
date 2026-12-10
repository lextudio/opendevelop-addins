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
using ICSharpCode.SharpDevelop;
using ICSharpCode.UnitTesting;
using OpenDevelop.Extensibility.Commands;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>
	/// The test lens's "Run with Coverage" menu item, invoked at click time against the
	/// then-current test instance (the tree node captured at menu-build time can be stale).
	/// </summary>
	sealed class RunTestWithCoverageMenuContributor : ITestLensMenuContributor
	{
		public DynamicMenuCommand GetMenuItem(Func<ITest> resolveCurrentTest)
			=> new("Run with Coverage", (_, _) => SD.MainThread.InvokeAsync(() => {
				if (resolveCurrentTest() is { } method)
					CodeCoverageTestRun.RunTestsWithCoverageAsync(new[] { method });
			})) { Icon = "CodeCoverage.Icons.16x16.Run" };
	}
}
