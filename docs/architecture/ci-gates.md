# CI Architecture Gates

> Пороги не вигадано: кожен виведено з виміряного стану v0.3.0 (`tech-debt.md`) або його запише перший прогін.
> Режими: **report** — лише звіт; **ratchet** — падає, якщо baseline зріс або виправлене не прибрано; **blocking** — будь-яке порушення.
> Workflow: `.github/workflows/architecture.yml`. Усі jobs блокуючі (G0b); обов’язковими для злиття їх робить власник у налаштуваннях main (K-9). Щопонеділка — повна історія gitleaks і перевірка вразливостей.

| Gate | Інструмент | Baseline | Старт | Посилення |
|---|---|---|---|---|
| Залежності AR-02…AR-07 | TngTech.ArchUnitNET.xUnit 0.13.5 | AR-04: 4 типи (було 10); AR-05: 0; AR-06: 0 (станом після G2b) | ratchet | AR-02/03/07 blocking з G3; AR-04 — після G5 |
| Core ізольований AR-13 | ArchUnitNET `NotDependOnAny` | `ByteCommander.Core.*` не залежить від решти `ByteCommander.*`; baseline порожній | blocking | blocking з G2 |
| Локальний диск AR-14 | ArchUnitNET `NotDependOnAny` | решта `ByteCommander.Core.*` не залежить від `Core.Vfs.Local`; baseline порожній | blocking | blocking з G5 |
| Локальний диск у застосунку AR-15 | ArchUnitNET `NotDependOnAny` | на `Core.Vfs.Local` посилаються лише `CompositionRoot` і `Services.FileSources`; baseline порожній | blocking | blocking з G5 |
| Цикли AR-08 (типи) | ArchUnitNET `Types.Dependencies` + пошук компонент сильного зв'язку (Тар'ян) | 0 циклів між типами, baseline порожній. Не бачить: значення `const`, типи лише в BAML (розмітка без `x:Name`), рефлексію й рядкові імена | blocking | blocking з G1 |
| Цикли AR-01 | ArchUnitNET `BeFreeOfCycles` за підпросторами імен | 0 між підпросторами (цикли v0.3.0 проходять через кореневий простір — їх ловлять AR-05/AR-06) | ratchet | blocking після G1 |
| Розмір файлів, стан, catch (AR-10…AR-12) | тести за вихідним кодом | 5 стель AR-10 (було 6); 3 записи static mutable (було 5); 5 порожніх catch у 3 файлах (було 9), станом після G2b | ratchet | стелі знижуються з кожним кроком G2 |
| Статичний аналіз | .NET analyzers `latest-recommended` → SARIF; `build/Compare-AnalyzerBaseline.ps1` | невідомо, запише перший прогін | report | правило з 0 порушень — одразу `error`; інші — коли дійдуть до 0 |
| Форматування | `dotnet format --verify-no-changes` | невідомо | лише змінені файли | весь код після одного PR «лише форматування» |
| Unit та integration | xUnit (наявний `CI / build-test`) | усі наявні тести зелені (452 на кроці G1) | blocking (як зараз) | + Core.Tests на Windows і Linux (G3-1: `ByteCommander.Core.Tests`, 268 тестів; крок у `build-test` і job `core-linux`) |
| Contract-тести провайдерів | `FileProviderContractTests<T>` | — | з G5 | кожен новий провайдер проходить той самий набір |
| Сумісність API | PublicApiAnalyzers; ApiCompat для Plugin SDK | Core: `PublicAPI.Shipped.txt` — увесь публічний API v0.4-baseline (363 записи), `Unshipped.txt` порожній; RS0016/RS0017/RS0037 — `error` у `src/ByteCommander.Core/.editorconfig` | blocking для Core (G3) | ApiCompat з фази 6 |
| Заборонені API (Core) | BannedApiAnalyzers, `build/BannedSymbols.Core.txt` | поточний Core порушень не має | blocking для Core (RS0030 — `error`, G3) | розширення списку — через PR до `BannedSymbols.Core.txt` |
| Вразливості залежностей | `dotnet list package --vulnerable --include-transitive`, NuGetAudit (G0b), Dependabot | невідомо | High/Critical — падає | Moderate — report |
| Секрети | gitleaks + GitHub secret scanning / push protection (налаштування — за дозволом) | повна історія в першому прогоні | blocking | щотижня вся історія |
| Кросплатформна збірка | job `core-linux` (ubuntu-latest); компіляція WPF з `EnableWindowsTargeting=true` | G3-1: проєкт Core є, job `core-linux` збирає й тестує його | з G3 | macOS — лише з CLI |
| Покриття | coverlet `XPlat Code Coverage` | невідомо | report | «покриття змінених файлів Core не падає» після 2 релізів |

## Ratchet

`build/architecture-baseline.txt` містить рядки `AR-xx | суб'єкт[ | значення]`. Тест падає, якщо з'явився новий рядок
або якщо рядок із baseline більше не відтворюється (борг виправлено — приберіть рядок). Фактичний стан кожного прогону
пишеться в `architecture-baseline.actual.txt` (артефакт `architecture-baseline-actual`).
Для аналізаторів — `build/analyzers-baseline.json` (кількість за ID правила), перший запуск з `-Update` його створює.

## PublicApi і BannedApi у Core

Пакети `Microsoft.CodeAnalysis.PublicApiAnalyzers` і `Microsoft.CodeAnalysis.BannedApiAnalyzers` (5.6.0, `PrivateAssets=all`) підключені в `ByteCommander.Core.csproj`.
Зміна публічного API Core без запису в `PublicAPI.Unshipped.txt` ламає збірку (RS0016); видалений чи перейменований символ, що лишився у файлі, — теж (RS0017).
Якщо спільний `Directory.Build.props` (копія `build/proposed`) уже підключив ці пакети, csproj додає їх лише за відсутності, тож NU1504 і дубля `AdditionalFiles` немає — збірка чиста з файлом і без нього.

## Required checks (після G0b і K-9)

`CI / build-test`, `Architecture Gates / tests`, `analyzers`, `format`, `secrets`, `dependencies`; з G3 — `core-linux`.
