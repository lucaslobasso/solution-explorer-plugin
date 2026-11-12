# Builds a Debug VSIX, installs it into the isolated "Dev" Visual Studio hive (never the Exp one a person may
# be using), opens a solution, runs a self-test script inside the explorer, and prints/keeps the results.
# Only the instance this script starts is ever closed.
#
# Usage:  .\scripts\Run-SelfTest.ps1 -Script scripts\selftests\basic.txt [-Solution samples\TestSolution\TestSolution.slnx] [-OutDir out]
param(
    [Parameter(Mandatory)][string]$Script,
    [string]$Solution = 'samples\TestSolution\TestSolution.slnx',
    [string]$OutDir = (Join-Path $env:TEMP 'slnexp-selftest'),
    [int]$TimeoutSeconds = 150,
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$vsPath = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -products * -property installationPath
$devenv = Join-Path $vsPath 'Common7\IDE\devenv.exe'
$installer = Join-Path $vsPath 'Common7\IDE\VSIXInstaller.exe'
$msbuild = Join-Path $vsPath 'MSBuild\Current\Bin\amd64\MSBuild.exe'
$extId = 'SolutionExplorerPlus.7d1c2f5e-3a41-4b9c-8e60-5f2b0a9d4c11'

if (-not $SkipBuild) {
    & $msbuild (Join-Path $root 'src\Explorer.Vsix\Explorer.Vsix.csproj') /restore /p:Configuration=Debug /p:DeployExtension=false /v:minimal /nologo
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }
}
$vsix = Join-Path $root 'src\Explorer.Vsix\bin\Debug\net472\Explorer.Vsix.vsix'

# Reinstall into the Dev hive.
Start-Process $installer -ArgumentList '/quiet', '/rootSuffix:Dev', "/uninstall:$extId" -Wait | Out-Null
$p = Start-Process $installer -ArgumentList '/quiet', '/rootSuffix:Dev', "`"$vsix`"" -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "VSIXInstaller failed ($($p.ExitCode))." }

# Fresh output folder; the script is copied next to its results.
if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
New-Item -ItemType Directory $OutDir | Out-Null
$scriptCopy = Join-Path $OutDir 'script.txt'
Copy-Item (Resolve-Path (Join-Path $root $Script)).Path $scriptCopy

# Work on a fresh copy of the solution so tests that create, rename and delete files never touch the repo.
$srcSln = (Resolve-Path (Join-Path $root $Solution)).Path
$copyDir = Join-Path $OutDir 'solution'
Copy-Item (Split-Path -Parent $srcSln) $copyDir -Recurse
$sln = Join-Path $copyDir (Split-Path -Leaf $srcSln)

$env:SLNEXP_SELFTEST = $scriptCopy
$log = Join-Path $OutDir 'activity.xml'
$proc = Start-Process $devenv -ArgumentList '/rootsuffix', 'Dev', '/log', "`"$log`"", "`"$sln`"", '/command', 'View.SolutionExplorerPlus' -PassThru
Remove-Item Env:\SLNEXP_SELFTEST
Write-Host "Started Dev instance pid $($proc.Id)"

try {
    $done = Join-Path $OutDir 'done.txt'
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (-not (Test-Path $done) -and (Get-Date) -lt $deadline -and (Get-Process -Id $proc.Id -ErrorAction SilentlyContinue)) { Start-Sleep 2 }
    if (Test-Path $done) {
        Start-Sleep 1
        & (Join-Path $PSScriptRoot 'Capture-Window.ps1') -ProcessId $proc.Id -OutFile (Join-Path $OutDir 'window-final.png') | Out-Null
        Write-Host '--- script log'; Get-Content $done
    } else {
        Write-Host 'Timed out waiting for the self-test to finish.'
    }
}
finally {
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
}
Write-Host "--- results in $OutDir"; Get-ChildItem $OutDir | Select-Object Name, Length | Format-Table -AutoSize | Out-String | Write-Host
