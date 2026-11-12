# Builds the extension, deploys it to the Visual Studio experimental instance, and starts that instance.
# Usage (from the repo root):  .\scripts\run-exp.ps1
$ErrorActionPreference = 'Stop'
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -products * -property installationPath
if (-not $vs) { throw 'Visual Studio not found.' }
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\amd64\MSBuild.exe'
$devenv = Join-Path $vs 'Common7\IDE\devenv.exe'
$root = Split-Path -Parent $PSScriptRoot

& $msbuild (Join-Path $root 'src\Explorer.Vsix\Explorer.Vsix.csproj') /restore /p:Configuration=Debug /p:DeployExtension=true /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)." }

Start-Process $devenv -ArgumentList '/rootsuffix', 'Exp', '/log'
Write-Host 'Started the experimental instance. Open View > Solution Explorer Plus.'
