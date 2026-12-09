# ADR-0011. Settings Migration

- Статус: Proposed
- Дата: 2026-11-21
- Джерело: цільова архітектура, частина 2 аудиту (артефакт від 21.11.2026)

## Рішення

SchemaVersion, атомарний запис,.bak перед міграцією, невідомі поля зберігаються, повідомлення при пошкодженні з варіантами «відновити з резервної копії / почати з типових» `PROPOSED`.

## Перевірка (тести)

Наявний тест сумісності `CONFIRMED` + пошкоджений файл, порожній файл, майбутня версія схеми.

## Доповнення: Features (G4-5)

`AppSettings.Features` — об'єкт `FeatureFlags` з прапорцями поступового ввімкнення; перший — `AsyncNavigation` (ADR-0016), типово `false`.
Сумісність без міграції й без `SchemaVersion` (`CONFIRMED` у коді, `TESTED` `SettingsTests`, `CompositionRootTests`):
старий settings.json без `Features` (або з `"Features": {}`) читається з типовими значеннями, наявні поля не змінюються;
round-trip зберігає і прапорець, і решту полів; `"Features": null` у файлі composition root трактує як типові значення.
Старіші версії застосунку невідоме поле `Features` ігнорують (типова поведінка System.Text.Json) `INFERRED`.
Прапорці читаються один раз при старті: `CompositionRoot` реєструє `FeatureFlags` singleton з `AppSettings`,
`MainWindow` отримує його конструктором і передає у `FilePanel.Init`; статики й service locator немає.
Увімкнути — вручну в `%APPDATA%\ByteCommander\settings.json`: `"Features": { "AsyncNavigation": true }`.

## Примітка

У вихідному ADR не розписано: Контекст, Розглянуті альтернативи, Ризики, План міграції. Доповнити за шаблоном `0000-template.md` перед зміною статусу на Accepted.
