#!/usr/bin/env pwsh
# Give the parameters values in Debug > File-Based App Launch Settings, for example -Name 'PowerShell'.
param(
    [string]$Name = 'World'
)

$ErrorActionPreference = 'Stop'

Write-Output "Hello, $Name!"
