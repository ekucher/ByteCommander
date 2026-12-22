# Правила залежностей

> Рядок залежить від стовпця. ✓ дозволено · ✗ заборонено · П — лише через порт (інтерфейс Core) · — сам модуль.

| ↓ залежить від → | Common | Vfs | Vfs.Local | Text | Settings | Navigation | Operations | Compare | Search | ButtonBars | Platform.Win | Themes | FeatureUI | Panels | Shell |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| **Common** | — | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| **Vfs** | ✓ | — | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| **Vfs.Local** | ✓ | ✓ | — | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | П | ✗ | ✗ | ✗ | ✗ |
| **Text** | ✓ | ✗ | ✗ | — | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| **Settings** | ✓ | ✗ | ✗ | ✗ | — | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| **Navigation** | ✓ | ✓ | ✗ | ✗ | ✗ | — | ✗ | ✗ | ✗ | ✗ | П | ✗ | ✗ | ✗ | ✗ |
| **Operations** | ✓ | ✓ | ✗ | ✓ | ✗ | ✗ | — | ✗ | ✗ | ✗ | П | ✗ | ✗ | ✗ | ✗ |
| **Compare** | ✓ | ✓ | ✗ | ✓ | ✗ | ✗ | ✓ | — | ✗ | ✗ | П | ✗ | ✗ | ✗ | ✗ |
| **Search** | ✓ | ✓ | ✗ | ✓ | ✗ | ✗ | ✗ | ✗ | — | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ |
| **ButtonBars** | ✓ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | — | ✗ | ✗ | ✗ | ✗ | ✗ |
| **Platform.Win** | ✓ | ✓ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | — | ✗ | ✗ | ✗ | ✗ |
| **Themes** | ✓ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✗ | ✓ | — | ✗ | ✗ | ✗ |
| **FeatureUI** | ✓ | ✓ | ✗ | ✓ | ✗ | ✗ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | — | ✗ | ✗ |
| **Panels** | ✓ | ✓ | ✗ | ✗ | ✗ | ✓ | ✓ | ✗ | ✗ | ✓ | ✓ | ✓ | ✗ | — | ✗ |
| **Shell** | ✓ | ✓ | ✗ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | ✓ | — |

Composition root (`CompositionRoot`, `App.xaml.cs`) може посилатися на будь-який модуль, зокрема `Platform.Win`; `Vfs.Local` — лише з `CompositionRoot` (AR-15).

## Модулі ↔ простори імен

| Модуль | Простір імен / шлях |
|---|---|
| Common | `ByteCommander.Core.Common` |
| Vfs | `ByteCommander.Core.Vfs` |
| Vfs.Local | `ByteCommander.Core.Vfs.Local` |
| Text | `ByteCommander.Core.Text` |
| Settings | `ByteCommander.Core.Settings` |
| Navigation | `ByteCommander.Core.Navigation` |
| Operations | `ByteCommander.Core.Operations` |
| Compare | `ByteCommander.Core.Compare` |
| Search | `ByteCommander.Core.Search` |
| ButtonBars | `ByteCommander.Core.ButtonBars` |
| Commands (допоміжний підпростір, ADR-0013, доповнення G2) | `ByteCommander.Core.Commands` |
| Platform.Win | `ByteCommander.Platform.Windows` (папка `Platform/Windows` у застосунку) |
| Themes | `ByteCommander.Themes` |
| FeatureUI | `ByteCommander.Viewer`, `ByteCommander.Compare` (вікна), `ByteCommander.Dialogs`, `ByteCommander.Search` |
| Panels | `ByteCommander.Controls` |
| Shell | `ByteCommander` (`MainWindow`, `Commands`, `App`) |
| (перехідний) | `ByteCommander.Services` — не модуль матриці; тимчасовий простір імен, що розформовується. CONFIRMED: містить `SharedFile` і `AtomicWrite` (файлові функції з `Util`; цільове місце — `Vfs.Local`, крок G5), а також наявні `NativeMethods`, `OperationRunner`, `ThemeManager`, `ShellIcons` та ін. (розподіл за модулями — G3/G5, INFERRED із `modules.md`). Правило `Services_do_not_depend_on_windows` у `DependencyRules.cs` діє. Рядка в матриці немає: PROPOSED — не додавати, доки код не розподілено |

Підпростір `ByteCommander.Core.Commands` (`CommandRegistry<TKey>`, `Command<TKey>`) не є окремим модулем матриці: він залежить
лише від `Core.Common` і BCL, не посилається на `System.Windows*` і на `ByteCommander.*` поза `Core` (AR-13). Жест клавіші
(`Hotkey`) лишається в Shell і підставляється як `TKey`. Самі правила й матриця цим не змінюються.

## Загальні заборони

- Цикли між будь-якими модулями — заборонено (перевіряється зрізами за простором імен).
- `*.Internal.*` іншого модуля — заборонено.
- Core → `System.Windows*`, `Microsoft.Win32*`, P/Invoke, COM, `System.Diagnostics.Process` — заборонено.
- `ByteCommander.Core.*` → будь-який простір імен `ByteCommander.*` поза `Core` (Services, Platform, Models, Compare, Dialogs…) —
  заборонено (AR-13, baseline порожній). Платформні можливості Core отримує через делегати й порти, які передає застосунок;
  це умова перенесення Core в окремий проєкт (G3). Проєкт `src/ByteCommander.Core` виділено (G3-1): `ProjectReference`
  застосунок → Core, зворотної залежності немає; ArchUnit завантажує `ByteCommander.Core.dll` у `Arch`, тож AR-01/02/03/13 діють проти нього.
- Решта `ByteCommander.Core.*` → `Core.Vfs.Local` — заборонено (AR-14, baseline порожній): джерело файлів модулі отримують як `IFileReader` або `FileSource`.
- Застосунок → `Core.Vfs.Local` — лише `CompositionRoot` і `Services.FileSources` (AR-15, baseline порожній); вікна отримують готовий `FileSource`.
- Presentation (Shell, Panels, FeatureUI, Themes) → `System.IO.File`, `Directory`, `FileInfo`, `DirectoryInfo`,
  `DriveInfo`, `FileStream`, `FileSystemWatcher` — заборонено (baseline для наявного коду).

## Як змінити матрицю

Лише через ADR з обґрунтуванням, альтернативами й планом міграції; PR змінює цей файл і правила
в `tests/ByteCommander.ArchitectureTests` одночасно.
