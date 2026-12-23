# Реєстр архітектурного технічного боргу

> Стан на v0.3.0 (`bb3ae2c`), аналіз від 21.11.2026; рядки AV-03, AV-04, AV-07, AV-10, AV-17 оновлено після G2b (09.12.2026). Таблиця «Метрики baseline» — знімок v0.3.0, не поточні значення. Пріоритети: **P0** — блокує roadmap або ризик втрати даних;
> **P1** — виправити до відповідної фази; **P2** — попутно. Автоматично відстежувані пункти мають рядки в
> `build/architecture-baseline.txt`. Закриваючи пункт, приберіть його рядки з baseline і позначте тут.

## Метрики baseline

| Показник | v0.3.0 | Ціль |
|---|---|---|
| Файли C# / рядки | 30 / 7 589; медіана 158; 24 з 30 ≤ 400 | — |
| Файли > 400 рядків | FilePanel 1 067 · MainWindow 925 · RowSources 602 · ViewerWindow 575 · FileOperation 562 · TextCompareWindow 424 (після G2b: FilePanel 882 · MainWindow 703 · RowSources 602 · FileOperation 562 · ViewerWindow 508 · TextCompareWindow 350, див. стелі AR-10) | не ростуть; ≤ 400 |
| Сильно зв'язані компоненти (файли) | 2 (8 + 2 файли) | 0 після G1 |
| Звернення до System.IO з UI-класів | 93 | 0 після G5 |
| Статичний mutable-стан | ~~`FilePanel.ShowHidden`~~ (прибрано в G2a: `PanelOptions`), `FilePanel.dragSource`, `ThemeManager.Current/IsDark/Changed`, `ShellIcons.Cache` | лише `ThemeManager` як фасад WPF |
| Порожні `catch {}` / усі `catch` | 9 / 88 | порожні лише з поясненням |
| `async void` / ад-хок `Task.Run` | 11 / 12 | `async void` лише в обробниках подій |
| `OrdinalIgnoreCase` для імен | 42 | `NameComparer` провайдера |
| `Process.Start` зі склеюванням аргументів | 7 | один `IShellLauncher` з `ArgumentList` |
| Попередження аналізаторів, покриття | невідомо | baseline з першого прогону CI |

## Порушення

| ID | Порушення | Пріоритет | Доказ | Крок |
|---|---|---|---|---|
| AV-01 | Тривалі файлові операції в UI-потоці. Частково (G4): усі каталоги панелі (локальні, UNC, підключені мережеві диски, сервери, архіви) читаються у фоні зі скасуванням (Esc); локальний диск UI чекає не довше 50 мс (`Services/BriefWait`), меню дисків і закладок та вільне місце не чекають диск, `CalcSize` скасовується (`Controls/FolderSizes`). Лишилось: власні іконки локальних `.exe`/`.lnk` і диска, запуск спостерігача каталогу, перевірка архіву в шляху перед командами (`FileCommands.Guard`), розбір командного рядка (`UserInput`) | P0 | `Services/ShellIcons.cs`, `Services/DirectoryWatcher.cs`, `FileCommands.Archives.cs`, `Services/UserInput.cs` | G4–G5 |
| AV-02 | ~~`Util` — універсальний клас із 6 підсистем~~ — закрито: `Util.cs` видалено; код розділено на `SizeFormat`, `NameMask` (`Core/Common`), `ExactPath` (`Platform/Windows`), `SharedFile`, `AtomicWrite` (`Services`), `UiKit` (`Themes`), `ShellLauncher` (`Dialogs`) | P1 | `Core/Common/`, `Platform/Windows/ExactPath.cs`, `Services/SharedFile.cs`, `Services/AtomicWrite.cs` | G1 (P1, P4–P7) |
| AV-03 | `MainWindow` — God class (команди, операції, конфлікти, буфер, командний рядок, закладки, теми, порівняння). Частково (G2a): реєстр команд винесено в `Core/Commands` і `Commands.cs`; Rename/MkDir/NewFile/Recycle викликають `FileOperation`. Частково (G2b): винесено буфер обміну (`Services/FileClipboard`), діалог конфлікту (`Dialogs/ConflictPrompt`, `Services/FileSummary`), командний рядок (`Core/Commands/CommandLine`, `Services/UserInput`, `Platform/Windows/ShellProcesses`), вибір пари порівняння (`Core/Compare/ComparePairResolver`), закладки (`Core/Navigation/BookmarkList`, `Dialogs/BookmarksMenu`), імена архівів (`Core/Operations/ArchiveNaming`), палітру (`Dialogs/PaletteEntries`), розміщення вікна (`Services/WindowPlacement`), політику перетягування (`Services/DropPolicy`), F-панель через реєстр. Лишається: оркестрація операцій у вікні, теми, решта обробників; запис AR-04 для `MainWindow` знято з baseline. G4-3: файлові команди (NewFile, MakeDir, Rename, CopyMove, Delete, Transfer/RunOperation з конфліктами й тостами, Pack, Unpack, буфер обміну, ResolveInputPath) винесено в `FileCommands` (не залежить від `MainWindow`; вікно-власник, панелі та побічні дії — через конструктор). Лишається: View/Edit, командний рядок, теми, закладки, порівняння, палітра. G4-5: `SwitchPanel` виражено через `InPanel`, додано залежність `FeatureFlags`. Ціль −30% **досягнуто** (−45%) | P1 | 506 рядків (було 925; після G2b — 703; після G4-3 — 509; стеля AR-10 у baseline 506; `FileCommands` 214 рядків), `FileCommands.cs`, `Commands.cs`, `Core/Commands/` | G2b виконано частково → G4 |
| AV-04 | `FilePanel` — God class (UI + диск + watcher + вкладки + історія + сортування + фільтр + drag&drop). Частково (G2a): сортування, фільтр, позначення, статус, швидкий пошук — `PanelView<T>`; історія вкладки — `NavigationHistory`; `ShowHidden` — `PanelOptions`. Частково (G2b): завантаження каталогу — `Services/DirectoryListing` + `LocalPaths`, watcher — `Services/DirectoryWatcher`, диски — `Services/Drives`, політика drag&drop — `Services/DropPolicy`, шляхи/сегменти — `ExactPath.ParentOf/Segments/DirectoryName`, перенос позначень — `FileItem.CarryOver`; статичне `dragSource` прибрано (AR-11 `FilePanel#dragSource` видалено); AR-04 для `FilePanel` знято з baseline. Усе це тимчасові адаптери до `Vfs.Local` (G5), а не цільова модель. G4-1: смугу вкладок (`Controls/TabStrip`) і рядок фільтра (`Controls/FilterBar`) винесено в окремі контроли. G4-2: смугу шляху (`Controls/PathBar`) винесено в окремий контрол. G4-5: навігацію (перехід, оновлення, назад/вперед, відкриття вкладки, фолбеки) винесено в `Controls/PanelNavigation`; панель лише показує результат (`IPanelNavigationHost`). Каталоги читаються у фоні; другий шлях через `PanelModel` і прапорець `Features.AsyncNavigation` прибрано (ADR-0016). Ціль −30% за розміром файлу **досягнуто** (−36%), але частина логіки лише перенесена в `PanelNavigation` | P0 | 681 рядок (було 1 067; після G4-1 — 845, після G4-2 — 722; стеля AR-10 у baseline 681; `PathBar` 156, `PanelNavigation` близько 570 у двох файлах), `Core/Navigation/PanelView.cs`, `Core/Navigation/NavigationHistory.cs`, `Services/DirectoryListing.cs` | G2b виконано частково → G4 |
| AV-05 | ~~Цикли: SCC-1 (MainWindow, FilePanel, Dialogs, SearchWindow, ViewerWindow, обидва вікна порівняння), SCC-2 (Util ↔ NativeMethods)~~ — закрито: `SearchWindow` отримує делегат `goToFile` замість `MainWindow`, `NativeMethods` не залежить від `Util`; правило AR-08 стежить за відсутністю циклів між типами | P1 | `Dialogs/SearchWindow.cs`, `tests/ByteCommander.ArchitectureTests/CycleRules.cs` | G1 (P2, P6, T1) |
| AV-06 | ~~Сервіс залежить від UI: `OperationRunner` → `ProgressWindow`, `Dialogs.Error`~~ — закрито: `OperationRunner` працює через `IOperationPresenter` (реалізація `Dialogs/ProgressPresenter.cs`) | P1 | `Services/IOperationPresenter.cs` | G1 (P3) |
| AV-07 | Глобальний mutable-стан: ~~`ShowHidden`~~ (закрито в G2a: `PanelOptions` на вікно, `Core/Navigation/PanelOptions.cs`, `MainWindow.xaml.cs:22`; запис AR-11 `FilePanel#ShowHidden` видалено з baseline), ~~`dragSource`~~ (закрито в G2b: статичне поле прибрано, запис AR-11 `FilePanel#dragSource` видалено з baseline), статична подія `ThemeManager.Changed`, `ShellIcons.Cache` без синхронізації — лишаються | P1 | `Services/ThemeManager.cs:22–26`, `Services/ShellIcons.cs:12` | G3 |
| AV-08 | Немає абстракції ФС: 200 звернень до System.IO у 17 файлах | P0 | ADR-0001 | G5 |
| AV-09 | Платформний код у доменній логіці (`StrCmpLogicalW`, `HardLinkCount`, `IsSameFile`, `ImageSource` у моделі, роздільник `\`) | P1 | `Compare/FolderComparer.cs:107`, `Services/AtomicWrite.cs:41`, `Viewer/RowSources.cs:45`, `Models/FileItem.cs:16` | G3 |
| AV-10 | Бізнес-логіка в code-behind (пошук, збереження документа, планування копіювання з порівняння — причина F-01, валідація імені — причина F-06). Частково закрито (G2a–G2b): `SearchEngine` підключено в `SearchWindow` (`Dialogs/SearchWindow.cs:39`), `CompareCopyPlanner` — у `FolderCompareWindow` (`Compare/FolderCompareWindow.xaml.cs:250`, виправлення F-01 — окремим fix-PR, статус UNKNOWN), логіка документа переглядача — `Services/ViewerDocument` (G2b), сторона текстового порівняння — `Compare/TextCompareSide`, вибір пари — `ComparePairResolver`, командний рядок — `CommandLine`. **Лишається відкритим лише `NameValidator`**: у `Core/Operations/NameValidator.cs` є, але жоден діалог імен його не викликає (CONFIRMED grep) — причина F-06; підключення — окремий fix-PR. Пункт можна закрити після нього | P1 | `Core/Operations/NameValidator.cs:25`, `Dialogs/Prompts.cs` | G2 (fix-PR F-06) |
| AV-11 | Обхід рушія операцій: Rename, MakeDir, NewFile, кошик, вставка з буфера. Частково (G2a): `MainWindow` викликає `FileOperation.Rename/CreateDirectory/CreateEmptyFile/Recycle` (`Services/FileOperation.Items.cs`) замість прямої роботи з диском; це ще не `IOperationService` і не черга, пункт відкритий до G6 | P1 | `MainWindow.xaml.cs:420,438,455,516`, `Services/FileOperation.Items.cs` | G2 → G6 |
| AV-12 | Дублювання: політика конфліктів, запуск процесів, порівняння шляхів, ад-хок `Task.Run` | P2 | grep | G1–G2 |
| AV-13 | Немає composition root і DI | P2 | `App.xaml.cs` | G3 (ADR-0018) |
| AV-14 | Один проєкт: межу UI/логіка не перевіряє компілятор; тести залежать від exe | P1 | `FileManager.csproj` | G3 (ADR-0013) |
| AV-15 | Неоднорідна модель помилок; немає журналу | P1 | `App.xaml.cs:17`, `MainWindow.xaml.cs:530` | G2–G3 (ADR-0016, ADR-0012) |
| AV-16 | Реєстр команд без `Id` і `RequiredCapabilities`, WPF `Key` у моделі. Частково (G2a): `Id` і `CommandRegistry<TKey>` без WPF у `Core/Commands` (WPF `Hotkey` лишився в UI як `TKey`); `RequiredCapabilities` немає — залежить від Vfs (G5). Пункт відкритий | P2 | `Commands.cs`, `Core/Commands/CommandRegistry.cs` | G2 → G5 |
| AV-17 | ~~Редактор без моделі документа~~ — закрито в G2b: `Services/ViewerDocument` (шлях, кодування, `Dirty`/`Lossy`, `LoadedStamp`, `Probe`, `LoadText`, `Pending`, `MarkSaved`); `ViewerWindow` 575 → 508 рядків, запис AR-04 для нього знято з baseline. Прямих unit-тестів `ViewerDocument` у `tests/` не знайдено (UNKNOWN, чи покриває його інший тест). Цільове місце — `Core/Text` після G3 | P2 | `Services/ViewerDocument.cs` | G2b |
| AV-18 | Немає архітектурного врядування (правила, ADR, CI-перевірки) | P0 | — | G0 (цей PR) |

## Знахідки безпеки й надійності з аудиту

Повний опис — в артефакті аудиту від 21.11.2026. Архітектурні причини вказано в колонці «AV».

| ID | Знахідка | Серйозність | AV |
|---|---|---|---|
| F-01 | ~~Копіювання з порівняння каталогів перезаписує новіші файли призначення~~ — закрито (C3b): `CompareCopyPlanner.PlanFiles` бере лише відмінності, новіші — з дозволу; `Compare/CompareCopy` звіряє файл перед заміною | Критична | AV-10 |
| F-02 | ~~`settings.json` пишеться неатомарно, при пошкодженні тихо скидається~~ — закрито: `Services/SettingsFile.cs` (атомарний запис із `.bak`, відкладання пошкодженого файлу, читання поле за полем) | Висока | — |
| F-03 | Видалення назавжди без захищених шляхів і порогу | Висока | AV-11 |
| F-04 | ZIP без лімітів (кількість, розмір, коефіцієнт) | Середня | — |
| F-05 | ZIP: ім'я з `:` стає ADS на NTFS | Середня | AV-10 |
| F-06 | ~~Перейменування з `\` або `..` переносить об'єкт~~ — закрито: `FileOperation.Rename/CreateDirectory/CreateEmptyFile` перевіряють ім'я через `NameValidator` | Середня | AV-10 |
| F-07 | Винятки поглинаються, журналу немає | Висока | AV-15 |
| F-08 | Кошик через `SHFileOperation` (MAX_PATH, без власника вікна) | Середня | AV-09 |
| F-09 | Копіювання втрачає ADS (Mark of the Web) і ACL | Середня | — |
| F-10 | Сторонні shell-розширення в процесі | Низька | — |
| F-11 | Синхронна мережа в UI-потоці | Висока | AV-01 |
| F-12 | Релізи без підпису, actions не закріплені, без SBOM | Середня | — |
| F-13 | Пошук за вмістом може завантажувати хмарні файли-заглушки | Низька | — |
