# ADR-0018. Composition root і впровадження залежностей

- Статус: Proposed
- Дата: 2026-11-21

## Контекст
Сервіси статичні (`ThemeManager`, `ShellIcons`, `Util`; `OperationRunner` вже екземплярний і отримує `IOperationPresenter` через конструктор), `App.xaml.cs` створює `new MainWindow(settings)`,
`FilePanel.ShowHidden` — глобальне статичне поле. Підмінити залежність у тесті неможливо.

## Розглянуті альтернативи
| Варіант | Плюси | Мінуси |
|---|---|---|
| A. Ручна композиція в `App.xaml.cs` | без пакетів | розростається з кількістю сервісів |
| B. `Microsoft.Extensions.DependencyInjection` лише в composition root | стандарт .NET, той самий контейнер для CLI | залежність застосунку від пакета |
| C. Service locator (`App.Services.Get<T>()`) | швидко | прихована залежність — заборонено |

## Рішення
A до появи Core (менше 10 сервісів), B з кроку G3. Core не посилається на контейнер: лише конструктори.
Вікна отримують залежності через конструктор або фабрику. Service locator заборонено.

## Наслідки
`ShowHidden` стає властивістю моделі панелі (G2); `ThemeManager` лишається фасадом WPF-ресурсів у застосунку.

## Ризики
| Ризик | Імовірність | Вплив | Пом'якшення |
|---|---|---|---|
| Ускладнення створення вікон із XAML | низька | низький | фабрики вікон |

## План міграції
G2 (прибрати статичний стан), G3 (контейнер).

## Перевірка
AR-11 (статичний mutable-стан), рев'ю.

## Реалізація (G3)
`CompositionRoot.Build(AppSettings)` (`CompositionRoot.cs` у корені застосунку: це складання, а не фіча й не платформа) будує `ServiceProvider`
із `ValidateOnBuild`/`ValidateScopes`. Зареєстровано лише наявні екземплярні залежності головного вікна (singleton): `AppSettings`, `PanelOptions`,
`BookmarkList`, `CommandHistory`. `App.OnStartup` резолвить їх і передає в конструктор `MainWindow`; провайдер — поле екземпляра `App`,
звільняється в `OnExit`. Service locator і статичні поля відсутні; Core на пакет не посилається (пакет лише в `FileManager.csproj`,
`Microsoft.Extensions.DependencyInjection` 10.0.16; тест `CompositionRootTests` це перевіряє). Режими `--view`/`--diff` контейнер не створюють.
`OperationRunner` і `CommandRegistry` залежать від самого вікна (презентер, дії) — їх буде зареєстровано після виділення портів платформи.
