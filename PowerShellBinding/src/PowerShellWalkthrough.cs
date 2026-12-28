// Copyright (c) LeXtudio. Licensed under the MIT license.

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>The walkthrough of PowerShell: from the installation to a script that runs, stops at a breakpoint and has a test.</summary>
	public static class PowerShellWalkthrough
	{
		[Contribution]
		public static Walkthrough WriteScripts { get; } = new("write-powershell", "%Walkthrough.PowerShell.Title%", "%Walkthrough.PowerShell.Description%",
			new WalkthroughStep("install", "%Walkthrough.PowerShell.Install.Title%", "%Walkthrough.PowerShell.Install.Text%") {
				Action = WalkthroughAction.Open("%Walkthrough.PowerShell.Install.Button%", "https://learn.microsoft.com/powershell/scripting/install/installing-powershell"),
			},
			new WalkthroughStep("create", "%Walkthrough.PowerShell.Create.Title%", "%Walkthrough.PowerShell.Create.Text%") {
				CompletedWhen = RunScriptCommand.ScriptActive,
			},
			new WalkthroughStep("write", "%Walkthrough.PowerShell.Write.Title%", "%Walkthrough.PowerShell.Write.Text%") {
				CompletedWhen = RunScriptCommand.ScriptActive & ActivationConstraint.ClientContext("OpenDevelop.ActiveDocumentState", "(^|;)dirty(;|$)"),
			},
			new WalkthroughStep("run", "%Walkthrough.PowerShell.Run.Title%", "%Walkthrough.PowerShell.Run.Text%") {
				Action = WalkthroughAction.Command<RunScriptCommand>("Run PowerShell Script"),
			},
			new WalkthroughStep("selection", "%Walkthrough.PowerShell.Selection.Title%", "%Walkthrough.PowerShell.Selection.Text%"),
			new WalkthroughStep("breakpoint", "%Walkthrough.PowerShell.Debug.Title%", "%Walkthrough.PowerShell.Debug.Text%") {
				Action = WalkthroughAction.Command<DebugScriptCommand>("Debug PowerShell Script"),
				CompletedWhen = ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsDebugging, "^true$")
					& !ActivationConstraint.ClientContext(ClientContextKey.Debugger.IsProcessRunning, "^true$"),
			},
			new WalkthroughStep("arguments", "%Walkthrough.PowerShell.Arguments.Title%", "%Walkthrough.PowerShell.Arguments.Text%"),
			new WalkthroughStep("test", "%Walkthrough.PowerShell.Test.Title%", "%Walkthrough.PowerShell.Test.Text%") {
				Action = WalkthroughAction.Command<RunPesterTestsCommand>("Run Pester Tests"),
			}) { Order = 18 };
	}
}
