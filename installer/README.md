# Інсталятор

`ByteCommander-<версія>-win-x64-setup.exe` ставить програму разом з усім потрібним: .NET 10, WPF і системні бібліотеки вже всередині `ByteCommander.exe`. Інтернет і окреме встановлення .NET не потрібні.

| Файл | Що робить |
|---|---|
| `ByteCommander.iss` | Проєкт інсталятора для Inno Setup 6.7+ |
| `Build-Installer.ps1` | Публікує застосунок і збирає інсталятор у `dist\` |
| `Test-Installer.ps1` | Перевіряє готовий інсталятор: встановлення, запуск, оновлення поверх, видалення |
| `Install-InnoSetup.ps1` | Ставить на CI закріплену версію Inno Setup, звіряючи контрольну суму |
| `images\` | Картинки майстра, зроблені з `app.ico` |

## Зібрати й перевірити

```powershell
winget install JRSoftware.InnoSetup      # один раз
.\installer\Build-Installer.ps1          # версія — з FileManager.csproj
.\installer\Test-Installer.ps1 -Setup .\dist\ByteCommander-<версія>-win-x64-setup.exe -Version <версія>
```

`Test-Installer.ps1` ставить програму в тимчасову теку й прибирає за собою. Якщо Byte Commander уже встановлено для цього користувача, перевірка не почнеться.

## Поведінка

- Типово ставить для поточного користувача в `%LOCALAPPDATA%\Programs\Byte Commander`, без прав адміністратора. «Для всіх користувачів» (`Program Files`) можна вибрати на початку.
- Нова версія ставиться поверх старої. Запущену програму інсталятор пропонує закрити.
- Видалення — через «Програми» у Windows. Налаштування лишаються: `%APPDATA%\ByteCommander` і `buttonbars.json` у теці програми.
- Тихе встановлення: `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`, разом із `/CURRENTUSER` або `/ALLUSERS`; ярлик на робочому столі — `/TASKS=desktopicon`.
- Потрібна Windows 10 (1607) або новіша, x64; на Windows 11 ARM працює через емуляцію.

`AppId` у `ByteCommander.iss` не змінювати: за ним інсталятор знаходить попередню версію.
Файл не підписано, тому SmartScreen може попередити про нього.
