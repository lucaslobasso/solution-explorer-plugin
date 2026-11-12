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
    [switch]$SkipBuild,
    # Turn the solution copy into a git repository on a feature branch with uncommitted work (for the Changes views).
    [switch]$InitGit,
    # Text for .slnexplorer.user.json in the solution copy (personal settings such as vimKeys or windowMode).
    [string]$PersonalConfig,
    # Keep the solution copy (and its .vs state) from the previous run in OutDir, to test what is remembered between sessions.
    [switch]$ReuseCopy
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
$kept = $null
if ($ReuseCopy -and (Test-Path (Join-Path $OutDir 'solution'))) {
    $kept = Join-Path $env:TEMP ('slnexp-keep-' + [guid]::NewGuid().ToString('N'))
    Move-Item (Join-Path $OutDir 'solution') $kept
}
if (Test-Path $OutDir) { Remove-Item $OutDir -Recurse -Force }
New-Item -ItemType Directory $OutDir | Out-Null
if ($kept) { Move-Item $kept (Join-Path $OutDir 'solution') }
$scriptCopy = Join-Path $OutDir 'script.txt'
Copy-Item (Resolve-Path (Join-Path $root $Script)).Path $scriptCopy

# Work on a fresh copy of the solution so tests that create, rename and delete files never touch the repo.
$srcSln = (Resolve-Path (Join-Path $root $Solution)).Path
$copyDir = Join-Path $OutDir 'solution'
if (-not (Test-Path $copyDir)) { Copy-Item (Split-Path -Parent $srcSln) $copyDir -Recurse }
$sln = Join-Path $copyDir (Split-Path -Leaf $srcSln)
if ($PersonalConfig) { Set-Content (Join-Path $copyDir '.slnexplorer.user.json') $PersonalConfig -NoNewline }

if ($InitGit) {
    function G { & git -C $copyDir @args 2>&1 | Out-Null; if ($LASTEXITCODE -ne 0) { throw "git $args failed" } }
    Set-Content (Join-Path $copyDir '.gitignore') "bin/`nobj/`n.vs/`n" -NoNewline
    G init -b main; G config user.email t@example.com; G config user.name Tester; G config commit.gpgsign false
    G add -A; G commit -m base
    G checkout -b develop
    Set-Content (Join-Path $copyDir 'src\Api\DevOnly.cs') "namespace Api; public class DevOnly { }"
    G add -A; G commit -m develop-work
    G checkout -b feature/x                                   # stems from develop, not main
    Set-Content (Join-Path $copyDir 'src\Api\Feature.cs') "namespace Api; public class Feature { }"
    G add -A; G commit -m feature-work
    # Uncommitted work: an edit, a new file, a new folder, and a delete.
    Add-Content (Join-Path $copyDir 'src\Api\Controllers\CustomerController.cs') "// edited"
    Set-Content (Join-Path $copyDir 'src\Api\Brand New.cs') "namespace Api; public class BrandNew { }"
    New-Item -ItemType Directory (Join-Path $copyDir 'src\Dal\Generated') | Out-Null
    Set-Content (Join-Path $copyDir 'src\Dal\Generated\One.cs') "namespace Dal; public class One { }"
    Remove-Item (Join-Path $copyDir 'src\Api\Controllers\OrderController.cs')
}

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
