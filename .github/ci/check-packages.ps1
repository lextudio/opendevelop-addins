<#
  Check the packages one release runner has packed into artifacts/odaddin: the number addins.txt asks for, one manifest at the
  root of each with the release version as its Identity version, and a size that shows a trimmed host payload.
    pwsh .github/ci/check-packages.ps1 -Runner linux -Version 6.0.2
#>
param(
    [Parameter(Mandatory)][ValidateSet('linux', 'windows', 'macos')][string]$Runner,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot)
$expected = @(& (Join-Path $root 'pack.ps1') -Runner $Runner -List).Count
$packages = @(Get-ChildItem -LiteralPath (Join-Path $root 'artifacts/odaddin') -Filter '*.odaddin')
if ($packages.Count -ne $expected) { throw "expected $expected packages, found $($packages.Count): $($packages.Name -join ', ')" }
foreach ($package in $packages) {
    "$($package.Length) $($package.Name)"
    if ($package.Length -ge 200MB) { throw "$($package.Name) is $($package.Length) bytes; the host payload is probably not trimmed" }
    $zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        $manifests = @($zip.Entries | Where-Object { $_.FullName -notmatch '[\\/]' -and $_.FullName.EndsWith('.addin') })
        if ($manifests.Count -ne 1) { throw "$($package.Name) must have exactly one .addin at its root, has: $($manifests.FullName -join ', ')" }
        $reader = [IO.StreamReader]::new($manifests[0].Open())
        try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        # Only the Identity version counts: a Dependency's version must not satisfy the check.
        $identity = $manifest.SelectSingleNode('/AddIn/Manifest/Identity/@version').Value
        if ($identity -ne $Version) { throw "$($package.Name) carries version '$identity' in its Identity, not $Version" }
    }
    finally { $zip.Dispose() }
}
