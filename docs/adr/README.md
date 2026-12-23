# Architecture Decision Records

Кожне суттєве архітектурне рішення — окремий файл `NNNN-коротка-назва.md` за шаблоном `0000-template.md`.

**Суттєве рішення:** новий модуль/збірка; нова NuGet-залежність; зміна Provider API, рушія операцій,
формату налаштувань, публічного API Core, матриці залежностей; виняток із правил AGENTS.md (розділ 3).

**Процес:** ADR зі статусом Proposed подається окремим PR (або разом із першим кодом, якщо зміна мала) →
власник погоджує → статус Accepted. Прийнятий ADR не редагується по суті: нове рішення створює новий ADR
зі статусом «Supersedes ADR-N», а старий отримує «Superseded by».

| № | Назва | Статус |
|---|---|---|
| 1 | File Provider Architecture | Proposed (21.11.2026), уточнюється ADR-17 |
| 2 | Operation Engine | Proposed |
| 3 | Synchronization State Model | Proposed (K-3) |
| 4 | SSH/SFTP Library | Proposed |
| 5 | Credential Storage | Proposed |
| 6 | Plugin Isolation | Proposed |
| 7 | Archive Engine | Proposed |
| 8 | Git Integration | Proposed |
| 9 | Remote Editing | Proposed |
| 10 | Windows Server Compatibility | Proposed |
| 11 | Settings Migration | Proposed |
| 12 | Logging & Telemetry | Proposed |
| 13 | Modular Monolith і межі модулів | Proposed |
| 14 | Архітектурні тести з baseline (ratchet) | Proposed |
| 15 | Платформна межа й кросплатформне Core | Proposed |
| 16 | Модель помилок, асинхронності й скасування | Proposed |
| 17 | Узгодження можливостей провайдерів | Proposed, уточнює ADR-1 |
| 18 | Composition root і впровадження залежностей | Proposed |
| 19 | Публічний API і версіонування | Proposed |
| 20 | AGENTS.md — єдине джерело правил розробки | Accepted (22.12.2026) |
| 21 | Панелі кнопок (button bar) | Accepted (18.12.2026) |
| 22 | Контрольна сума на сервері через SSH | Accepted (18.12.2026) |
| 23 | Образи дисків ISO через DiscUtils | Accepted (18.12.2026) |
| 24 | Мережеві шари (SMB/NAS) через клієнт Windows | Accepted (22.12.2026) |
| 25 | WebDAV як ще один IFileProvider | Accepted (22.12.2026) |
| 26 | Nextcloud поверх WebDAV-провайдера | Accepted (22.12.2026) |
| 27 | Пауза, обмеження швидкості, кілька потоків і дозавантаження | Accepted (22.12.2026) |
| 28 | Локальні диски як джерело читання (`IFileReader`, `LocalFileProvider`) | Proposed |
| 29 | Інсталятор на Inno Setup | Proposed |
| 30 | Швидкі каталоги: назви, групи й порядок | Proposed |
| 31 | Вибір диска веде в каталог сусідньої панелі | Proposed |
