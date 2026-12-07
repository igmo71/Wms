# Задачи вывода проекта Wms

- **Ветка** `023-retire-legacy-wms`
- **Документы** [Спецификация](spec.md), [план](plan.md), [исследование](research.md),
  [модель данных](data-model.md), [контракты](contracts/interfaces.md) и
  [руководство приёмки](quickstart.md)

Идентификаторы US1–US5 соответствуют номерам сценариев в спецификации.
Порядок переносов следует плану. Каждый рабочий вход переключается вместе с
удалением заменённой реализации и её регистрации. `[P]` отмечает задачи,
которые после выполнения их предшественников затрагивают разные файлы.
При подготовке реализации до переключения использовать однозначные имена
типов. Тип с прежним полным именем переносится вместе с его потребителями.

Сборку, тесты, запуск, работу с БД и ручную приёмку выполняет разработчик.
Для задач проверки передать команды и сценарии из quickstart, затем сверить
сообщённый результат. Для текущего дизайна используется существующая EF-модель
и цепочка миграций.

## Этап 1. Зависимости хостов и тестов

- [X] T001 [P] Объявить прямые зависимости Serilog, чтения конфигурации, Console, Seq и настроенного обогащения логов в `Wms.WebApp/Wms.WebApp.csproj`. Сверить используемые расширения и параметры с `Wms.WebApp/Program.cs` и `Wms.WebApp/appsettings.json`.
- [X] T002 [P] Объявить прямые зависимости Serilog, настроенных выводов, обогащения и трассировки HTTP и SqlClient в `Wms.WebApi/Wms.WebApi.csproj`. Сверить их с `Wms.WebApi/Program.cs` и `Wms.WebApi/appsettings.json`.
- [X] T003 [P] Добавить прямую ссылку на Infrastructure в `Wms.Tests/Wms.Tests.csproj`. Сохранить возможность выполнять существующие тесты на общей EF-модели.

## Этап 2. Общие запросы для Web, ТСД и печати

- [X] T004 [P] Выделить EF-чтение складов, SKU, единиц, направлений доставки, партнёров, подразделений и физических лиц в `Wms.Infrastructure/Data/` из `Wms/Application/Warehouses/WarehouseService.cs`, `Wms/Application/StockKeepingUnits/StockKeepingUnitService.cs` и остальных каталогов в `Wms/Application/`. Сохранить текущие фильтры, сортировку, постраничность, поиск и разрешение штрихкода SKU. Запись справочников переключается при переносе импорта.
- [X] T005 [P] Перенести запросы имён пользователей и операционный поиск ячеек из `Wms/Application/Users/ApplicationUserQueryService.cs` и `Wms/Application/StorageLocations/StorageLocationQueryService.cs` в текущие проекты по образцу EF-запросов в `Wms.Infrastructure/Data/`. Сохранить поиск в выбранном складе, проверку доступности и отображение пользователя по сохранённому идентификатору.
- [X] T006 После T004 и T005 переключить регистрации и потребителей общих запросов в `Wms.WebApp/Program.cs`, `Wms.WebApi/Program.cs`, `Wms.WebApi/Mobile/MobileBarcodeEndpoints.cs`, `Wms.WebApi/Mobile/MobileInventoryTransferEndpoints.cs`, `Wms.WebApi/Mobile/MobileReceivingOrderEndpoints.cs`, `Wms.WebApi/Mobile/MobileReplenishmentEndpoints.cs` и использующих их страницах WebApp. Перевести `Wms.Tests/Infrastructure/StorageLocationAddressTests.cs` на новый поиск адреса. Удалить заменённые методы и регистрации из `Wms/Application/DependencyInjection.cs` и старых сервисов по мере исчезновения их вызовов. Сохранить Mobile V1.

## Этап 3. US5 — просмотр учёта и отчётов (P2)

**Самостоятельная проверка** — на доступных данных открыть справочники,
остатки, движения, обороты и оба отчёта. Проверить фильтры, ссылки и
соответствие деталей операциям в текущей базе.

- [X] T007 [P] [US5] Перенести запросы остатков, движений и оборотов, их входные фильтры и результаты из `Wms/Application/Inventory/` в прикладные контракты и EF-чтения в `Wms.Infrastructure/Data/`. Сохранить складские и временные фильтры, сортировку, страницы выдачи и ссылки на документы. Операции проведения продолжают использовать `Wms.Application/Inventory/PostInventoryMovement.cs`.
- [X] T008 [P] [US5] Перенести запрос отчёта по производительности из `Wms/Application/Reports/EmployeePerformance/EmployeePerformanceReportService.cs` и его модели в текущие проекты. Сохранить показатели, неизвестные и неполные значения, отбор и оба вида подтверждённых операций магазина, сводку и расшифровку. Переключить существующую проверку `Wms.Tests/Reports/EmployeePerformancePickingTests.cs` на перенесённый запрос.
- [X] T009 [US5] После T007 и T008 переключить `Wms.WebApp/Components/Pages/InventoryBalancePages/Index.razor`, `Wms.WebApp/Components/Pages/InventoryMovementPages/Index.razor`, `Wms.WebApp/Components/Pages/InventoryTurnoverPages/Index.razor` и страницы `Wms.WebApp/Components/Pages/ReportPages/EmployeePerformance/`, включая их code-behind. Обновить композицию в `Wms.WebApp/Program.cs` и удалить заменённые запросы и регистрации из `Wms/Application/DependencyInjection.cs`.
- [ ] T010 [US5] Передать разработчику проверки «Общие запросы и Web-учёт» и «Отчёты» из `specs/023-retire-legacy-wms/quickstart.md` и фильтр `EmployeePerformancePickingTests`. Сверить результаты для обоих отдельных отчётов и записать, какие виды операций ещё требуют данных для проверки.

## Этап 4. US2 — топология, адресная печать и поиск на ТСД (P1)

**Самостоятельная проверка** — создать зону, папку и диапазон ячеек.
Проверить атомарный отказ при конфликте, ручное удержание, печать и
разрешение напечатанного адреса на ТСД в выбранном складе.

- [X] T011 [P] [US2] Перенести запросы и команды зон из `Wms/Application/Zones/ZoneCommandService.cs`, `Wms/Application/Zones/ZoneQueryService.cs` и их моделей в текущие проекты. Сохранить уникальность кода зоны в складе, правила активности, запрет ручного изменения системного транзита и действующее преобразование конфликтов сохранения.
- [X] T012 [P] [US2] Перенести дерево, адресную печать, команды создания и редактирования ячеек и генерацию диапазона из `Wms/Application/StorageLocations/StorageLocationQueryService.cs`, `Wms/Application/StorageLocations/StorageLocationCommandService.cs` и `Wms/Application/StorageLocations/StorageLocationBatchService.cs`. Сохранить уникальность кода ячейки в складе, правила родителя и зоны, системный транзит, проверку предварительного просмотра и создание диапазона одной записью. Перевести создание ячеек в `Wms.Tests/Infrastructure/StorageLocationAddressTests.cs` и создание диапазона в `Wms.Tests/Infrastructure/StorageLocationBatchSafetyTests.cs` на перенесённые команды.
- [X] T013 [P] [US2] Перенести ручные удержания из `Wms/Application/StorageLocations/StorageLocationLockCommandService.cs`. Сохранить изменение операционной ревизии в той же записи, ограничение на активную операционную ячейку, конфликты при удержании другим владельцем и запрет ручного снятия удержания документа.
- [X] T014 [US2] После T011–T013 переключить страницы `Wms.WebApp/Components/Pages/ZonePages/`, `Wms.WebApp/Components/Pages/StorageLocationPages/` и маршрут адресной печати в `Wms.WebApp/Program.cs` на новые операции. Сохранить доступ Administrator, проверку адреса на ТСД из T006 и удалить заменённые сервисы, модели и регистрации из `Wms/Application/DependencyInjection.cs`.
- [ ] T015 [US2] Передать разработчику проверку «Топология и ТСД» в `specs/023-retire-legacy-wms/quickstart.md` и фильтры `StorageLocationAddressTests` и `StorageLocationBatchSafetyTests`. Сверить результат создания диапазона, защиты транзита, конкурирующих удержаний, печати и сканирования.

## Этап 5. US4 — управление учётными записями (P1)

**Самостоятельная проверка** — создать и изменить профиль под Administrator,
проверить бейдж, права и склад пользователя, проверить защиту последнего
активного администратора в конкурентном сценарии.

- [X] T016 [US4] Перенести список, создание и изменение записей из `Wms/Application/Users/ApplicationUserManagementService.cs` и `Wms/Application/Users/ApplicationUserManagementModels.cs`. Операции Identity в `Wms.Infrastructure/Data/` должны сохранить общий scoped-контекст, сериализуемую транзакцию и блокировку проверки последнего активного администратора, проверку необязательного склада по умолчанию и атомарность ролей, состояния доступа и метки сессии.
- [X] T017 [US4] Переключить `Wms.WebApp/Components/Pages/UserPages/Index.razor.cs`, `Wms.WebApp/Components/Pages/UserPages/UserDialog.razor.cs`, DI в `Wms.WebApp/Program.cs` и `Wms.Tests/Identity/UserRoleSafetyTests.cs` на перенесённые операции. Проверить подключение печати бейджа и права Administrator, удалить заменённую регистрацию и файлы управления пользователями из `Wms/Application/Users/`.
- [ ] T018 [US4] Передать разработчику проверку «Пользователи» из `specs/023-retire-legacy-wms/quickstart.md` и фильтр `UserRoleSafetyTests`. Сверить профиль, смену доступа, склад на ТСД, бейдж и результаты тестов конкурентного изменения ролей и метки сессии.

## Этап 6. US3 — выпуск и повторная печать LPN (P1)

**Самостоятельная проверка** — выпустить и найти партию, повторить её запрос
и открыть печать одной этикетки и всей партии. Параллельные независимые
запросы получают уникальные коды.

- [X] T019 [P] [US3] Перенести выдачу из `Wms/Application/LicensePlateNumbers/LicensePlateNumberService.cs` в `Wms.Application/` через `Wms.Application/Commands/CommandExecutor.cs`. Использовать `lpn-label.issue-batch`, существующее хеширование нормализованного количества и партию от 1 до 500 номеров через `Wms.Domain/LicensePlateNumberBatch.cs`. Сохранить партию, SQL-генерируемые коды, квитанцию и одно событие с действительным `LicensePlateNumberId`, идентификатором партии и количеством в одной сессии. Повтор возвращает прежнюю партию, изменённое количество с тем же идентификатором даёт конфликт.
- [X] T020 [P] [US3] Перенести поиск номеров и чтение сохранённых этикеток для печати из `Wms/Application/LicensePlateNumbers/LicensePlateNumberService.cs` в `Wms.Infrastructure/Data/`. Сохранить поиск по коду, страницы выдачи и выбор одной этикетки или партии. Уникальный код из префикса `LPN` и двенадцати цифр по-прежнему назначается последовательностью SQL Server по `Wms.Infrastructure/Data/Configurations/LicensePlateNumberConfiguration.cs`. Печать использует сохранённый код.
- [X] T021 [US3] После T019 и T020 переключить существующие проверки выдачи и конкурентного повтора в `Wms.Tests/Receiving/ReceivingSafetyTests.cs` на текущую команду. В существующей проверке повтора подтвердить один сохранённый результат и одно событие выпуска с ключом квитанции. Сохранить покрытие уникальности независимых партий.
- [X] T022 [US3] После T021 переключить `Wms.WebApp/Components/Pages/LicensePlateNumberPages/Index.razor.cs` и маршрут `/lpn-labels/print/{id}` в `Wms.WebApp/Program.cs`. Сохранить выдачу и поиск для Operator, Manager и Administrator, а HTTP-печать для Operator и Administrator. В повторе использовать исходные количество и идентификатор. Удалить прежний сервис, старый `Wms/Application/Commands/CommandExecutor.cs` и соответствующие регистрации в `Wms/Application/DependencyInjection.cs`.
- [ ] T023 [US3] Передать разработчику сценарий «LPN» из `specs/023-retire-legacy-wms/quickstart.md` и фильтры `Concurrent_lpn_issuance_is_unique_and_duplicate_request_is_once_only` и `CommandExecutorTests`. Сверить результат повторной выдачи, конфликта изменённого запроса и печати под Operator или Administrator.

## Этап 7. US1 — импорт и уведомления 1С (P1)

**Самостоятельная проверка** — выполнить восемь полных импортов и
десять типов уведомлений в тестовом обмене. Для временного сбоя чтения
проверить журнал и успешную повторную отправку после восстановления.

- [ ] T024 [US1] Перенести используемые HTTP-чтения, разбор ошибок, DTO и трассировку импорта из `Wms/Integration/OneS/OneCClient.cs`, `Wms/Integration/OneS/Models/` и `Wms/Common/AppTracing.cs` в `Wms.Integration/OneS/` по мере переключения их потребителей. Переиспользовать HTTP-настройку из `Wms.Integration/OneS/OneCClientConfiguration.cs` и действующую секцию `OneCClient`.
- [ ] T025 [P] [US1] Перенести прикладной импорт направлений доставки, партнёров, складов, подразделений и физических лиц из `Wms/Integration/OneS/Services/Catalog_Склады_Service.cs` и соседних сервисов в `Wms.Application/`, OData-чтения в `Wms.Integration/OneS/`, а их запись в `Wms.Infrastructure/Data/`. Сохранить одиночный и полный импорт, пакетный режим партнёров и действующие правила обновления полей. При смене активности склада сохранить обновление ревизий его ячеек в той же записи, как в `Wms/Application/Warehouses/WarehouseService.cs`.
- [ ] T026 [P] [US1] Перенести импорт упаковок и единиц измерения и номенклатуры из `Wms/Integration/OneS/Services/Catalog_УпаковкиЕдиницыИзмерения_Service.cs` и `Wms/Integration/OneS/Services/Catalog_Номенклатура_Service.cs` через текущие границы Application, Integration и Infrastructure. Сохранить предзагрузку единиц, одиночный и пакетный импорт, очистку пустого артикула, нормализацию веса и объёма с диагностикой и локальный признак учёта сроков. Переключить `Wms.Tests/Receiving/ExpirationTrackingTests.cs` на перенесённую запись SKU.
- [ ] T027 [P] [US1] Перенести чтение регистра из `Wms/Integration/OneS/Services/InformationRegister_ШтрихкодыНоменклатуры_Service.cs` в `Wms.Integration/OneS/` и переиспользовать `Wms.Application/SkuBarcodes/SynchronizeSkuBarcodes.cs` с `Wms.Infrastructure/Data/SkuBarcodeStore.cs`. Один запрос читает весь регистр или все связи SKU под существующей блокировкой до записи. Сохранить правила для корректного пустого списка, ошибок чтения и записи, происхождения связи 1С или WMS.
- [ ] T028 [US1] После T025–T027 перенести `Wms/Integration/OneS/NotifyBackgroundService.cs`, `Wms/Integration/OneS/NotifyChannel.cs` и используемые записи в `Wms.Integration/OneS/`. Оставить очередь в памяти с одним читателем на экземпляр API и областью DI на уведомление. Использовать текущие сценарии синхронизации ордеров после `WmsSettings:ImportDelay`. Логировать ошибку с типом и ключом, повтор запускается новой отправкой.
- [ ] T029 [US1] Переключить восемь `GET …/import` и десять `POST …/notify` из `Wms/Integration/OneS/Endpoints/` в WebApi и зарегистрировать обработчик в `Wms.WebApi/Program.cs`. Сохранить обязательный Manager на ручном импорте, действующий сетевой вход уведомлений, одиночный `Ref_Key` и массив объектов для штрихкодов. Вернуть `200` после постановки в очередь, сохранить HTTP-результаты ручного импорта из `specs/023-retire-legacy-wms/contracts/interfaces.md`. Удалить прежние маршруты и регистрации уведомлений. При изменении внешней границы обновить `.specify/memory/current/integration.md` тем же изменением.
- [ ] T030 [US1] Переключить ручной импорт со страниц каталогов, включая `Wms.WebApp/Components/Pages/StockKeepingUnitPages/Index.razor.cs` и `Wms.WebApp/Components/Pages/SkuBarcodePages/Index.razor.cs`, на новые прикладные операции и их регистрацию в `Wms.WebApp/Program.cs`. Сохранить проверку Manager при запуске. После переключения обоих хостов удалить старые сервисы, реализации записи справочников и их регистрации. Убрать неиспользуемый `ImportDelay` из `Wms.WebApp/appsettings.json` и `Wms.WebApp/appsettings.Development.json`.
- [ ] T031 [US1] Передать разработчику проверки ручного импорта, всех уведомлений и повтора после ошибки из `specs/023-retire-legacy-wms/quickstart.md` и фильтры `ExpirationTrackingTests` и `SkuBarcodeSynchronizationTests`. При фактическом изменении URL разработчик обновляет настройку расширения 1С. Сверить восемь импортов, десять типов уведомлений, массив штрихкодных уведомлений и обновление проекций обоих ордеров.

## Этап 8. Удаление проекта и итоговая приёмка

- [ ] T032 После переключения всех потребителей удалить `Wms/Wms.csproj`, оставшиеся файлы `Wms/` и запись из `Wms.slnx`. Убрать `ProjectReference` из `Wms.WebApp/Wms.WebApp.csproj`, `Wms.WebApi/Wms.WebApi.csproj` и `Wms.Tests/Wms.Tests.csproj`. Проверить отсутствие ссылок на удалённую сборку, устаревшие DI-регистрации, настройки и входы. Сверить проекты публикации в `scripts/publish.ps1`.
- [ ] T033 Обновить фактическую карту проектов и правила композиции в `.specify/memory/architecture.md` и `.specify/memory/current/overview.md`. Отразить действующий аудит и доступ к печати LPN в `.specify/memory/current/receiving.md`, границу и настройку обмена в `.specify/memory/current/integration.md`. Сверить упоминания легаси и формулировки доступа в `.specify/memory/current/identity.md` с действующим кодом. При изменении настроек стенда обновить `.specify/runbooks/staging.md`.
- [ ] T034 После T032 и T033 передать разработчику итоговую сборку, целевые тесты, запуск хостов и сценарии приёмки из `specs/023-retire-legacy-wms/quickstart.md`. Сверить журналирование WebApp и WebApi, доступ на ТСД, печать и живой обмен на актуальной базе без удалённого проекта. Зафиксировать результаты по SC-001–SC-005 и оставшиеся проверки, которые требуют доступного стенда или данных.

## Зависимости и порядок выполнения

```text
T001–T003 → T004/T005 → T006
T006 → US5 → US2 → US4 → US3 → US1 → T032 → T033 → T034
```

Этот порядок поставки выбран в плане. Первым проверяемым результатом после
общей подготовки служит чтение учёта и отчётов по US5. Полная поставка требует
всех пяти сценариев и удаления проекта. Каждый сценарий принимается по
собственной проверке.

| Сценарий | Требования и критерии | Можно выполнять параллельно | Точка соединения |
|---|---|---|---|
| US5 | FR-006, SC-004 | T007 и T008 после общих запросов | T009 переключает DI и страницы |
| US2 | FR-003, SC-002 | T011, T012 и T013 после US5 | T014 переключает Web и печать |
| US4 | FR-005, SC-002 | T016, T017 и T018 идут последовательно | T017 переключает пользователей Identity и их тесты |
| US3 | FR-004, SC-003 | T019 и T020 после US4 | T021 переключает тесты, T022 переключает Web и удаляет старый исполнитель |
| US1 | FR-001, FR-002, SC-001 | T025, T026 и T027 после T024 | T028 собирает диспетчер, T029 и T030 переключают хосты |

FR-007 и SC-005 закрывает итоговый этап T032–T034.

Общие файлы регистрации изменяются последовательно в задачах переключения.
Для каждого этапа завершить переключение, убрать заменённый код и сверить
проверку по quickstart. Итоговый проход повторяет проверки уже без ссылки
на `Wms.csproj`.
