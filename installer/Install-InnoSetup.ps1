<#
.SYNOPSIS
  Встановлює на CI саме ту версію Inno Setup, якою збирається інсталятор. Завантажене звіряється з контрольною сумою.
#>
$ErrorActionPreference = 'Stop'
$version = '6.7.3'
$sha256 = '9c73c3bae7ed48d44112a0f48e66742c00090bdb5bef71d9d3c056c66e97b732'

$url = "https://github.com/jrsoftware/issrc/releases/download/is-$($version.Replace('.', '_'))/innosetup-$version.exe"
$file = Join-Path ([IO.Path]::GetTempPath()) "innosetup-$version.exe"
curl.exe --fail --silent --show-error --location --retry 3 --connect-timeout 20 --max-time 120 --output $file $url
if ($LASTEXITCODE -ne 0) { throw "Завантаження Inno Setup: код $LASTEXITCODE" }
$actual = (Get-FileHash $file -Algorithm SHA256).Hash
if ($actual -ne $sha256) { throw "Контрольна сума Inno Setup не збігається: $actual" }
# Не -Wait: він чекав би й на всі дочірні процеси, без обмеження часу.
$setup = Start-Process $file '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ALLUSERS' -PassThru
if (-not $setup.WaitForExit(180000)) { $setup.Kill(); throw 'Inno Setup не встановився за 3 хвилини' }
if ($setup.ExitCode -ne 0) { throw "Встановлення Inno Setup: код $($setup.ExitCode)" }
