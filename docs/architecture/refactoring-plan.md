# План рефакторингу без переписування

> Strangler, а не переписування: кожен крок — кілька PR по 100–400 змінених рядків; рефакторинг і зміна поведінки —
> окремі PR; наявні тести (102 на початок рефакторингу, 452 після G1, 620 в `ByteCommander.Tests` і 12 в `ByteCommander.ArchitectureTests` після G2a; 836 і 12 після G2b) не видаляються; після кожного PR застосунок працює як раніше.
> Оцінки — робочі дні одного розробника, достовірність середня.

```mermaid
flowchart LR
  G0[G0 Врядування + CI report] --> G1[G1 Розрив циклів]
  H[Hotfix v0.3.1 F-01..F-06] -.-> G2
  G1 --> G2[G2 Логіка з UI]
  G2 --> G3[G3 Проєкт Core + DI]
  G3 --> G4[G4 Async-навігація]
  G4 --> G5[G5 Provider API + Local]
  G5 --> G6[G6 Черга операцій]
```

| Крок | Зміст | Критерії приймання | Відкат | Оцінка / версія |
|---|---|---|---|---|
| **G0** Врядування | AGENTS.md, `docs/architecture`, ADR-0001…0020, architecture tests + baseline, workflow у неблокуючому режимі, шаблон PR, Dependabot | Код застосунку не змінено; CI зелений; workflow `Architecture Gates` публікує звіт і `architecture-baseline.actual.txt`; власник погодив AGENTS.md | revert PR | 2–3 д, паралельно з v0.3.1 |
| **G0b** Посилення | Звірити baseline з `actual`; увімкнути `build/proposed/` (Directory.Build.props, global.json, .editorconfig) окремим PR; записати `analyzers-baseline.json`; зробити gates required (K-9) | Baseline збігається з першим прогоном; збірка без нових помилок; required checks увімкнено власником | revert PR | 1 д |
| **G1** Розрив циклів | Розділити `Util`; `OperationRunner` → виконавець + `IOperationPresenter`; `SearchWindow` з делегатом замість `MainWindow`; `NativeMethods` без `Util`; винести `Dialogs`, `ProgressWindow`, `Util` з кореневого простору імен | 0 SCC на рівні файлів; AR-05, AR-06, AR-08 з порожнім baseline; усі наявні тести зелені; ручний чекліст (копіювання, пошук → перейти до файла, помилка операції) | revert кожного PR | 3–5 д, v0.4 |
| **G2** Логіка з UI | У папку `Core/` того ж проєкту: `SearchEngine`, `CompareCopyPlanner` (з F-01), `NameValidator` (з F-05/F-06), `ViewerDocument`, `PanelModel` (`ShowHidden` → модель), Rename/MkDir/NewFile/Recycle через `OperationService`, `CommandRegistry` з `Id` | Нові класи без `System.Windows`; unit-тести для кожного; стелі AR-10 для `FilePanel` і `MainWindow` нижчі щонайменше на 30%; AR-11 без `ShowHidden`; поведінка не змінилась | revert PR | 6–9 д, v0.4 |
| **G2a** (хвилі 0/A/B) — виконано | Є в `Core/`: `Commands` (`CommandRegistry<TKey>`), `Navigation` (`PanelView<T>`, `PanelOptions`, `NavigationHistory`), `Operations` (`NameValidator`), `Compare` (`CompareCopyPlanner`), `Search` (`SearchEngine`, проміжний синхронний API); `FileOperation.Rename/CreateDirectory/CreateEmptyFile/Recycle`; `ShowHidden` → `PanelOptions` (AR-11 без `ShowHidden`). Не підключено до UI: `SearchEngine`, `CompareCopyPlanner`, `NameValidator` | 620 тестів у `ByteCommander.Tests`, 12 в `ArchitectureTests`, зелені локально (Windows) | revert PR | — |
| **G2b** (хвиля C) — виконано, ціль −30% не досягнуто | Core: `Commands/CommandLine` (`CommandLineParser`, `CommandHistory`), `Compare/ComparePairResolver`, `Navigation/BookmarkList`, `Operations/ArchiveNaming`. `Services`: `ViewerDocument`, `ImageFiles`, `FileClipboard`, `FileSummary`, `UserInput`, `DirectoryListing`, `LocalPaths`, `DirectoryWatcher`, `Drives`, `DropPolicy`, `WindowPlacement` (тимчасові адаптери до `Vfs.Local`, G5). `Platform/Windows`: `ShellProcesses`, `ExactPath.ParentOf/Segments/DirectoryName`. `Dialogs`: `ConflictPrompt`, `BookmarksMenu`, `PaletteEntries`. `Compare/TextCompareSide`, `UiKit.FindAncestor/MakeFKeyButton`, `AppCommandTable.FKeyBar`, `FileItem.CarryOver`. `SearchEngine` і `CompareCopyPlanner` підключено до `SearchWindow`/`FolderCompareWindow`. Також виправлено гонку вибору літери `subst` у `tests/…/TestWorkspace.cs` | Розміри (рядки): `MainWindow` 925 → 703 (≈−24%), `FilePanel` 1 067 → 882 (≈−17%), `ViewerWindow` 575 → 508, `TextCompareWindow` 424 → 350; стелі AR-10 у baseline знижено до 703/882/508, запис `TextCompareWindow` видалено; з baseline видалено AR-04 (`MainWindow`, `FilePanel`, `ViewerWindow`, `TextCompareWindow`+Side), AR-11 `FilePanel#dragSource`, AR-12 `MainWindow 2`. 836 тестів у `ByteCommander.Tests`, 12 в `ArchitectureTests` — зелені локально (Windows, `dotnet test` зі збіркою); CI — UNKNOWN. **Ціль −30% не досягнута**: власник вирішив не форсувати без виносу UI-контролів (`PathBar`, `TabStrip`, `FilterBar`, `FileCommands`) — це лишається на G4 разом з `PanelModel` | revert PR | — |
| **G2** загалом — що лишилось | `NameValidator` не підключено до діалогів імен (F-06) і F-01 — окремі fix-PR (статус UNKNOWN); `PanelModel` і винесення контролів панелі — G4; Rename/MkDir/NewFile/Recycle через `OperationService` — G6 | AV-10 закривається після підключення `NameValidator`; AV-03/AV-04 — після G4 | — | — |
| **G3** Проєкт Core (**G3-1 виконано:** `src/ByteCommander.Core` і `tests/ByteCommander.Core.Tests` виділено, `Core/` перенесено; **composition root (M.E.DI) і PublicApi/BannedApi-аналізатори виконано;** лишилось: порти платформи (G5, разом з `IFileProvider`), `architecture-tests` як blocking, вимірювання self-contained пакета) | `src/ByteCommander.Core` (net10.0) і перенос `Core/`; порти платформи з адаптерами; `Core.Tests`; composition root (M.E.DI); PublicApi- і BannedApiAnalyzers | Core збирається й тестується на ubuntu-latest; AR-02/03/07 blocking; `InternalsVisibleTo` лише для тестів; self-contained пакет не більший на > 5% | revert | 3–5 д, v0.4 |
| **G4** Async-навігація | Навігація у фоні зі скасуванням (`Controls/PanelNavigation`; `PanelModel` і прапорець прибрано, ADR-0016); `FilePanel` лише відображає; асинхронні меню дисків і закладок; `CalcSize` зі скасуванням | UI не блокується > 100 мс на недоступній шарі; фокус і вибір збережено | revert PR | 4–6 д, v0.4 |
| **G5** Provider API (уточнений план: `g5-plan.md`) | ADR-0001 + ADR-0017: `VfsPath`, `IFileProvider`, InMemory, Local, contract-набір; міграція Navigation → Operations → Search → Compare | Contract-набір зелений для InMemory і Local; AR-04 з порожнім baseline і blocking; 0 `OrdinalIgnoreCase` у Core | прапорець; старий шлях до v0.6 | 10–16 д, v0.5 |
| **G6** Черга операцій | ADR-0002 за roadmap | Критерії фази 2 roadmap | за roadmap | v0.5–v0.6 |

Hotfix v0.3.1 не чекає на G1–G2: його виправлення одразу пишуться як чисті класи (`CompareCopyPlanner`,
`NameValidator`, `DeletePolicy`), і G2 лише переносить їх у `Core/`.
