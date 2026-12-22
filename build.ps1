<#
  Build one add-in project against the installed OpenDevelop (v1 host API); the PowerShell twin of build.sh.
    pwsh ./build.ps1 HexEditor/src/HexEditor.csproj [extra dotnet args]
  The host is OPENDEVELOP_APP_PATH (the application executable) when it is set, else the installation the
  OpenDevelop setup recorded (HKCU, then HKLM: Software\LeXtudio\OpenDevelop), else the default install location of
  the OS. DOTNET may name the dotnet executable; otherwise /usr/local/share/dotnet/dotnet on macOS (never Homebrew's)
  and the dotnet on PATH elsewhere.
  The script takes no named parameters on purpose: PowerShell would read an MSBuild switch such as -p:Name=value as
  -Project:Name=value. Every argument after the project goes to dotnet build unchanged.
#>
$ErrorActionPreference = 'Stop'

function Get-RawArguments {
    # PowerShell parses an argument such as -p:Name=value as a parameter token even into $args. Run as
    # "pwsh -File build.ps1 ...", it arrives as "-p" and "Name=value" with the colon lost, which MSBuild cannot use
    # (-t Build names a second project), so take this script's arguments from the process command line instead.
    $raw = [Environment]::GetCommandLineArgs()
    for ($i = 0; $i -lt $raw.Count; $i++) {
        try { $full = [System.IO.Path]::GetFullPath($raw[$i]) } catch { continue }
        if ([string]::Equals($full, $PSCommandPath, [System.StringComparison]::OrdinalIgnoreCase)) {
            return @($raw | Select-Object -Skip ($i + 1))
        }
    }
    # Invoked with & from another script or a prompt: a colon switch arrives as "-p:" followed by its value; rejoin them.
    $joined = [System.Collections.Generic.List[string]]::new()
    for ($i = 0; $i -lt $args.Count; $i++) {
        $item = [string]$args[$i]
        if ($item -match '^-.*:$' -and $i + 1 -lt $args.Count) { $item += [string]$args[++$i] }
        $joined.Add($item)
    }
    return $joined.ToArray()
}

$all = @(Get-RawArguments @args)
if ($all.Count -lt 1) { throw 'usage: build.ps1 <project relative to the repository root> [extra dotnet args]' }
$project = $all[0]
$extra = @($all | Select-Object -Skip 1)

function Find-OpenDevelopApp {
    if ($env:OPENDEVELOP_APP_PATH) { return $env:OPENDEVELOP_APP_PATH }
    $candidates = [System.Collections.Generic.List[string]]::new()
    if ($IsWindows -or $env:OS -eq 'Windows_NT') {
        # The setup records InstallLocation and keeps Setup.exe in it; a key without it is an installation that is gone.
        foreach ($hive in 'HKCU:', 'HKLM:') {
            $location = (Get-ItemProperty -Path "$hive\Software\LeXtudio\OpenDevelop" -Name InstallLocation -ErrorAction SilentlyContinue).InstallLocation
            if ($location -and (Test-Path -LiteralPath (Join-Path $location 'Setup.exe'))) { $candidates.Add((Join-Path $location 'OpenDevelop.exe')) }
        }
        if ($env:ProgramFiles) { $candidates.Add((Join-Path $env:ProgramFiles 'OpenDevelop\OpenDevelop.exe')) }
        if ($env:LOCALAPPDATA) { $candidates.Add((Join-Path $env:LOCALAPPDATA 'Programs\OpenDevelop\OpenDevelop.exe')) }
    } elseif ($IsMacOS) {
        $candidates.Add('/Applications/OpenDevelop.app/Contents/MacOS/OpenDevelop')
    } else {
        $candidates.Add('/opt/OpenDevelop/OpenDevelop')
        if ($env:HOME) { $candidates.Add((Join-Path $env:HOME '.local/share/OpenDevelop/OpenDevelop')) }
    }
    foreach ($app in $candidates) {
        if (Test-Path -LiteralPath (Join-Path (Split-Path -Parent $app) 'OpenDevelop.host-assemblies.txt')) { return $app }
    }
    throw ("No installed OpenDevelop found (looked for OpenDevelop.host-assemblies.txt beside: " + ($candidates -join ', ') +
        '). Install OpenDevelop 6.0.0 or later, or set OPENDEVELOP_APP_PATH to its application executable.')
}

function Find-Dotnet {
    if ($env:DOTNET) { return $env:DOTNET }
    if ($IsMacOS) { return '/usr/local/share/dotnet/dotnet' }
    $command = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $command) { throw 'dotnet is not on PATH; set DOTNET to the dotnet executable.' }
    return $command.Source
}

$app = Find-OpenDevelopApp
$hostDir = Split-Path -Parent $app
$resolvers = Join-Path $hostDir 'SdkResolvers'
if (-not (Test-Path -LiteralPath (Join-Path $resolvers 'OpenDevelop.Addin.SdkResolver/OpenDevelop.Addin.SdkResolver.dll'))) {
    throw "$hostDir has no SdkResolvers/OpenDevelop.Addin.SdkResolver: it is not an OpenDevelop 6.0.0+ installation, so Sdk=""OpenDevelop.Addin.Sdk"" cannot resolve."
}
$env:OPENDEVELOP_APP_PATH = $app
$env:MSBUILDADDITIONALSDKRESOLVERSFOLDER = $resolvers
$dotnet = Find-Dotnet
$projectPath = Join-Path $PSScriptRoot $project
Write-Host "build.ps1: $projectPath against $hostDir with $dotnet"
& $dotnet build $projectPath --disable-build-servers @extra
exit $LASTEXITCODE
