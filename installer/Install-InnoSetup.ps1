<#
.SYNOPSIS
  Встановлює на CI саме ту версію Inno Setup, якою збирається інсталятор. Завантажене звіряється з контрольною сумою.
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = '6.7.3'
$sha256 = '9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732'

$url = "https://github.com/jrsoftware/issrc/releases/download/is-$($version.Replace('.', '_'))/innosetup-$version.exe"
$file = Join-Path ([IO.Path]::GetTempPath()) "innosetup-$version.exe"
Invoke-WebRequest $url -OutFile $file -UseBasicParsing
$actual = (Get-FileHash $file -Algorithm SHA256).Hash
if ($actual -ne $sha256) { throw "Контрольна сума Inno Setup не збігається: $actual" }
$setup = Start-Process $file '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS' -Wait -PassThru
if ($setup.ExitCode -ne 0) { throw "Встановлення Inno Setup: код $($setup.ExitCode)" }
