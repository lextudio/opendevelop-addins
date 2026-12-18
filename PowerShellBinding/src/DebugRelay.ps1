# Copyright (c) LeXtudio. Licensed under the MIT license.
#
# The debug adapter OpenDevelop starts for a PowerShell script: it joins the IDE's standard input and output to the
# PowerShell Binding's pipe, which carries the session on to the debug console in the terminal.
param([Parameter(Mandatory)][string]$PipeName)

$ErrorActionPreference = 'Stop'
$pipe = [System.IO.Pipes.NamedPipeClientStream]::new('.', $PipeName, [System.IO.Pipes.PipeDirection]::InOut,
    [System.IO.Pipes.PipeOptions]::Asynchronous)
$pipe.Connect(30000)
$toConsole = [Console]::OpenStandardInput().CopyToAsync($pipe)
$toIde = $pipe.CopyToAsync([Console]::OpenStandardOutput())
# Either side ending ends the session.
[void][System.Threading.Tasks.Task]::WaitAny(@($toConsole, $toIde))
$pipe.Dispose()
