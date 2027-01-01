<#
  Pack the add-ins listed in addins.txt into artifacts/odaddin/<package>.odaddin against the installed OpenDevelop;
  the PowerShell twin of pack.sh.
    pwsh ./pack.ps1 [-Version X.Y.Z[-suffix]] [-Runner linux|windows|macos] [-List] [name ...]
  -Version  pack at this version instead of VERSION (a release tag's version, pre-release included)
  -Runner   only the add-ins addins.txt assigns to that release runner (never the "none" ones)
  -List     print the selected names and pack nothing
  One version covers the whole repository: each hand-written manifest's Identity version is stamped to it first (the
  Addin SDK requires them to be equal, and the AddIn Manager requires them to equal the release tag). The host is found
  as build.ps1 finds it.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    [string]$Version,
    [ValidateSet('linux', 'windows', 'macos')][string]$Runner,
    [switch]$List,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Names
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if (-not $Version) { $Version = (Get-Content -Raw -LiteralPath (Join-Path $here 'VERSION')).Trim() }
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { throw "'$Version' is not MAJOR.MINOR.PATCH[-suffix]" }
$out = Join-Path $here 'artifacts/odaddin'
if (-not $List) { New-Item -ItemType Directory -Force -Path $out | Out-Null }

$entries = @(Get-Content -LiteralPath (Join-Path $here 'addins.txt') |
    Where-Object { $_.Trim() -and -not $_.StartsWith('#') } |
    ForEach-Object {
        $fields = $_.Split('|')
        [pscustomobject]@{
            Name     = $fields[0]
            Project  = $fields[1]
            Manifest = $fields[2]
            Runner   = if ($fields.Count -gt 3) { $fields[3] } else { '' }
            Extra    = if ($fields.Count -gt 4) { @($fields[4] -split '\s+' | Where-Object { $_ }) } else { @() }
        }
    })
$unknown = @($Names | Where-Object { $_ -and ($entries.Name -notcontains $_) })
if ($unknown) { throw "not in addins.txt: $($unknown -join ', ')" }

foreach ($entry in $entries) {
    $name, $project, $manifest, $extra = $entry.Name, $entry.Project, $entry.Manifest, $entry.Extra
    if ($Names -and $Names -notcontains $name) { continue }
    if ($Runner -and $entry.Runner -ne $Runner) { continue }
    if ($List) { Write-Output $name; continue }
    Write-Host "== packing $name $Version"
    # "-": a manifest the Addin SDK generates (OpenDevelopUseExtensibility); PackOdAddin stamps its version.
    if ($manifest -ne '-') {
        $path = Join-Path $here $manifest
        $text = [System.IO.File]::ReadAllText($path)
        $regex = [regex]'(<Identity\s+name="[^"]+"\s+version=")[^"]*(")'
        $new = $regex.Replace($text, { param($m) $m.Groups[1].Value + $Version + $m.Groups[2].Value }, 1)
        if ($new -eq $text -and -not $text.Contains("version=""$Version""")) { throw "${path}: no Identity version to stamp" }
        [System.IO.File]::WriteAllText($path, $new, [System.Text.UTF8Encoding]::new($false))
    }
    $buildArgs = @($project, '-c', 'Release', '-t:PackOdAddin', '-m:1',
        '-p:OpenDevelopDistributionBuild=true', "-p:OpenDevelopAddinReleaseVersion=$Version",
        "-p:OpenDevelopAddinPackageDir=$out/") + $extra
    & (Join-Path $here 'build.ps1') @buildArgs
    if ($LASTEXITCODE -ne 0) { throw "packing $name failed (exit $LASTEXITCODE)" }
}
if (-not $List) { Get-ChildItem -LiteralPath $out | Format-Table Length, LastWriteTime, Name -AutoSize }
