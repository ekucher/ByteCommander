<#
.SYNOPSIS
  Збирає інсталятор: публікує застосунок разом із .NET і пакує його через Inno Setup.
.EXAMPLE
  .\installer\Build-Installer.ps1
  Версія береться з FileManager.csproj, результат — у теці dist.
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$OutputDir
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$project = Join-Path $root 'FileManager.csproj'
if (-not $Version) { $Version = ([xml](Get-Content $project -Raw)).SelectSingleNode('//Version').InnerText }
if (-not $OutputDir) { $OutputDir = Join-Path $root 'dist' }
$OutputDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)

$iscc = @("${env:ProgramFiles(x86)}", $env:ProgramFiles, "$env:LOCALAPPDATA\Programs") |
    ForEach-Object { Join-Path $_ 'Inno Setup 6\ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Немає Inno Setup 6. Встановіть: winget install JRSoftware.InnoSetup' }

$app = Join-Path $root 'obj\installer'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }

# Фонові процеси збирання не лишаються: вони тримали б вивід скрипта відкритим.
# Без стиснення в самому файлі: пакує інсталятор, а програма не розпаковується щоразу під час запуску.
dotnet publish $project -c Release -r win-x64 --self-contained true --disable-build-servers -o $app "-p:Version=$Version" `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none
if ($LASTEXITCODE -ne 0) { throw "dotnet publish: код $LASTEXITCODE" }

& $iscc /Qp "/DAppVersion=$Version" "/DSourceDir=$app" "/DOutputDir=$OutputDir" (Join-Path $PSScriptRoot 'ByteCommander.iss')
if ($LASTEXITCODE -ne 0) { throw "ISCC: код $LASTEXITCODE" }

Get-Item (Join-Path $OutputDir "ByteCommander-$Version-win-x64-setup.exe")
