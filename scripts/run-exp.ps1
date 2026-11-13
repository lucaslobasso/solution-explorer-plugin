# Builds Solution Explorer Plus, installs it into Visual Studio's *experimental* instance, and starts that instance.
# Your normal Visual Studio is never touched. You do NOT need to open Visual Studio yourself first.
#
# Usage (from the repo folder):   .\scripts\run-exp.ps1  [-Solution C:\path\to\My.sln]  [-NoLaunch]
# Everything is also written to  %TEMP%\slnexp-run.log
param(
    [string]$Solution,       # open this solution in the experimental instance (default: none; use File > Open there)
    [switch]$NoLaunch,       # build and install only
    [string]$Hive = 'Exp'    # advanced: which Visual Studio hive to install into
)

$log = Join-Path $env:TEMP 'slnexp-run.log'
"=== run-exp $(Get-Date -Format s)" | Set-Content $log
function Say($text, $color = 'Gray') { Write-Host $text -ForegroundColor $color; Add-Content $log $text }
function Fail($text) {
    Say ''; Say "FAILED: $text" 'Red'; Say "Details are in $log" 'Red'
    if ($Host.Name -eq 'ConsoleHost') { Read-Host 'Press Enter to close' | Out-Null }
    exit 1
}

try {
    $root = Split-Path -Parent $PSScriptRoot
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) { Fail 'Visual Studio is not installed (vswhere.exe not found). Install Visual Studio 2026 with the "Visual Studio extension development" workload.' }
    $vs = & $vswhere -latest -prerelease -products * -requires Microsoft.VisualStudio.Workload.VisualStudioExtension -property installationPath
    if (-not $vs) { Fail 'Visual Studio is installed but without the "Visual Studio extension development" workload. Add it in the Visual Studio Installer.' }
    $devenv = Join-Path $vs 'Common7\IDE\devenv.exe'
    $installer = Join-Path $vs 'Common7\IDE\VSIXInstaller.exe'
    $msbuild = Join-Path $vs 'MSBuild\Current\Bin\amd64\MSBuild.exe'
    Say "Using Visual Studio at $vs"

    # An experimental instance that is already open has the extension's files locked.
    $open = Get-CimInstance Win32_Process -Filter "Name='devenv.exe'" | Where-Object { $_.CommandLine -match "(?i)/rootsuffix\s+$Hive" }
    if ($open) { Fail "The experimental Visual Studio instance ($Hive) is already open. Close it, then run this again." }

    # 1. Build
    Say 'Step 1/3: building...' 'Cyan'
    $out = & $msbuild (Join-Path $root 'src\Explorer.Vsix\Explorer.Vsix.csproj') /restore /p:Configuration=Debug /p:DeployExtension=false /v:minimal /nologo 2>&1
    $out | ForEach-Object { Add-Content $log $_ }
    if ($LASTEXITCODE -ne 0) { $out | Where-Object { $_ -match ' error ' } | Select-Object -First 5 | ForEach-Object { Say $_ 'Red' }; Fail "The build failed (exit code $LASTEXITCODE)." }
    $vsix = Join-Path $root 'src\Explorer.Vsix\bin\Debug\net472\Explorer.Vsix.vsix'
    if (-not (Test-Path $vsix)) { Fail "The build finished but $vsix was not produced." }
    Say "  built $vsix" 'Green'

    # 2. Install into the experimental hive (replacing any earlier version)
    Say "Step 2/3: installing into the experimental instance ($Hive)..." 'Cyan'
    $extId = 'SolutionExplorerPlus.7d1c2f5e-3a41-4b9c-8e60-5f2b0a9d4c11'
    $hiveDir = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\VisualStudio" -Directory -Filter "*$Hive" -ErrorAction SilentlyContinue
    if (-not $hiveDir) {
        Say "  first use: creating the $Hive hive (about 10 seconds)..."
        & $devenv /rootsuffix $Hive /updateconfiguration 2>&1 | Out-Null
    }
    Start-Process $installer -ArgumentList '/quiet', "/rootSuffix:$Hive", "/uninstall:$extId" -Wait | Out-Null   # fine if it was not installed
    $p = Start-Process $installer -ArgumentList '/quiet', "/rootSuffix:$Hive", "`"$vsix`"" -PassThru -Wait
    if ($p.ExitCode -ne 0) {
        $installerLog = Get-ChildItem $env:TEMP -Filter 'dd_VSIXInstaller_*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        Fail "The Visual Studio extension installer failed (exit code $($p.ExitCode)). Its log: $($installerLog.FullName)"
    }
    Say '  installed; refreshing the instance menus (about 10 seconds)...' 'Green'
    & $devenv /rootsuffix $Hive /updateconfiguration 2>&1 | Out-Null

    # 3. Start the experimental instance
    if ($NoLaunch) { Say ('Done (-NoLaunch). Start the experimental instance yourself with:  devenv /rootsuffix ' + $Hive) 'Green'; exit 0 }
    Say 'Step 3/3: starting the experimental Visual Studio...' 'Cyan'
    $args = @('/rootsuffix', $Hive)
    if ($Solution) { $args += "`"$Solution`"" }
    Start-Process $devenv -ArgumentList $args
    Say ''
    Say 'Visual Studio is starting in a separate window (it can take half a minute).' 'Green'
    Say 'In it: open a solution (File > Open), then use View > Solution Explorer Plus (also under Tools).' 'Green'
    Say 'If you cannot find it: press Ctrl+Q and type "Solution Explorer Plus", or check Extensions > Manage Extensions.' 'Green'
    Say 'Keys: Ctrl+L search, Alt+1..9 views, F2 rename, Ctrl+D diff. Full list in README.md.' 'Green'
}
catch {
    Fail $_.Exception.Message
}
