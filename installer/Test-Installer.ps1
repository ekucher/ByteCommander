<#
.SYNOPSIS
  Перевіряє готовий інсталятор: встановлення, запуск, оновлення поверх і видалення.
  Ставить програму для поточного користувача в тимчасову теку й прибирає за собою.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Version
)
$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path $Setup).ProviderPath
$id = '{8E0B6C5D-3C0B-4C39-9B6E-5B7C1E6A42D1}_is1'
$key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$id"
$shortcuts = @('Programs', 'DesktopDirectory') | ForEach-Object { Join-Path ([Environment]::GetFolderPath($_)) 'Byte Commander.lnk' }
$work = Join-Path ([IO.Path]::GetTempPath()) "bc-setup-$([guid]::NewGuid().ToString('N'))"
$app = Join-Path $work 'app'
$exe = Join-Path $app 'ByteCommander.exe'
$bars = Join-Path $app 'buttonbars.json'

function Assert-That([bool]$Condition, [string]$Text) {
    if (-not $Condition) { throw "НЕ ВИКОНАНО: $Text" }
    Write-Host "  гаразд: $Text"
}
function Start-Installer([string]$File, [string]$Arguments) {
    $process = Start-Process $File "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART $Arguments" -PassThru
    if (-not $process.WaitForExit(180000)) { $process.Kill(); throw "$File не завершився за 3 хвилини" }
    $process.ExitCode
}
# Без /NOCLOSEAPPLICATIONS тихий інсталятор сам закриває процеси, що тримають його файли. На машинах GitHub після цього
# зависав увесь job: 5 із 20 прогонів проти 0 із 20 з ключем. Закривати тут нічого: програму вже зупинено.
function Install { Start-Installer $Setup "/NOCLOSEAPPLICATIONS /CURRENTUSER /TASKS=desktopicon /DIR=`"$app`" /LOG=`"$work\setup.log`"" }
# Файл, який саме видаляється, Windows ще мить показує, але доступу до нього не дає: він ще є.
function Test-Present([string]$Path) { try { Test-Path $Path -ErrorAction Stop } catch [UnauthorizedAccessException] { $true } }
function Uninstall { Start-Installer (Join-Path $app 'unins000.exe') '' }

# Справжнє встановлення користувача тест зачепити не повинен.
if ((Test-Path $key) -or ($shortcuts | Where-Object { Test-Path $_ })) { throw 'Byte Commander уже встановлено для цього користувача — перевірку не розпочато' }

New-Item -ItemType Directory $work | Out-Null
$running = $null
try {
    Write-Host 'Встановлення'
    Assert-That ((Install) -eq 0) 'інсталятор завершився успішно'
    Assert-That ((Get-Item $exe).VersionInfo.ProductVersion.Split('+')[0] -eq $Version) "встановлено версію $Version"
    Assert-That (Test-Path (Join-Path $app 'LICENSE')) 'ліцензія на місці'
    Assert-That (@($shortcuts | Where-Object { Test-Path $_ }).Count -eq 2) 'ярлики в меню «Пуск» і на робочому столі'
    Assert-That ((Get-ItemProperty $key).DisplayVersion -eq $Version) 'програма є в переліку встановлених'

    Write-Host 'Запуск (лише переглядач: налаштування користувача не змінюються)'
    $running = Start-Process $exe "--view `"$app\LICENSE`"" -PassThru
    for ($i = 0; $i -lt 120 -and -not $running.HasExited -and $running.MainWindowHandle -eq 0; $i++) { Start-Sleep -Milliseconds 500; $running.Refresh() }
    Assert-That (-not $running.HasExited -and $running.MainWindowHandle -ne 0) 'вікно програми відкрилося'
    Assert-That ((Uninstall) -ne 0 -and (Test-Path $exe) -and (Test-Path $key)) 'запущена програма не видаляється наполовину'
    $running.CloseMainWindow() | Out-Null
    Assert-That ($running.WaitForExit(20000)) 'програма закрилася'

    Write-Host 'Оновлення поверх'
    Set-Content $bars '{}'
    Assert-That ((Install) -eq 0) 'повторне встановлення успішне'
    Assert-That (Test-Path $bars) 'панелі кнопок збережено'

    Write-Host 'Видалення'
    Assert-That ((Uninstall) -eq 0) 'видалення успішне'
    for ($i = 0; $i -lt 40 -and ((Test-Present (Join-Path $app 'unins000.exe')) -or (Test-Present $exe)); $i++) { Start-Sleep -Milliseconds 250 }
    Assert-That (-not (Test-Path $exe) -and -not (Test-Path $key)) 'програму прибрано'
    Assert-That (-not ($shortcuts | Where-Object { Test-Path $_ })) 'ярлики прибрано'
    Assert-That (Test-Path $bars) 'налаштування користувача лишилися'
}
finally {
    if ($running -and -not $running.HasExited) { $running.Kill(); $running.WaitForExit() }
    if (Test-Path (Join-Path $app 'unins000.exe')) { Uninstall | Out-Null; Start-Sleep 2 }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
Write-Host 'Інсталятор перевірено.'
