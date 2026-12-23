# Контракти модулів

> Назви типів — цільові; поточні джерела вказано в «Звідки».
> Спільні правила для всіх модулів: `README.md`, розділ 4. Дозволені залежності: `dependency-rules.md`.
>
> **G3-2:** для Core активні PublicApiAnalyzers (`PublicAPI.Shipped.txt`/`Unshipped.txt`, RS0016/RS0017 — error) і BannedApiAnalyzers (`build/BannedSymbols.Core.txt`, RS0030 — error); ADR-0019 лишається Proposed.
>
> **G3-1:** проєкт Core виділено: код лежить у `src/ByteCommander.Core` (net10.0, збірка `ByteCommander.Core`), тести — у
> `tests/ByteCommander.Core.Tests`. Простори імен `ByteCommander.Core.*` не змінилися, тож шляхи `Core/…` у колонках «Є в коді»
> нижче читаються як `src/ByteCommander.Core/…`. Виконано: проєкт Core, PublicApi/BannedApi-аналізатори, composition root (DI). Лишилось: порти платформи (з’являться разом з `IFileProvider`, G5) і перемикання architecture-tests на blocking.

## Спільна модель помилок

```csharp
public enum FileErrorCode { NotFound, AccessDenied, AlreadyExists, InvalidName, NotSupported,
    ChangedSinceRead, DiskFull, Locked, PathTooLong, Transient, Corrupt, LimitExceeded, Unknown }

public sealed class FileProviderException(FileErrorCode code, string message, string? path = null,
    ProviderCapability? missing = null, Exception? inner = null) : IOException(message, inner);

public sealed record ItemError(string Path, FileErrorCode Code, string Message);
public sealed record OperationResult(int Done, int Skipped, IReadOnlyList<ItemError> Errors, bool Canceled);
```

- Очікуваний збій одного елемента в пакетній операції → `ItemError`, операція продовжується (як зараз `FileOperation.Errors`).
- Збій, після якого продовжувати немає сенсу (корінь недоступний, диск повний) → `FileProviderException`.
- Скасування → `OperationCanceledException`, ніколи не `ItemError`.
- Помилка програміста (null, недопустимий стан) → `ArgumentException`/`InvalidOperationException`, не перехоплюється.
- `catch {}` без коментаря «чому безпечно» заборонено; перехоплене логуються через `ILogger`.

## Спільна модель асинхронності

- I/O-методи: `…Async(…, CancellationToken ct)`; `ct` — останній параметр, без значення за замовчуванням у публічному API Core.
- Потокові результати — `IAsyncEnumerable<T>` (перелік каталогу, пошук), щоб UI показував перші рядки до кінця обходу.
- Прогрес — `IProgress<T>` або спостережуваний стан задачі; Core не викликає `Dispatcher`.
- Запит до користувача з робочого потоку (конфлікт, підтвердження) — через делегат/інтерфейс, переданий викликачем (`IConflictResolver`).
- Core не створює власних потоків, крім рушія операцій (черга з обмеженою паралельністю).

---

## Common

| Поле | Контракт |
|---|---|
| Відповідальність | Найменші спільні типи без I/O: форматування розміру, плюралізація, маски імен, `ItemError`, `OperationResult`, порти платформи (`INaturalStringComparer`, `IClock`). |
| Межі | Не містить I/O, WPF, бізнес-правил конкретних модулів. Новий тип сюди — лише якщо ним користуються ≥ 2 модулі. |
| Звідки | `SizeFormat` (FormatSize/Plural/Count/Describe) і `NameMask` у `Core/Common`, частина `ExactPath.PathEquals` |
| Публічний API | `SizeFormat`, `Plural`, `NameMask`, порти, типи помилок |
| Залежності | лише BCL |
| Помилки | без винятків, крім `ArgumentException` |
| Асинхронність | синхронний, чистий |
| Безпека | — |
| Тести | unit (наявні тести форматування й плюралізації переносяться) |
| Версіонування | разом із Core |

## Vfs (Provider API)

| Поле | Контракт |
|---|---|
| Відповідальність | Абстракція джерела файлів: `VfsPath`, `IFileProvider`, `IFileEntry`, `ProviderCapabilities`, `IWriteSession`, узгодження можливостей. ADR-1, ADR-17. |
| Межі | Не знає про панелі, операції, UI. Не містить реалізацій, крім `InMemoryFileProvider` для тестів. |
| Публічний API | `IFileProvider { Id; ApiVersion; NameComparer; NegotiateAsync(root, requested, ct); ListAsync; StatAsync; OpenReadAsync; OpenWriteAsync; CreateDirectoryAsync; DeleteAsync; RenameAsync }`; розширення `IFileMetadataProvider`, `IChecksumProvider`, `IFileSearchProvider`, `IWatchableProvider` (ADR-1) |
| Можливості | `ProviderCapability` (прапорці): `Read, Write, Delete, Rename, AtomicRename, ServerCopy, Resume, Seek, Posix, Acl, Symlinks, Checksums, Recycle, Watch, Locking, CaseSensitive`. **Узгодження:** `NegotiateAsync` повертає `MountCapabilities` для конкретного кореня/сесії (статичні можливості типу ∩ виявлені на сервері, напр. `posix-rename@openssh.com`). Споживач перевіряє `caps.Has(x)` до планування; виклик методу без можливості → `FileProviderException(NotSupported, missing: x)` до будь-яких змін. UI фільтрує команди за `RequiredCapabilities`. |
| Обмеження | Ім'я сегмента без роздільників; `VfsPath` не виходить за `Root` (`..` нормалізується, вихід — `InvalidName`). |
| Помилки | `FileProviderException` з `FileErrorCode`; мапінг `IOException.HResult` (0x80070070 → DiskFull, 0x20 → Locked) у провайдері. |
| Асинхронність | усі методи async з `ct`; `ListAsync` — потоковий; провайдер потокобезпечний для паралельних читань. |
| Безпека | Провайдер не обходить reparse points при видаленні/переміщенні без явного прапорця; шляхи з ADS (`:`) і зарезервовані імена відхиляються локальним провайдером. |
| Тести | **Contract-набір** `FileProviderContractTests<T>`: однакові сценарії для InMemory, Local, (пізніше) SFTP у контейнері; сценарії, що вимагають можливості, пропускаються або перевіряють `NotSupported`. |
| Версіонування | `IFileProvider.ApiVersion` (ціле, зараз 1). Додавання методу з типовою реалізацією — мінорне; зміна сигнатури — ADR + нова версія інтерфейсу. Стабільність гарантується з моменту Plugin SDK (ADR-19). |

**Реалізовано:** `IFileReader` — читання з будь-якого джерела: перелік одного каталогу, відомості, вміст потоком (ADR-28); його contract-набір — `VfsReaderContract`. `FileSource` — джерело для обходу дерева (пошук, порівняння): перелік, відомості, потік читання, складання шляху з імен і вигляд шляху для показу. `FileSource.Remote` (C0b) — сервер на один обхід: одне власне з’єднання, повтор читання на новому, вміст — у пам’ять до заданої межі, `ConnectionLostException`, коли читати далі нема з чого; споживач — пошук. Для серверів: `VfsPath` (`sftp://`, `ftps://`, `ftp://`), `IFileProvider : IFileReader` (вузький набір: ще вивантаження потоком, каталоги, видалення, перейменування, час зміни), `SftpProvider` (SSH.NET, SshNet.Agent), `FtpProvider` (FluentFTP), `KnownHosts`, `ConnectionManager` (пул з’єднань), порти `IRemoteSecretStore` і `IRemoteInteraction`, необов’язкові можливості `IRemoteHasher` (ADR-22), `IResumableDownload` і `IResumableUpload` (ADR-27). `VfsEntry.Attributes` — атрибути Windows; 0, якщо джерело їх не має. Ще немає: `NegotiateAsync`, можливостей, `ApiVersion` — з першим споживачем.

## Vfs.Local

| Поле | Контракт |
|---|---|
| Відповідальність | `LocalFileProvider` над `System.IO` (NTFS/ReFS/SMB-UNC на Windows; ext4/APFS — для Core-тестів на Linux). |
| Звідки | `FilePanel.LoadItems`, частини `FileOperation`, `AtomicWrite.WriteViaTemp`, `SharedFile.OpenShared/ScanFiles`, `NativeMethods.HardLinkCount` (через порт `IFileIdentity`) |
| Залежності | Common, Vfs; платформа — через порти `IFileIdentity`, `IRecycleBin` |
| Можливості | Read, Write, Delete, Rename, AtomicRename, Seek, Resume, Symlinks, Watch; Recycle — якщо зареєстровано `IRecycleBin`; CaseSensitive — за ФС кореня |
| Безпека | Атомарний запис через temp + rename (`IWriteSession`), збереження hardlink/атрибутів як у `WriteViaTemp`; `FileShare` як зараз. |
| Тести | contract-набір + наявні інтеграційні тести `FileOperationTests`, `ReviewFixTests`, міжтомні через `subst` (лише Windows, `[Trait("os","windows")]`) |
| Версіонування | разом із Core |

**Реалізовано (ADR-28):** `LocalFileProvider : IFileReader` — лише читання: перелік, відомості з атрибутами Windows, вміст (цілком або потоком `OpenReadAsync`). Шлях — повний у записі
системи, береться дослівно (кінцеві крапки, `\\?\`, UNC); посилання позначаються й не розкриваються; немає доступу — `UnauthorizedAccessException`.
У застосунку його створює лише `Services/FileSources` (AR-15). Споживачі — пошук (`SearchWindow`) і порівняння каталогів (`FolderCompareWindow`); панель — пізніше (B2 відкладено). Зміни на локальному диску робить лише `FileOperation`; запис, кошик і порти з таблиці — ціль G6.

## Navigation

| Поле | Контракт |
|---|---|
| Відповідальність | Модель панелі без WPF: поточний каталог, вкладки, історія назад/вперед, сортування, фільтр, позначення, швидкий пошук як предикат. Завантаження каталогу зі скасуванням попереднього — у `Controls/PanelNavigation` застосунку. |
| Межі | Не малює, не знає про `ListView`, іконки, drag&drop, контекстне меню Провідника. |
| Звідки | `FilePanel.Navigate/LoadItems/Refresh/Compare/HistoryStep/*Tab*/Mark*/SetSort`, `PanelTab` |
| Є в коді (G2a, `Core/Navigation`) | `PanelView<T> where T : IPanelEntry` (фільтр, сортування через `PanelSortKey`, позначення `MarkAll/Invert/MarkByMask`, `Targets`, `Status`, `FilterStatus`, `QuickFind`; натуральне порівняння імен приходить `IComparer<string>`), `IPanelEntry`, `PanelOptions` (`ShowHidden` + подія `Changed`; екземпляр на вікно замість `static FilePanel.ShowHidden`). `NavigationHistory` (Visit/Replace/Back/Forward з делегатом переходу) — історія вкладки (`PanelTab.History`), її веде `Controls/PanelNavigation` через `PeekBack/PeekForward/Back/Forward`. **G2b:** `BookmarkList` (`Contains`, `Toggle → BookmarkChange`; порівняння шляхів без урахування регістру), використовується `Dialogs/BookmarksMenu`. Завантаження каталогу, оновлення, спостерігач і диски `FilePanel` тепер у `Services` (див. «Тимчасові адаптери»); смуга вкладок (`Controls/TabStrip`) і рядок фільтра (`Controls/FilterBar`) винесені з `FilePanel` у G4-1 (UI-контроли без доступу до диска, спілкуються подіями; стан вкладок `PanelTab` і застосування фільтра лишаються в панелі); **G4-2:** смуга шляху (`Controls/PathBar`: хлібні крихти, редагування шляху, меню дисків, вільне місце) винесена з `FilePanel`; не знає про панель — шлях бере в делегата, наміри віддає подіями `NavigateRequested`/`FocusListRequested`; синхронні виклики `Drives`/`LocalPaths` збережені (асинхронність — G4-6/7). **G4-5:** навігацію `FilePanel` (перехід, оновлення, назад/вперед, відкриття вкладки, фолбеки й діалоги помилок) винесено в `Controls/PanelNavigation`; панель лише показує результат через `IPanelNavigationHost`. **Локальні каталоги у фоні:** усі каталоги спершу читаються поза UI-потоком (`PanelNavigation.Fetch.cs`), показуються з пам'яті; під час переходу (`FilePanel.IsNavigating`) панель не віддає елементів старого списку. `PanelModel` і прапорець `AsyncNavigation` (G4-4, G4-5) прибрано: їхню роль виконує `PanelNavigation`. Деталі — ADR-0016. |
| Публічний API | `PanelView<T>`, `IPanelEntry`, `PanelSortKey`, `NavigationHistory`, `PanelOptions`, `BookmarkList`, `BookmarkEntry` (ADR-0030), `DriveChoice` (каталог сусідньої панелі чи корінь диска) |
| Залежності | Common, Vfs |
| Помилки | недоступний каталог → діалог, панель лишається на попередньому каталозі (`PanelNavigation`); код помилки — з `FileProviderException` у G5 |
| Асинхронність | сам модуль синхронний; читає у фоні `PanelNavigation`: новий перехід скасовує попередній, результат показується лише для актуального запиту, межу чекання обирає користувач (Esc), таймауту немає |
| Безпека | — |
| Тести | unit: історія, сортування (натуральне через порт), фільтр; переходи, скасування й недоступний каталог — `PanelNavigation*Tests` застосунку |
| Версіонування | внутрішній для застосунку |

## Operations

| Поле | Контракт |
|---|---|
| Відповідальність | Планування й виконання файлових операцій: копіювання, переміщення, видалення (кошик/назавжди), перейменування, створення каталогів, ZIP; конфлікти; `DeletePolicy`; `NameValidator`; черга (ADR-2). |
| Межі | Єдиний шлях зміни файлів. Rename/MkDir/NewFile/Recycle теж ідуть сюди (зараз в обхід). |
| Звідки | `FileOperation`, `ProgressState`, `ConflictChoice`, `OperationRunner` (без UI-частини), `MainWindow.Rename/MakeDir/Delete` |
| Є в коді (G2a) | `NameValidator.Validate(name, NameKind) → NameCheck` у `Core/Operations` (чиста функція; без аргументу провайдера, на відміну від цільового підпису нижче); одиничні операції в `Services/FileOperation.Items.cs`: `Rename`, `CreateDirectory`, `CreateEmptyFile`, `Recycle` (статичні методи `FileOperation`, ще не `IOperationService`; `MainWindow` викликає їх замість прямої роботи з диском). `NameValidator` у UI ще не підключено (fix-PR F-06). **G2b:** `ArchiveNaming` (`SuggestBaseName`, `WithZipExtension`, `IsZip`) у `Core/Operations` — запропоноване ім'я ZIP за виділеними елементами; діалог конфлікту імен — `Dialogs/ConflictPrompt` (+ `Services/FileSummary`). |
| Є в коді (ADR-27) | `TransferControl` (пауза, обмеження швидкості, кількість потоків) і `TransferPool` (паралельне передавання файлів) у `Core/Operations`; недопередані файли — `Services/PartialFile`. |
| Публічний API | `IOperationService { PlanAsync(request, ct) → OperationPlan; ExecuteAsync(plan, IConflictResolver, IProgress<OperationProgress>, ct) → OperationResult }`; `DeletePolicy.Check(plan)`; `NameValidator.Validate(name, provider)` |
| Залежності | Common, Vfs, Text (кодування імен ZIP) |
| Можливості | План обирає стратегію за `MountCapabilities`: ServerCopy → серверне копіювання; AtomicRename → temp+rename, інакше попередження «перезапис не атомарний»; Recycle відсутній → лише явне «назавжди». |
| Помилки | `ItemError` на елемент; фатальні — `FileProviderException`; план із порушенням `DeletePolicy` не виконується без підтвердження |
| Асинхронність | виконання у фоні з `ct`; скасування під час заміни лишає або старий, або новий файл (ніколи частковий) |
| Безпека | захищені шляхи й поріг масового видалення (F-03); валідація імен (F-05, F-06); ліміти ZIP (F-04); повторна перевірка перед заміною (TOCTOU): розмір і дата файлу призначення звіряються впритул перед заміною; посилання не обходяться |
| Тести | unit для планувальника й політик; integration з реальною ФС; failure injection (locked, disk full через малий том, скасування на кожній фазі); регресійні для F-xx |
| Версіонування | внутрішній; з Plugin SDK — лише `IOperationJob` як публічний контракт |

## Compare

| Поле | Контракт |
|---|---|
| Відповідальність | Порівняння текстів (Майєрс) і каталогів; планувальник копіювання з результату порівняння (без перезапису новіших — F-01). |
| Звідки | `TextDiff`, `FolderComparer`, `DiffArguments`, логіка `FolderCompareWindow.CopyAsync`, `TextCompareWindow.Side.Load` |
| Є в коді (G2a, `Core/Compare`) | `CompareCopyPlanner.Plan(IReadOnlyList<CompareNode>) → CopyPlan` (`CopyGroup`-и, `NewerOnTarget`, `UnverifiedOnTarget` для непрочитаних каталогів); лише планує, рішення про новіші файли ціли приймає виклик. **C3b:** `PlanFiles(selected, includeNewerOnTarget) → FileCopyPlan` — на рівні файлів: однакове й непрочитане не копіюється, нові каталоги — цілком; його виконує `Compare/CompareCopy` застосунку, звіряючи обидва боки перед кожною заміною. Фактичний підпис відрізняється від цільового нижче; вікно користується `PlanFiles` (нижче), `Plan` лишається заради сумісності API (CONFIRMED). **G2b:** `ComparePairResolver.Resolve(active, other, activeIsLeft, …) → CompareRequest` (`Files`, `Folders`, `AskFile`) за знімками панелей `PanelSnapshot`/`PanelEntry` — вибір пари для порівняння без доступу до диска; `Compare/TextCompareSide` — сторона текстового порівняння (завантаження), винесена з `TextCompareWindow`. **G5 (C3):** `FolderComparer` читає кожен бік через свій `FileSource` (ADR-28), по черзі; результат — дерево `FolderEntry`, де `Left`/`Right` — `VfsEntry`, а `LeftPath`/`RightPath` — повні шляхи з імен свого боку. `RelativePath` — завжди з «\». Вікно лише показує дерево й запускає копіювання. |
| Публічний API | `TextDiff.Compare`, `FolderComparer.CompareAsync(left, leftRoot, right, rightRoot, options, naturalOrder, progress, ct) → FolderEntry`, `FolderComparer.Count(root)`, `FolderComparer.CountBy(root)`. **C4a — один бік на сервері** (`FileSource.IsRemote`): час, якому не можна вірити (`FileSource.TimeIsApproximate`: FTP без MLST, WebDAV, крім Nextcloud; або невідомий), дає `Uncertain`, а не «різні»; файли-посилання не порівнюються; до 64 рівнів і 500 000 елементів; `ConnectionLostException` зупиняє порівняння без дерева. Пари імен (`NamePairs`, усі джерела) — точний збіг, далі єдиний без регістру, решта — `NameConflict`. **C4b — копіювання із сервером**: `Compare/CompareCopy` через `FileOperation.TransferRemote`; шляхи — із записів свого боку, пара з іншим регістром пишеться в наявне ім’я цілі; `Compare/ServerCheck` звіряє файл сервера перед кожною заміною окремим з’єднанням, а якщо сервер його не дає, не копіюється нічого; неприпустимі у Windows імена, `NameConflict` і `.bcpart` пропускаються. **C4c — «За вмістом»**: `RemoteContentPass` після обходу звіряє пари однакового розміру — SHA-256 на сервері (`IRemoteHasher`) або потоком без запису на диск; `FolderCompareOptions.ConfirmRead` питає про обсяг понад 1 ГБ, `CompareCopyPlanner.Plan(tree, direction) → (OperationRequest, NewerOnTarget[])` |
| Залежності | Common, Vfs, Text, Operations (лише типи запиту) |
| Помилки | недоступна сторона → результат з позначкою, не виняток: у каталогу, який не прочитався хоч з одного боку, `Error`, статус «різні» й жодного дочірнього рядка з обох боків — інакше вміст другого виглядав би як «лише там» і потрапив би в копіювання |
| Асинхронність | `ct` у всіх довгих викликах (вже є) |
| Безпека | новіші файли призначення — лише з явним переліком і підтвердженням |
| Тести | наявні 36 тестів + регресія F-01 |
| Версіонування | внутрішній |

## Search

| Поле | Контракт |
|---|---|
| Відповідальність | Обхід дерева, фільтри (маски, текст; пізніше дати, розмір, regex), потокові результати. |
| Звідки | `SearchWindow.Worker`, `SearchWindow.FileContains` |
| Є в коді (`Core/Search`) | `SearchEngine(legacyEncodings)`: `SearchAsync(FileSource, SearchQuery, Action<SearchProgress>, Action<SearchSkip>, ct) → IAsyncEnumerable<SearchHit>`, `FileContainsAsync`. Дерево й вміст читає через `FileSource` (ADR-0028); обхід вшир у порядку джерела, до 64 рівнів, у посилання на каталоги не заходить (крім самого кореня). **C2a — сервери** (`FileSource.IsRemote`): файл завантажується один раз і лише коли може збігтися; недоступне пропускається, обхід зупиняє тільки `ConnectionLostException`; усе непереглянуте йде в `SearchSkip`. Споживач — `SearchWindow` через `Dialogs/SearchRun` (**C2b**: не більш як 100 000 збігів і 10 000 рядків пропущеного, запит після кожного завантаженого 1 ГБ; F5 — `FileCommands.CopyFound`). |
| Публічний API | `SearchEngine.SearchAsync`, `FileContainsAsync`; інтерфейсу немає, доки реалізація одна |
| Залежності | Common, Vfs, Text |
| Обмеження | ліміт розміру файла для пошуку вмісту (зараз 256 МБ) — параметр запиту |
| Безпека | пропускати файли-заглушки хмарних сховищ (F-13) за замовчуванням; не слідувати symlink-циклам |
| Тести | unit з InMemory; наявні тести `FileContains` переносяться |
| Версіонування | внутрішній |

## Archives (підпростір Core)

| Поле | Контракт |
|---|---|
| Відповідальність | Читання архівів (SharpCompress, ADR-7) і образів ISO/UDF (DiscUtils, ADR-23): віртуальний шлях «архів\\шлях усередині», дерево вмісту, пул паролів. Лише читання. |
| Публічний API | `ArchivePath { IsArchiveName; TrySplit }`; `ArchiveSession { Open; PasswordFor; Read }`; `ArchiveIndex`, `ArchiveEntry`; порт `IArchivePasswordStore` (DPAPI — `Platform/Windows`). |
| Залежності | Common |
| Безпека | імена з «..» і «:» відкидаються; пароль перевіряється контрольною сумою; понад 200 000 записів — відмова. Запис на диск і його захисти — `FileOperation.Extract`. |
| Тимчасове | до появи `IFileProvider` (G5) панель читає архів через `DirectoryListing`; тоді стане `ArchiveProvider`. |

## Text

| Поле | Контракт |
|---|---|
| Відповідальність | Визначення й перетворення кодувань, закінчення рядків, індексація великих файлів (джерела рядків для переглядача). |
| Звідки | `TextEncodings`, `TextLines`, `Viewer/RowSources` (без `NativeMethods.IsSameFile` → порт `IFileIdentity`) |
| Є в коді (G2b) | `Services/ViewerDocument` (шлях, кодування, `Dirty`/`Lossy`, стан файла на диску) — без UI, але залежить від `TextEncodings` і `AtomicWrite`, які ще в `Services`. **Цільовий стан:** `Core/Text` після G3 (разом із `TextEncodings`/`AtomicWrite`); до того лишається в `Services`. |
| Залежності | Common |
| Обмеження | читання потоками; ліміти розміру для повного завантаження (8 МБ для редактора — параметр) |
| Тести | наявні тести кодувань, переглядача й follow |
| Версіонування | внутрішній |

## Settings

| Поле | Контракт |
|---|---|
| Відповідальність | Модель налаштувань, атомарне збереження з `.bak`, `SchemaVersion` і міграції (ADR-11). |
| Звідки | `AppSettings`, `PanelState`, `WindowBounds` |
| Публічний API | `ISettingsStore { Load() → SettingsLoadResult; SaveAsync(settings, ct) }`; міграції — чисті функції |
| Залежності | Common |
| Помилки | пошкоджений файл → `SettingsLoadResult.Corrupt` з варіантами для UI, без тихого скиду (F-02) |
| Безпека | секрети ніколи не зберігаються в JSON (ADR-5) |
| Тести | сумісність (наявний тест), пошкоджений, порожній, майбутня версія схеми |
| Версіонування | `SchemaVersion`; невідомі поля зберігаються |

## ButtonBars

| Поле | Контракт |
|---|---|
| Відповідальність | Панелі кнопок: модель наборів і кнопок, схема `buttonbars.json`, підстановка змінних і параметрів `%P %N %S %T`, разовий імпорт `.bar` з Total Commander. ADR-0021. |
| Межі | Не знає про UI, значки й запуск процесів. Файл `buttonbars.json` читає й пише `Services/ButtonBarStore`; смуга кнопок — `Controls/ButtonStrip`, дії — `ButtonBarCommands`, значки й запуск — `Platform/Windows/LargeIcons`, `ProcessLauncher`. Гарячих клавіш на кнопки, спільної роботи з `.bar` і list-файлів (`%L`) немає. |
| Публічний API | `ButtonBarSet { Parse; ToJson; Find }`, `ButtonBarDefinition`, `BarButton`, `ButtonKind` (`Launch, Folder, Bar, Separator`); `ButtonCommand { ExpandVariables; Build → LaunchRequest; Quote }`, `PanelContext`; `TotalCommanderImport.Import(каталог) → TotalCommanderImportResult` |
| Залежності | Common |
| Помилки | пошкоджений JSON → `JsonException`; новіша `SchemaVersion` → `NotSupportedException`; немає каталогу TC → `DirectoryNotFoundException`; пропущене під час імпорту → список `Skipped`, не виняток |
| Асинхронність | синхронний; імпорт застосунок виконує поза UI-потоком |
| Безпека | підстановка однопрохідна: `%` в іменах файлів вдруге не розгортається; у `PanelContext` лише локальні шляхи; файли TC лише читаються |
| Тести | `ButtonCommandTests`, `TotalCommanderImportTests` |
| Версіонування | `SchemaVersion` файла (зараз 1); API — разом із Core |

## Commands (підпростір Core, ADR-0013, доповнення G2)

| Поле | Контракт |
|---|---|
| Відповідальність | Реєстр команд застосунку з унікальними `Id` і клавішами без залежності від WPF. |
| Звідки | реєстр команд у `MainWindow`, `Commands.cs` |
| Публічний API | `CommandRegistry<TKey>` (`Add`, `All`, `Get(id)`, `TryGetByKey`), `Command<TKey>` (`Id`, `Title`, `Glyph`, `Run`, `PanelKeys`, `Keys`; конструктор internal) |
| Є в коді (G2b) | `Core/Commands/CommandLine.cs`: `CommandLineParser.Parse(line) → CommandLineIntent` (`Drive`, `ChangeDir`, `Other`), `AppendName`; `CommandHistory` (`Add`, `Older`, `Newer`, `Trim`). Запуск процесів — `Platform/Windows/ShellProcesses`, розбір цілі введення — `Services/UserInput`. Кнопки панелі інструментів і F-панель (`AppCommandTable.FKeyBar`, `UiKit.MakeFKeyButton`) працюють через реєстр. Рішення власника — ADR-0013, «Доповнення (G2b)».**G4-3:** файлові команди вікна (копіювання/переміщення, видалення, перейменування, створення, пакування, буфер обміну) — `FileCommands` у кореневому просторі імен поруч із `Commands.cs`: це не вікно й не Core (залежить від `Prompts`, `FilePanel`, `FileOperation`), `MainWindow` не передається, а лише делегати активної/іншої панелі, оновлення, тост і відкриття редактора. |
| Межі | `TKey` узагальнений: `Hotkey` і жести лишаються в UI (`Commands.cs`: `CommandRegistry<Hotkey>`). `RequiredCapabilities` ще немає (G5). |
| Залежності | лише BCL / Common |
| Помилки | дубль `Id` чи клавіші → `InvalidOperationException` (реєстр не змінюється); порожній `Id` → `ArgumentException`; невідомий `Id` у `Get` → `KeyNotFoundException` |
| Тести | `CommandRegistryTests`, `AppCommandTableTests` |
| Версіонування | внутрішній |

## Presentation (застосунок)

| Поле | Контракт |
|---|---|
| Відповідальність | Shell (`MainWindow`, реєстр команд), Panels (`FilePanel`), FeatureUI (переглядач, порівняння, пошук, діалоги), Themes; composition root. |
| Правила | без прямого I/O; без бізнес-правил; один клас — один екран/контрол; команди мають стабільний `Id` і `RequiredCapabilities` |
| Тести | XAML-тести (наявні), FlaUI — нічний необов'язковий job |

## Platform.Windows (папка застосунку)

| Поле | Контракт |
|---|---|
| Відповідальність | P/Invoke, COM, Shell: іконки, контекстне меню, кошик (`IFileOperation`, F-08), мережеві шари SMB (`NetShareEnum`, `WNet*`, ADR-24), DWM, `StrCmpLogicalW`, hardlink count, запуск процесів з `ArgumentList`. Також рядкові Windows-специфічні операції зі шляхами, що залежать від платформи, навіть без P/Invoke і COM (префікси `\\?\` і `\\?\UNC\`, обрізання крапки/пробіла, `Path.GetFullPath`): `ExactPath { NeedsExact, Exact, Plain, NormalizeDir, PathEquals, IsSubPathOf, SameVolume, AsDirTarget }` (CONFIRMED: `Platform/Windows/ExactPath.cs`). Рішення власника, AGENTS.md §5.5: така логіка не потрапляє в Core. Реалізує порти Core. |
| Залежності | Common, Vfs (порти) |
| Безпека | аргументи процесів лише через `ArgumentList` (виняток — параметри кнопок у `ProcessLauncher`, ADR-0021); COM-ресурси звільняються у `finally` (як зараз) |
| Тести | адаптерні тести на Windows |
| Версіонування | внутрішній |

## Тимчасові адаптери в `Services` (G2b)

Винесені з `MainWindow`/`FilePanel`/вікон, щоб зменшити code-behind. Це **не** цільова архітектура: усі працюють з локальною ФС
або WPF напряму й **тимчасово до G3–G5** розчиняються в `Vfs.Local`, портах Core і `Platform.Windows`.

| Тип (`Services/`) | Що робить | Цільове місце |
|---|---|---|
| `LocalPaths` | `DirectoryExists`, `FileExists`, розбір шляху в архів (адаптер до `Vfs.Local`) | зникає після G5 |
| `DirectoryListing` | читання каталогу Windows (`Read`, поза UI-потоком) і побудова `FileItem` з прочитаного (`Items`, UI-потік) | `IFileProvider.ListAsync` (G5) |
| `FolderBrowser` | локальні й мережеві каталоги для панелей: читання в пулі потоків, вхід на шару, пам'ять лише для мережевих каталогів | `IFileProvider.ListAsync` (G5) |
| `FileSources` | готові `FileSource` для пошуку й порівняння; єдиний, крім composition root, хто знає `Vfs.Local` (AR-15) | Shell (лишається в застосунку) |
| `BriefWait` | чекання UI-потоку до 50 мс на локальний диск, який уже опитується у фоні | Presentation (лишається в застосунку) |
| `DirectoryWatcher` | спостерігач одного каталогу (`FileSystemWatcher`); відкриває й закриває його у фоні, після запуску може надіслати одну стартову подію, якщо каталог міг змінитися за цей час | `IWatchableProvider` (G5) |
| `Drives` | записи для меню дисків і типових місць; чи лежить шлях за мережею | порт платформи + `Vfs.Local` (G3–G5) |
| `FileClipboard` | файли в буфері обміну WPF (FileDrop + `Preferred DropEffect`) | `Platform.Windows` за портом (G3) |
| `ImageFiles` | завантаження зображення й перехід до сусіднього файлу | `Vfs.Local` + UI (G5) |
| `FileSummary` | «розмір, дата» для діалогів | Operations/Vfs (G5) |
| `UserInput` | розбір введення користувача (шляхи, `Navigate`/`Open`/`Run`), потребує диска | Commands + порт платформи (G3) |
| `DropPolicy` | яку дію (`DropAction`) обрати для скинутих файлів | Core (чиста політика) після G3, якщо позбутись WPF-залежностей — UNKNOWN |
| `WindowPlacement` | позиція/розмір/стан головного вікна | Presentation (лишається в застосунку) |
| `ViewerDocument` | модель документа переглядача | `Core/Text` після G3 (залежить від `TextEncodings`, `AtomicWrite`) |

Платформні винесення цього кроку: `Platform/Windows/ShellProcesses` (cmd, термінал, Провідник), `ExactPath.ParentOf/Segments/DirectoryName`.
Діалоги: `Dialogs/ConflictPrompt`, `Dialogs/BookmarksMenu`, `Dialogs/BookmarksDialog` (дії — `BookmarkCommands`), `Dialogs/PaletteEntries`. Спільні UI-хелпери: `Themes/UiKit.FindAncestor`, `UiKit.MakeFKeyButton`;
`FileItem.CarryOver` переносить позначення й розміри при оновленні списку.

## Git (ADR-8, етап 1 — лише читання)

| Поле | Контракт |
|---|---|
| Відповідальність | Стан репозиторію для перегляданого каталогу: гілка, ahead/behind, стан файлів. Розбір `git status --porcelain=v2 --branch -z`. |
| Звідки | `src/ByteCommander.Core/Git/`; запуск процесу — `Platform/Windows/GitProcessRunner`; відображення — `Controls/GitColumn` |
| Публічний API | `GitStatusService.QueryAsync(dir, ct) → GitRepoStatus?`; порт `IGitCommandRunner` |
| Залежності | лише BCL; процес запускається через порт |
| Помилки | не репозиторій, помилка чи тайм-аут git → `null`; git не встановлено → `GitUnavailableException`; скасування → `OperationCanceledException` |
| Безпека | лише читання; конфігурація репозиторію не запускає команд; `git.exe` — за повним шляхом |
| Тести | розбір, `ForDirectory`, сервіс із підміненим runner; інтеграційні з реальним git |

## Майбутні модулі (створюються лише за ADR відповідної фази)

Security (CredentialStore, KnownHosts, LogRedactor — ADR-5), Sync (SyncPlanner, стан — ADR-3),
Providers.Sftp (ADR-4), Archive provider (ADR-7), Plugin.Abstractions + хост (ADR-6).
Кожен отримує картку за цим шаблоном до першого PR з кодом.

> **G3 (composition root):** `CompositionRoot` у застосунку реєструє `AppSettings`, `PanelOptions`, `BookmarkList`, `CommandHistory` (ADR-0018, розділ «Реалізація (G3)»).
