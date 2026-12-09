# ADR-0013. Modular Monolith і межі модулів

- Статус: Proposed
- Дата: 2026-11-21
- Зачіпає модулі: усі   Змінює ADR: уточнює «Логічні рівні» цільової архітектури (частина 2)

## Контекст
Зараз весь код — один WPF-проєкт `FileManager.csproj` (≈7 600 рядків C#, 30 файлів). Межі між «Services»,
«Dialogs», «Controls» існують лише як папки: граф залежностей файлів має сильно зв'язаний компонент із 8 файлів
(`MainWindow`, `FilePanel`, `Dialogs`, `OperationRunner`, `SearchWindow`, `ViewerWindow`, обидва вікна порівняння),
сервіс `OperationRunner` залежить від `ProgressWindow`, `SearchWindow` — від конкретного `MainWindow`.
Компілятор не може перевірити жодної межі. Тести посилаються на exe застосунку через `InternalsVisibleTo`.

## Розглянуті альтернативи
| Варіант | Плюси | Мінуси |
|---|---|---|
| A. Лишити один проєкт, межі — лише папки | нуль витрат | межі не перевіряються, борг росте |
| B. Проєкт на кожен модуль (≈10 збірок) | компілятор перевіряє все | надмірно для 7 600 рядків; повільніша збірка; багато `public` |
| C. Дві збірки (Core net10.0 + WPF-застосунок), модулі — простори імен у Core, межі перевіряються architecture tests | компілятор гарантує головну межу UI/логіка; решту — тести; мало церемоній | правила між модулями Core тримаються тестами, а не компілятором |
| D. Мікросервіси / окремі процеси | — | не відповідає desktop-застосунку |

## Рішення
C. `ByteCommander.Core` (net10.0, без WPF) і `ByteCommander` (WPF). Модуль Core = простір імен
`ByteCommander.Core.<Модуль>` з публічним API і `Internal`-підпростором. Новий проєкт створюється лише за ADR,
коли межу треба гарантувати компілятором або з'являється другий споживач (CLI, Plugin SDK, `Platform.Windows`
для CLI).

## Наслідки
- `dependency-rules.md` і `modules.md` стають нормативними; architecture tests (ADR-14) — блокуючими після G3.
- Тести діляться: `Core.Tests` (net10.0) і `Tests` (застосунок).
- Узгоджено з частиною 2: «лише дві нові збірки на першому етапі».

## Ризики
| Ризик | Імовірність | Вплив | Пом'якшення |
|---|---|---|---|
| Великий PR переносу файлів | середня | середній | перенос після G1–G2 (цикли вже розірвано), окремий PR без змін логіки |
| Розростання `public` у Core | середня | низький | `internal` за замовчуванням, PublicApiAnalyzers (ADR-19) |

## План міграції
G1 (розрив циклів у межах одного проєкту) → G2 (виділення логіки в папку `Core/` того ж проєкту) →
G3 (створення проєкту Core і перенос папки). Кожен крок — окремий PR, поведінка не змінюється, 102 наявні тести зелені.

## Перевірка
Architecture tests: Core не посилається на WPF/Win32; немає циклів між модулями; Core збирається на ubuntu-latest.

## Доповнення (G2), 2026-12-09

**Контекст.** Текст ADR відносив реєстр команд до Shell (`modules.md`, «Presentation»: «Shell (`MainWindow`, реєстр команд)»).
На кроці G2a реєстр винесено з `Commands.cs`/`MainWindow` так, щоб його можна було перевіряти unit-тестами без WPF
(`Core/Commands/CommandRegistry.cs`).

**Рішення.** Новий підпростір імен `ByteCommander.Core.Commands`:
- `Command<TKey>`: `Id` (стабільний, напр. `file.copy`), `Title`, `Glyph` (піктограма), `Run`, `PanelKeys` (підпис клавіш, які обробляє сама панель),
  `Keys` (незмінний знімок комбінацій); конструктор `internal`, тож команду створює лише реєстр;
- `CommandRegistry<TKey>`: `Add` (унікальність `Id` і клавіш), `All`, `Get(id)`, `TryGetByKey(key, out command)`.

Тип клавіші узагальнений (`TKey : notnull`), бо Core не знає про WPF. WPF-специфіка лишається в UI: `Hotkey` (модифікатори + `Key`),
текст жесту, таблиця команд з Id і клавішами (`Commands.cs`: `CommandRegistry<Hotkey>`) та дії, які надає `MainWindow`.

**Обґрунтування.** Правила унікальності й пошуку за клавішею — чиста логіка без платформи (розділ 3, п. 2 і 7 AGENTS.md);
це дає тести без WPF (`CommandRegistryTests`, `AppCommandTableTests`) і стабільний `Id` для палітри, меню й майбутніх налаштувань клавіш.

**Що змінюється відносно тексту ADR.**
- Реєстр команд більше не частина Shell: він у Core (`Core.Commands`), у Shell лишається лише таблиця команд застосунку й обробка клавіш.
- Нова збірка не створюється (`Core/` у тому ж проєкті, як у плані міграції G2); новий модуль у матриці залежностей не додається,
  `Core.Commands` залежить лише від BCL (див. `dependency-rules.md`).

**Наслідки.** `RequiredCapabilities` у `Command<TKey>` немає (залежить від `ProviderCapability` з G5) — додається з контрактом Vfs.
Дії команд підставляються за стабільним `Id` (`AppCommands.Build(actions)` вимагає рівно ті `Id`, що є в таблиці).

**Ризики й відкат.** Ризик — дублікати `Id` чи клавіш у таблиці команд; їх ловить `CommandRegistry.Add` (виняток при старті) і `AppCommandTableTests`.
Відкат — revert PR (поведінка не змінюється, наявні гарячі клавіші збережено).

**Перевірка.** `tests/ByteCommander.Tests/Core/CommandRegistryTests.cs`, `tests/ByteCommander.Tests/AppCommandTableTests.cs`; AR-13 (Core не посилається на `ByteCommander.*` поза `Core`).

### Доповнення (G2b): командний рядок у `Core.Commands`

**Рішення власника.** Розбір командного рядка (`cd <шлях>`, перехід на диск `X:`, решта — запуск оболонкою) і історія введених команд
належать до `Core.Commands`, а не до `MainWindow`. `Core/Commands/CommandLine.cs` (CONFIRMED): `CommandLineParser.Parse(line) → CommandLineIntent`
(`Drive`, `ChangeDir`, `Other`), `CommandLineParser.AppendName`, `CommandHistory` (`Add`, `Older`, `Newer`, `Trim`). Виконання (`Process.Start`)
лишається в `Platform/Windows/ShellProcesses.cs`, діалоги введення — в `Services/UserInput.cs`; Core залежить лише від BCL.

**Що ще винесено на цьому кроці (див. `modules.md`).** `Core/Compare/ComparePairResolver.cs`, `Core/Navigation/BookmarkList.cs`,
`Core/Operations/ArchiveNaming.cs`. Нові модулі й збірки не додано, матрицю залежностей не змінено.

**Наслідки.** Тип `Command<TKey>`/реєстр не змінено. `NameValidator` досі не підключений до діалогів імен (окремий fix-PR, F-06).

**Перевірка.** Тести `ByteCommander.Tests` (836) і `ByteCommander.ArchitectureTests` (12) зелені локально на Windows; CI — UNKNOWN.
