# Задачи реализации — Диспетчер резервирования отбора

**Ветка** — `030-picking-reservation-dispatch`\
**Документы** — [спецификация](spec.md), [план](plan.md), [технические решения](research.md), [модель](data-model.md), [контракты](contracts/picking.md), [проверка](quickstart.md)

**Формат** — `[ID] [P?] [US?] описание и пути файлов`.
`[P]` отмечает задачи с независимыми файлами внутри текущей фазы.
`[US1]`–`[US6]` соответствуют пользовательским сценариям спецификации.

Пути указаны относительно корня WMS. Новые проверки предназначены для
существенных рисков запасов, событий, повторов и конкуренции согласно
стратегии тестирования проекта. Переиспользовать текущие SQL-фикстуры и
расширять существующие сценарии там, где они защищают тот же инвариант.
Физические команды и транспорт проверяются по обычным рабочим входам.

[AGENTS.md](../../AGENTS.md) определяет ответственность за команды. Разработчик
запускает сборки, автоматические проверки, EF, очистку базы и интерфейсы;
Codex проверяет подготовленные изменения, сгенерированные миграции и
сообщённые результаты. На контрольной точке следующая зависимая фаза ждёт
результата соответствующей проверки. Для этой функции согласована очистка
базы разработки перед применением схемы.

## Фаза 1. Подготовка

**Назначение** — установить фактические границы замены и убедиться, что
исполнение начинается в рабочем дереве функции.

- [x] T001 Сверить текущую ветку и согласованный план, все входы `RecheckAfter`, `ProcessReplenishmentRecheck`, `LockSkusAsync`, изменения `PickingRouteReservation` и существующие рабочие контракты с `Wms.Application/Replenishment/ReplenishmentDispatcher.cs`, `Wms.Infrastructure/Data/ReplenishmentStore.Dispatch.cs`, `Wms.Infrastructure/Data/PickingAssemblyStore.cs`, `Wms.WebApi/Mobile/MobilePickingEndpoints.cs` и `.specify/feature.json`; использовать матрицу публикации `specs/030-picking-reservation-dispatch/research.md`.

## Фаза 2. Основание — очередь, транзакции и начальная схема (этап 1 плана)

**Цель** — заменить очередь подпитки общей очередью с атомарным исполнением,
раздельными состояниями обработчиков и общей блокировкой пары. На этой стадии
единственный обработчик использует существующий алгоритм подпитки; следующий
этап подключает диспетчер резервирования.

### Модель и конфигурация

- [x] T002 [P] Создать `Wms.Domain/WarehouseEvent.cs`, `Wms.Domain/WarehouseEventProcessing.cs`, `Wms.Domain/WarehouseEventCalendar.cs` по `data-model.md` — EventType string (100), SourceCommandType string (100), SourceUserId string (36), обязательный WarehouseId, StockKeepingUnitId Guid? (для класса обеспечения сборок обязательный SKU), ResourceId Guid?, SourceRequestId Guid, OccurredAtUtc DateTimeOffset; обработка с составным ключом EventId/HandlerKey string (80), ProcessedAtUtc DateTimeOffset? (null до успеха), FailedAttempts long (неотрицательное количество), LastError string? (1024), AvailableAtUtc и RowVersion; календарный ключ `expiry`, LastLocalDate DateOnly и RowVersion. Обязательные обработчики фиксируются при публикации.
- [x] T003 [P] Создать `Wms.Domain/PickingSourceSelection.cs` по модели — Id Guid, PickingAssemblyId Guid, UserId string (36), OperationalRevision long, точная группа StorageLocationId/SKU/ExpirationDate DateOnly?, SelectedQuantity decimal(15,3) > 0, ExpectedPhysicalQuantity decimal(15,3) >= 0, SelectedAtUtc и ConsumedAtUtc DateTimeOffset?; неизменяемые условия принятого выбора и безопасное завершение.
- [x] T004 Добавить в `Wms.Domain/PickingAssembly.cs` `RouteRevision` long (начальное значение 0) и `ActiveSelectionId` Guid?, с доменными операциями назначения/инвалидизации выбора и обновления версии маршрута, сохранив существующие рабочие переходы до активации новых сценариев.
- [x] T005 Настроить модель в `Wms.Infrastructure/Data/ApplicationDbContext.cs`, `Wms.Infrastructure/Data/Configurations/WarehouseEventConfiguration.cs`, `WarehouseEventProcessingConfiguration.cs`, `WarehouseEventCalendarConfiguration.cs`, `PickingSourceSelectionConfiguration.cs`, `PickingAssemblyConfiguration.cs` — уникальность факта по EventType/SourceCommandType/SourceUserId/SourceRequestId/WarehouseId/StockKeepingUnitId без исключения null; PK обработок (WarehouseEventId, HandlerKey), FK с каскадом к событию, индекс due с `ProcessedAtUtc IS NULL`, индекс завершений; FK выбора/сборки и ActiveSelectionId Restrict; точность и ограничения количества; OperationalRevision/RouteRevision/ActiveSelectionId concurrency tokens. Зарегистрировать имена ограничений в `Wms.Infrastructure/Data/DatabaseObjectNames.cs`.

### Общая блокировка и публикация

- [x] T006 Выделить общий захват ресурсов `warehouse-stock:{warehouseId:N}:{skuId:N}` в `Wms.Infrastructure/Data/WarehouseScopeLock.cs` из `PickingAssemblyStore.cs` и `ReplenishmentStore.Dispatch.cs`; приобрести упорядоченные пары, затем полный набор ячеек через `InventoryLocationLock.cs`, затем строки сборок в фиксированном порядке. В `Wms.Infrastructure/Data/CommandExecutionStore.cs` и `Wms.Application/Commands/CommandExecutor.cs` позволить повторное использование открытой Serializable-сессии и обработку известных конфликтов, включая SQL 1205 до CommitAsync, с сохранением существующей защиты проведения.
- [x] T007 Перевести складские загрузки старта, отбора, изменения плана, отмены и закрытия в `Wms.Infrastructure/Data/PickingAssemblyStore.cs` (LoadNextReadyStartAsync, LockRouteLocationsAsync, LoadStockChangeAsync, LoadCancellationAsync, LoadAssemblyAsync и LoadWorkAsync), `Wms.Application/Picking/AllocatePickingStart.cs`, `ChangePickingPlan.cs`, `CancelPickingAssembly.cs`, `ClosePickingAssembly.cs` на предварительное определение области, захват всего набора пар/ячеек, затем актуальное чтение и перепроверку области. Не удерживать ряд бизнес-агрегата перед блокировкой пары.
- [x] T008 Перевести `Wms.Infrastructure/Data/ReplenishmentStore.cs` и `Wms.Infrastructure/Data/ReplenishmentStore.Dispatch.cs` на общую блокировку пары перед полным набором рабочих ячеек, включая источник и назначение, и tracked чтение задания; сохранить глобальную блокировку выделения номера после пары. Согласовать порядок с `Wms.Infrastructure/Data/StockAvailabilityStore.cs` и `Wms.Infrastructure/Data/InventoryLocationLock.cs`.
- [x] T009 Реализовать явную публикацию событий с замороженным набором подписчиков в `Wms.Application/WarehouseEvents/WarehouseEventPublisher.cs`, регистрацию затронутой пары и ресурса в `Wms.Application/Commands/CommandExecutor.cs` и обработку накопленной области на `Wms.Infrastructure/Data/CommandExecutionStore.cs` с метаданными CommandReceiptSnapshot. Объединять один логический факт команды/пары, учитывать синхронное завершение только после последнего согласования и отдельное событие продолжения; direct producers используют ту же фабрику на своём DbContext.

### Общая очередь и переход со старой

- [x] T010 Создать `Wms.Application/WarehouseEvents/IWarehouseEventStore.cs` и `Wms.Infrastructure/Data/WarehouseEventStore.cs` — поиск готовой доставки, перехват per-delivery `sp_getapplock` до пары, свежая проверка состояния, условная отсрочка по RowVersion+pending, очистка заголовков только с полностью завершёнными обработками (30 суток с последнего успеха, партии 500); сохранить аудит и квитанции. Настройки интервала ожидания 1 секунда, начального повтора 5 секунд с удвоением до 5 минут и срока хранения валидировать.
- [x] T011 Подготовить SQL-проверки новой очереди в `Wms.Tests/WarehouseEvents/WarehouseEventSafetyTests.cs`, переиспользуя `Wms.Tests/Infrastructure/SqlDatabase.cs`; покрыть две независимые доставки, идемпотентность двух потребителей, условную отсрочку, потерю события при откате исходной команды и безопасную очистку. Проверки фактического сбоя между диспетчерами добавляются после подключения второго диспетчера (T044).
- [x] T012 Реализовать `Wms.Application/WarehouseEvents/ProcessWarehouseEvent.cs` и регистрацию обработчиков с одним стабильным ключом `picking.supply.reconcile` (пока через текущий `ReplenishmentDispatcher`) и системной командой `warehouse.event.<handlerKey>`; должный порядок блокировок, результат через CommandExecutor, аудит по исходному факту, повтор по текущим данным, диагностические поля, нормальная остановка и независимость доставки. В `Wms.WebApi/WarehouseEventBackgroundService.cs`, `Wms.WebApi/Program.cs` и `Wms.Infrastructure/Data/DependencyInjection.cs` зарегистрировать общий фоновый процесс, отсрочку, ежедневную очистку и общий издатель для обоих хостов; заменить `ReplenishmentBackgroundService`.
- [x] T013 Перевести все прежние публикации `RecheckAfter` в `Wms.Application/Picking/{AllocatePickingStart,ChangePickingPlan,CancelPickingAssembly,ClosePickingAssembly,ConfirmPick,ReducePick,ReportPickingShortage}.cs`, `Wms.Application/Receiving/PutAwayReceivingLpn.cs` и `Wms.Application/Replenishment/{StartReplenishmentSource,ConfirmReplenishmentTransfer,CorrectReplenishmentTransfer,CompleteReplenishmentSource,ReplenishmentDispatcher}.cs` на новый механизм. Удалить `Wms.Domain/ReplenishmentRecheck.cs`, `Wms.Infrastructure/Data/Configurations/ReplenishmentRecheckConfiguration.cs`, `Wms.Application/Replenishment/ProcessReplenishmentRecheck.cs`, старые due/load/defer интерфейсы в `ReplenishmentDispatcher.cs`/`ReplenishmentStore.Dispatch.cs` и ссылку на старый факт в `DatabaseObjectNames.cs` и `CommandExecutionStore.cs`. Обновить существующие точки создания/обработки событий в `Wms.Tests/Replenishment/ReplenishmentTestScenario.cs`, `ReplenishmentLifecycleSafetyTests.cs` и `ReplenishmentPostingSafetyTests.cs`.
- [x] T014 Обновить `scripts/clear-wms-operational-data.sql` и `scripts/clear-database-except-identity.sql` для WarehouseEventProcessing/WarehouseEvents/WarehouseEventCalendars и PickingSourceSelections, предварительно очистив ActiveSelectionId для FK выбора. Расширить имеющуюся проверку обслуживания в `Wms.Tests/Receiving/ReceivingSafetyTests.cs` на новые таблицы и ссылку активного выбора, сохраняя предусмотренные справочники, ручные удержания и Identity.

### Контрольная точка схемы (одна миграция)

- [x] T015 Разработчик генерирует миграцию `WarehouseEventReservationDispatch` из `Wms.Infrastructure/Wms.Infrastructure.csproj` со startup-project `Wms.WebApp/Wms.WebApp.csproj` командой из `specs/030-picking-reservation-dispatch/quickstart.md` после готовности всех моделей и конфигураций; передаёт результат для проверки. История предыдущих миграций сохраняется.
- [x] T016 Проверить созданные `Wms.Infrastructure/Data/Migrations/*_WarehouseEventReservationDispatch.cs`, `*_WarehouseEventReservationDispatch.Designer.cs`, `ApplicationDbContextModelSnapshot.cs` на замену старой очереди, согласованные типы, индексы, FK выбора, сохранение ограничения единственной открытой подпитки и совместимость SQL Server 2014/120; при проблеме исправить исходную модель и дождаться новой сгенерированной миграции разработчика.
- [x] T017 Разработчик при остановленных приложениях очищает базу разработки скриптом, соответствующим прежней схеме, либо пересоздаёт свою базу; затем применяет проверенную миграцию командой `dotnet ef database update` из `specs/030-picking-reservation-dispatch/quickstart.md`. Актуальные скрипты в `scripts/` используются для новой схемы.
- [x] T018 Разработчик выполняет проверки `Wms.Tests/WarehouseEvents/`, `Wms.Tests/Replenishment/`, `Wms.Tests/Infrastructure/CommandExecutorTests.cs`, `Maintenance_cleanup` из `Wms.Tests/Receiving/ReceivingSafetyTests.cs` по quickstart; агент разбирает результат и исправляет выявленные дефекты основания до перехода к фазе 3.

**Контрольная точка** — новая очередь сохраняет и обрабатывает факты с
известным поведением текущей подпитки. Старая таблица и старый обработчик
удалены из активной схемы и кода. Миграция проверена и применена разработчиком.

**Результат проверки этапа** — разработчик подтвердил очистку базы и применение
`20261223203236_WarehouseEventReservationDispatch`; 80 из 80 проверок прошли.

## Фаза 3. US-1 — получение товара из общей подпитки (P1, этап 2 плана)

**Цель** — действующая третья сборка получает маршрутный резерв на пригодный
излишек начатой подпитки. Следующая подпитка заказывается на остаток.

**Независимая проверка** — сценарий A в quickstart, сборки 20/30/40,
перемещение первой подпиткой 70, резерв третьей 20, следующая подпитка 20.

- [x] T019 [US1] Подготовить регрессию исходного кейса и риска повторного распределения на базе `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` и `ReplenishmentPostingSafetyTests.cs`: исходные вклады 50, фактическое распределение 70, третий резерв 20, повтор без изменений, последующее задание 20 и корректная зелёная карточка. Использовать текущие рабочие входы тестовой фикстуры.
- [x] T020 [US1] В `Wms.Infrastructure/Data/StockAvailabilityStore.cs`, `PickingAssemblyStore.cs`, `PickingAssemblyQueryStore.cs`, `ReplenishmentStore.cs` и `ReplenishmentStore.Dispatch.cs` исправить пути чтения команды: staged plan/status/entries/резервы/результаты/задания/удержания, Added/Modified/Deleted, точный состав затронутых ячеек до/после и учитываемые commitment/DistinctSkuCount. Использовать текущую сессию и полный lock scope, включая явно затронутые и локально подготовленные ячейки.
- [x] T021 [US1] Ввести `Wms.Application/Picking/PickingDemand.cs` с единым расчётом remaining, committed (включая временно защищённые резервы), pickable, shortage и uncommitted; вынести текущий порядок приоритетов `ReplenishmentDispatcher.Priority` в Picking и использовать `BuildPickingRoute.Execute`/`ExecuteReserved` с действующим FEFO, целой палетой, группами срока и адресами.
- [x] T022 [US1] Активировать отдельную `RouteRevision` в `Wms.Domain/PickingAssembly.cs`, `Wms.Application/Picking/AdjustPickingRouteStock.cs`, `AllocatePickingStart.cs`, `ReportPickingShortage.cs`, `Wms.Infrastructure/Data/PickingAssemblyStore.cs` и остальных изменяющих резервы путях; обновлять версию соответствующего владельца при реальной мутации, включая частичное/полное освобождение и замену, сохраняя рабочую ревизию для жизненного цикла, плана и факта. Защитить агрегат от потерянной записи разных SKU.
- [x] T023 [US1] Реализовать `Wms.Application/Picking/PickingReservationDispatcher.cs` через `AdjustPickingRouteStock.cs` и `BuildPickingRoute.cs`: выделять только необеспеченную потребность по устойчивому порядку приоритетов; сохранять пригодные и временно удерживаемые обязательства, безопасно заменять утратившие пригодность, соблюдать целую палету и продолжать приоритетный проход, пока появляются новые допустимые назначения.
- [x] T024 [US1] Переработать `Wms.Application/Replenishment/ReplenishmentDispatcher.cs` на вход из общих фактического маршрута/закреплённой и необеспеченной потребности; сохранить FEFO при определении планового перемещения с учётом будущего покрытия из свободной комплектации, ограничение доступного Reserve, источник и один открытый заказ. Отдельно исключить виртуальную свободную доступность из фактической недостачи и зелёного результата.
- [x] T025 [US1] Создать `Wms.Application/Picking/PickingSupplyCoordinator.cs`; подключить к `Wms.Application/WarehouseEvents/ProcessWarehouseEvent.cs`, `Wms.Infrastructure/Data/DependencyInjection.cs` общую цепочку резервирование → подпитка и атомарный результат обработчика с общей блокировкой пары. Синхронно согласованная публикация и продолжение завершившейся подпитки следуют правилам очереди.
- [x] T026 [US1] Перевести `Wms.Application/Picking/AllocatePickingStart.cs` на общую цепочку: обеспечить ранее активные сборки по SKU, выделить остаток запускаемой сборке и согласовать всё вместе со staged началом; сохранить порядок выдачи готовых сборок, убрать специальное обходное чтение `starting/startRoute` из `ReplenishmentDispatcher.cs`.
- [x] T027 [US1] Обновить `Wms.Application/Replenishment/StartReplenishmentSource.cs`, `CompleteReplenishmentSource.cs` для предварительного и последующего совместного согласования; сохранять результат допустимого пересчёта при отказе от открытия цикла с результатом «источник не снят», завершать/отменять задания по правилам, новый заказ только после фиксации завершения, с отдельным продолжением. При текущей начатой задаче после возврата обновить рекомендацию пригодного источника.
- [x] T028 [US1] Реализовать разделение погашения исходного вклада и регистрации фактического распределения излишка в `Wms.Domain/ReplenishmentTask.cs`, `ReplenishmentTransfer.cs`, `ReplenishmentTransferAllocation.cs` и `Wms.Application/Replenishment/ConfirmReplenishmentTransfer.cs`; после проведения первоначальные вкладчики получают актуально допустимый вклад, затем все ожидающие сборки получают остаток через общий диспетчер. Распределение в точной группе назначения и пределах прироста доступного запаса/факта шага, один суммарный факт на получателя, включая сборку без вклада. Результат покрытия определяется сравнением фактической недостачи до/после.
- [x] T029 [US1] Подключить `Wms.Application/Replenishment/CorrectReplenishmentTransfer.cs` к согласованию после положительного или отрицательного исправления с сохранением исходного распределения и складской защиты; учесть сборки без вклада, получившие излишек открытого цикла, в `Wms.Infrastructure/Data/PickingAssemblyStore.cs` и `Wms.Application/Picking/CancelPickingAssembly.cs` для ожидания физического возврата.
- [x] T030 [US1] Привести к общему серверному расчёту и согласованной сессии чтения `Wms.Application/Replenishment/GetPickingReplenishments.cs`, `Wms.Application/Picking/{GetPickingWork,GetPickingSku,GetPickingAssembly,GetPickingAssemblies,IPickingAssemblyQueryStore}.cs`, `Wms.Infrastructure/Data/PickingAssemblyQueryStore.cs`; проекции показывают PickableBySku, ShortageBySku, Deficits, собственные вклады, текущие/покрывшие задания; обновить версию `ShortagesSnapshotJson` с двумя ревизиями для очищенной базы.
- [x] T031 [US1] Обновить `Wms.Contracts/Mobile/V1/{MobilePickingContracts,MobileReplenishmentContracts}.cs`, `Wms.WebApi/Mobile/{MobilePickingEndpoints,MobileReplenishmentEndpoints}.cs`, `Wms.Mobile/Services/{PickingAssemblyProcess,ReplenishmentTaskProcess,MobilePickingClient,MobileReplenishmentClient}.cs`, `Wms.Mobile/Pages/Replenishment/ReplenishmentTaskPage.xaml.cs`, `Wms.Mobile/Pages/Picking/{PickingStockSummary,PickingReplenishmentAction}.cs` и `Wms.Mobile/Pages/Picking/{PickingRoutePage,PickingSkuPage,PickingSourcesPage,PickingEntryPage}.xaml.cs` — две ревизии, фактические недостачи без вычитания свободного товара, единая сводка маршрута и подпиток, явный результат скана подпитки без нового цикла. Сохранить статус, номер, зелёный результат и текущую возможность повторов. Для экрана маршрута использовать единую согласованную сводку.
- [x] T032 [US1] Довести регрессии `Wms.Tests/Replenishment/{ReplenishmentLifecycleSafetyTests,ReplenishmentPostingSafetyTests,ReplenishmentTaskStateTests}.cs` и `ReplenishmentTestScenario.cs` до новых контрактов диспетчеров, проверить излишек, новый заказ после завершения, исправление без изменения истории, неоткрытый цикл при актуализации и сохранение фактического покрытия.
- [x] T033 [US1] Разработчик выполняет целевые проверки `Wms.Tests.Replenishment` и проверки старта/маршрута `Wms.Tests.Picking`, сборки API/ТСД и ручной сценарий A из `specs/030-picking-reservation-dispatch/quickstart.md`; агент проверяет результаты и исправляет связанные дефекты.

**Контрольная точка** — резерв третьей сборки создаётся непосредственно при
перемещении, следующий заказ согласован с действительными резервами, чужие
резервы и исходные вклады защищены.

**Результат проверки этапа** — разработчик подтвердил 68 из 68 целевых
автоматических проверок, успешные сборки WebApi и Mobile и прохождение
ручного сценария A. Получатель излишка получает маршрутный резерв.

## Фаза 4. US-2 — появление или освобождение товара (P1, этап 3 плана)

**Цель** — все изменения фактической доступности/потребности вызывают
согласование, включая соседние SKU и операции без складского движения.

**Независимая проверка** — сценарий B из quickstart; размещение, инвентаризация,
освобождение удержания, недостача, смешанная палета и пропущенная смена даты.

- [x] T034 [US2] Подготовить проверки отсутствовавших путей публикации в `Wms.Tests/Inventory/StockAvailabilitySafetyTests.cs`, `InventorySafetyTests.cs`, `InventoryTransferSafetyTests.cs` и `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs`: исчезновение второго SKU с целой палеты, освобождение удержания без перемещения, положительная инвентаризация, свободная часть после отмены. Использовать несколько целевых SQL-сценариев вместо теста каждого однотипного источника.
- [x] T035 [US2] Зарегистрировать область складского изменения до/после движения в `Wms.Application/Inventory/PostInventoryMovement.cs`, `Wms.Infrastructure/Data/StockAvailabilityStore.cs` и `CommandExecutionStore.cs`, а также соответствующих прикладных путях `Wms.Application/Receiving/{CloseReceivingLpn,PutAwayReceivingLpn,CorrectReceivingLpnQuantity,DeleteReceivingLpn,DeleteReceivingOrder}.cs`, `Wms.Application/Inventory/Transfers/TransferInventoryCommands.cs`, `Inventory/CorrectCellStock.cs`. Публиковать один факт для каждого затронутого SKU исходной операции, включая другие SKU источника/назначения, исчезнувшие группы, открытые рекомендации и связанные обязательства.
- [x] T036 [US2] Подключить события без движения в `Wms.Application/Inventory/Counts/InventoryCountCommandService.cs`, `Inventory/ResolveStockShortage.cs`, `Picking/{HoldPickingPallet,ReturnPickingPallet,ChangePickingPlan,ConfirmPick,ReducePick,ReportPickingShortage,CancelPickingAssembly,ClosePickingAssembly}.cs`, `Replenishment/{StartReplenishmentSource,CompleteReplenishmentSource}.cs`; охватить снятие удержания даже при нулевом расхождении, ошибочную недостачу, освобождение резервов, изменённый план/факт и всю область удерживаемых ячеек. События публикуются совместно с исходным фактом; свои изменения общего согласования не вызывают бесконечный повтор.
- [x] T037 [US2] Подключить публикацию изменения пригодности в `Wms.Infrastructure/Data/{StorageLocationLockCommandService,StorageLocationCommandService,ZoneCommandService,WarehouseCatalogStore,StockKeepingUnitCatalogStore,StorageLocationBatchService}.cs`, `Wms.Application/StorageLocations/SetStorageLocationSkuMixing.cs`, `Wms.Application/StockKeepingUnits/SetExpirationTracking.cs` при фактическом влиянии на правила доступности. Захватить затронутые ячейки по порядку, затем изменить метаданные и записать факт в том же SaveChanges; учитываются затронутые пары открытых задач и защищённые количества.
- [x] T038 [US2] Добавить публикацию при изменении приоритета действующих расходных источников в `Wms.Infrastructure/Data/ShippingSourceStore.cs` и `Wms.Application/Picking/SynchronizeShippingSource.cs`, используя фактический переход очереди и SKU текущего плана связанных активных сборок, без HTTP-вызовов под складскими блокировками.
- [x] T039 [US2] Реализовать `Wms.Application/WarehouseEvents/ProcessWarehouseCalendar.cs` и методы `Wms.Infrastructure/Data/WarehouseEventStore.cs` для атомарного сохранения курсора локальной даты и фактов затронутого диапазона сроков (включая пропущенные дни и обратную коррекцию даты); периодически вызывать из `Wms.WebApi/WarehouseEventBackgroundService.cs` независимо от backlog. Использовать TimeProvider, записывать только области изменившейся пригодности.
- [x] T040 [US2] Завершить проверки источников и календаря в `Wms.Tests/WarehouseEvents/WarehouseEventSafetyTests.cs`, `Wms.Tests/Inventory/StockAvailabilitySafetyTests.cs`, `InventorySafetyTests.cs`, `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs`; разработчик выполняет целевые тесты Inventory/Receiving/Replenishment/WarehouseEvents и сценарий B `specs/030-picking-reservation-dispatch/quickstart.md`. Сверить и закрыть все строки матрицы `research.md#publication-matrix`, включая пути изменения доступности без движения.

**Контрольная точка** — покрыты все события доступности и потребности FR-010–012,
включая соседние SKU затронутой ячейки и восстановление пропущенной даты.

**Результат проверки** — разработчик подтвердил 149 из 149 целевых тестов,
сборку WebApi и сценарий B. Проведение инвентаризации без расхождений
запустило пересчёт, пригодный частичный остаток дополнил маршрутный резерв.

## Фаза 5. US-3 — конкуренция при старте и согласовании (P1, проверка этапов 1–3)

**Цель** — исключить повторное выделение и обход приоритета начатых сборок при
конкуренции синхронного старта, резервирования и фонового пересчёта.

**Независимая проверка** — сценарий C из quickstart. Запуск новой сборки при
ожидающем факте сначала обеспечивает ранее активную; две задачи подпитки для
одной пары не появляются.

- [x] T041 [US3] Расширить `Wms.Tests/Picking/PickingAssemblySafetyTests.cs`, `PickingRouteReservationTests.cs` и `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` SQL-сценариями старта при необработанном факте и одновременного запуска/пересчёта/скана подпитки. Защитить фактические количества, приоритет выдачи, индекс единственного задания, общий результат разных SKU одной сборки, закрытие/отмену при конкурентном перевыделении.
- [x] T042 [US3] Сверить и исправить выявленные нарушения порядка блокировок, перечня пары/ячейки/сборки и конфликтов до CommitAsync в `Wms.Infrastructure/Data/WarehouseScopeLock.cs`, `PickingAssemblyStore.cs`, `ReplenishmentStore.cs`, `CommandExecutionStore.cs` и `Wms.Application/Picking/PickingSupplyCoordinator.cs`; подтвердить, что фон и синхронный путь не используют противоположный порядок ресурсов и независимые SKU не блокируют весь склад.
- [x] T043 [US3] Разработчик выполняет SQL-проверки `Wms.Tests.Picking` и `Wms.Tests.Replenishment` для сценария C из `specs/030-picking-reservation-dispatch/quickstart.md`; агент анализирует результат и повторяет исправления/проверку при обнаруженных конфликтных нарушениях.

**Контрольная точка** — общий порядок блокировок и повтор безопасны, включая
разные пары с общей ячейкой или агрегатом сборки.

## Фаза 6. US-4 — восстановление и очистка (P1, проверка этапов 1–3)

**Цель** — совместный пересчёт полностью сохраняется либо полностью
откатывается, отложенная обработка продолжается, удалению подлежат только
завершённые события с истёкшим сроком хранения.

**Независимая проверка** — сценарий D из quickstart, ошибка между диспетчерами,
две доставки, повтор после перезапуска, очистка и исходная квитанция.

- [x] T044 [US4] Расширить `Wms.Tests/WarehouseEvents/WarehouseEventSafetyTests.cs` и `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` проверкой отказа после подготовленных резервов перед подпиткой, повтором по свежему состоянию и сохранением отдельного состояния другой доставки; после успешного исхода проверить фактический резерв, единственный заказ, аудит, квитанцию и отметку завершения.
- [x] T045 [US4] Проверить вместе с интегрированной цепочкой безопасную политику доставки/очистки в `Wms.Application/WarehouseEvents/ProcessWarehouseEvent.cs`, `Wms.Infrastructure/Data/WarehouseEventStore.cs`, `Wms.WebApi/WarehouseEventBackgroundService.cs`; использовать предыдущие тесты T011 и добавить проверку отсутствия самопорождающегося цикла, сохранённого продолжения после завершённой подпитки, удаления только полностью обработанных событий, доступных диагностик и независимости других событий после ошибки.
- [x] T046 [US4] Разработчик выполняет проверки `Wms.Tests.WarehouseEvents`, `Wms.Tests.Infrastructure.CommandExecutorTests` и `Maintenance_cleanup` по сценарию D `specs/030-picking-reservation-dispatch/quickstart.md`; агент проверяет результат и сохранение согласованных 30 суток хранения и безопасного повтора исходного события/команды.

**Контрольная точка** — основные функциональные сценарии резервирования и
общей очереди проверены до изменения рабочего выбора на ТСД.

**Результат проверки сценариев C и D** — разработчик подтвердил 84 из 84
целевых тестов за 84,2 секунды, включая конкуренцию, откат, повтор и очистку.

## Фаза 7. US-5 — рабочий выбор и отдельная ревизия маршрута (P1, этап 4 плана)

**Цель** — свободный товар закрепляется до физического отбора. Разделение
ревизий и серверный выбор защищают начатый отбор от нерелевантного дополнения
маршрута и позднего появления более раннего срока годности.

**Независимая проверка** — сценарий E quickstart. Потребность 10, выбор 5 из
свободной ячейки, прежний резерв заменяется на необходимую величину, подтверждение
после изменения другого SKU сохраняет допустимый выбор.

- [x] T047 [US5] Подготовить минимальные регрессии в `Wms.Tests/Picking/PickingRouteReservationTests.cs`, `PickingRouteSafetyTests.cs` и новом `PickingSourceSelectionSafetyTests.cs`: перемещение владельцем 5 из 10 закреплённых единиц, покрытие части непокрытого плана, чужой резерв защищён, откат не освобождает старый резерв, целая палета, поздний FEFO/дополнительный резерв и повтор выбора/факта.
- [x] T048 [US5] Реализовать хранение выбора в `Wms.Application/Picking/IPickingAssemblyStore.cs`, `Wms.Infrastructure/Data/PickingAssemblyStore.cs` и `Wms.Domain/PickingAssembly.cs`/`PickingSourceSelection.cs`: один `ActiveSelectionId`, прочтение сохранённых условий по квитанции, состояния Active/Consumed/Superseded, инвалидизация при рабочем переходе и конкуренция повторного выбора; не восстанавливать устаревший выбор после успешного повтора запроса.
- [x] T049 [US5] Реализовать `Wms.Application/Picking/SelectPickingSource.cs`, сохраняя read-only `GetPickingSource.cs` и существующую проверку FEFO при новом выборе. Согласовать общий склад/SKU, закрепить собственную и свободную часть до отбора, атомарно освободить избыточную часть прежнего резерва через `AdjustPickingRouteStock.cs`, с безопасным освобождением целой не удерживаемой палеты и повторным выделением остатка. Защитить физическое удержание, подтверждённый факт и резервы других сборок. Сохранить выбранное количество до физического действия и публиковать изменённую область.
- [x] T050 [US5] В `Wms.Application/Picking/HoldPickingPallet.cs` и `ReturnPickingPallet.cs` под общим порядком блокировок закрепить все пригодные группы целой палеты до удержания с безопасной заменой старых резервов, сохранить первоначальные проверки палеты и отдельный возврат; затем использовать `SelectPickingSource` для группы удерживаемой палеты.
- [x] T051 [US5] Перевести `Wms.Application/Picking/ConfirmPick.cs`, `ReportPickingShortage.cs`, `ReducePick.cs` и `AdjustPickingRouteStock.cs` на использование серверного SelectionId и текущей пригодности собственного резерва. Подтверждение потребляет согласованное количество, ранний срок, появившийся после выбора, учитывается при следующем выборе, позднее дополнение оставляет согласованное количество исходной операции. Недостача сверяет ожидаемую физическую группу и исходный порог. Завершение выбора, факт, рабочая ревизия, маршрут и квитанция фиксируются совместно. Удалить прежний путь захвата свободного остатка и замены альтернатив при фактическом подтверждении.
- [x] T052 [US5] Добавить `MobilePickingSelectSourceRequest`/`Response`, `maximumQuantity` в просмотр, обязательный `selectionId` в подтверждение/недостачу в `Wms.Contracts/Mobile/V1/MobilePickingContracts.cs`; новый POST `/source/select` в `Wms.WebApi/Mobile/MobilePickingEndpoints.cs` и отображение сохранённого результата выбора, warehouse/operator проверки и повтор квитанции. `POST /source/scan` сохраняет чтение.
- [x] T053 [US5] Подключить `Wms.Mobile/Services/MobilePickingClient.cs`, `PickingAssemblyProcess.cs`, `Wms.Mobile/Pages/Picking/PickingEntryPage.xaml.cs` и `.xaml` к рабочему выбору, сохраняя ClientRequestId при потере ответа, предварительное выделение Storage и удержание Reserve перед физическим действием, отдельную информационную проверку и предложенное/максимальное количество. Выбор сохраняется при нерелевантном изменении `RouteRevision`, новый выбор проходит актуальную FEFO; устаревший выбор или утрата рабочего права дают обновление. При отказе от действия маршрутный резерв сохраняется.
- [x] T054 [US5] Завершить SQL-регрессии `Wms.Tests/Picking/PickingSourceSelectionSafetyTests.cs`, `PickingRouteReservationTests.cs`, `PickingRouteSafetyTests.cs`, `PickingReturnSafetyTests.cs` и обновить все тестовые вызовы подтверждения/недостачи на обязательный выбор; проверить атомарность, чужие и удержанные резервы, предел суммы резерва, позднюю FEFO, исходный порог недостачи и независимость рабочей ревизии от дополнения другого SKU.
- [x] T055 [US5] Проверить этап целевыми тестами `Wms.Tests.Picking`, сборками API/ТСД и сценарием E `specs/030-picking-reservation-dispatch/quickstart.md`.
  Целевые тесты и сборки WebApi и Mobile прошли. На ТСД подтверждены замена
  резерва при выборе другой ячейки и завершение начатого отбора после обновления
  маршрута.
  Целая палета, поздний FEFO и недостача проверены статически с опорой на
  прошедшие SQL-тесты. После исправления признака доступности группы в списке
  ячеек прошёл 61 из 61 целевого теста отбора.

**Контрольная точка** — рабочий выбор защищён до физического отбора, обычные
резервы свободного товара перемещаются атомарно, подтверждение следует
сохранённому выбору и проверяет его актуальную пригодность.

## Фаза 8. US-6 — актуальная обеспеченность при закрытии (P1, этап 5 плана)

**Цель** — решения о закрытии с недобором относятся к реально просмотренным
менеджером количествам. Закрытие сохраняет неизменяемый актуальный снимок.

**Независимая проверка** — сценарий F quickstart: недостача 10 → размещено 6 →
старое решение отвергнуто, новая проверка показывает доступные 6 и недостачу 4.

- [x] T056 [US6] Подготовить SQL-регрессию изменения доступности после проверки закрытия и до фонового события в `Wms.Tests/Picking/PickingPostingSafetyTests.cs`/`ShippingExchangeSafetyTests.cs`; проверить отклонение старого решения без списания/снимка, актуальную последующую проверку, повтор закрытия/обмена и неизменяемость состоявшегося снимка.
- [x] T057 [US6] Реализовать `Wms.Application/Picking/PreparePickingClosure.cs`, актуализировать `CheckPickingClosure.cs` и `Wms.Application/Replenishment/GetPickingReplenishments.cs` — после проверки источников 1С вне складских блокировок короткая идемпотентная команда согласует оставшиеся SKU; серверная проекция `PickingClosureCoverageRow` с RemainingQuantity/PickableQuantity/ShortageQuantity и устойчивый канонический SHA-256 CoverageHash отображаются при проверке, без виртуальной свободной доступности.
- [x] T058 [US6] Изменить `Wms.Application/Picking/ClosePickingAssembly.cs` и `CloseAndShipPickingAssembly.cs` — ReviewedCoverageHash в запросе и хешах квитанций, финальное согласование и сверка актуальной обеспеченности под общими блокировками, понятный конфликт для прежнего решения без проведения; разрешить закрытие после нового менеджерского подтверждения. Снимок `Wms.Domain/PickingClosure.cs` и `GetPickingReplenishments.CaptureClosureSnapshotAsync` фиксируют новые поля/количества атомарно до списания и освобождения маршрутов. Сохранить проверку источников, существующий обмен и повтор закрытой операции.
- [x] T059 [US6] Перевести `Wms.Contracts/Mobile/V1/MobilePickingContracts.cs`, `Wms.WebApi/Mobile/MobilePickingEndpoints.cs`, `Wms.Mobile/Services/MobilePickingClient.cs` и `PickingAssemblyProcess.cs`, `Wms.Mobile/Pages/Picking/PickingRoutePage.xaml.cs` и `PickingSkuPage.xaml.cs` на POST closure-check с ClientRequestId, новый результат проверки и ReviewedCoverageHash. Полномочия мобильного закрытия остаются действующими, ранее просмотренный результат используется для close.
- [x] T060 [US6] В `Wms.WebApp/Components/Pages/PickingAssemblyPages/Details.razor` и `.razor.cs` показать актуальные количества оставшегося плана, пригодного товара и недостачи. Передавать действительно одобренные менеджером рабочую ревизию и CoverageHash, исключить скрытое принятие повторного CheckAsync; при конфликте показывать свежую проверку и требовать отдельное решение.
- [x] T061 [US6] Завершить проверки `Wms.Tests/Picking/{PickingPostingSafetyTests,ShippingExchangeSafetyTests,PickingAssemblySafetyTests}.cs` и `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` для новой проверки закрытия, расхода, отмены, снимка и повторов, сохранив сценарии существующих полномочий и обмена 1С.
- [x] T062 [US6] Проверить актуализацию закрытия в сценарии F, сохранение снимка в SQL-тестах отбора и подпитки, сборки WebApp, WebApi и Mobile.
  В Web подтверждено отклонение закрытия по прежней сверке. Сборка осталась
  в статусе «Отбор», а после добавления одной упаковки новая сверка показала
  по проволоке остаток плана 3, пригодное количество 2 и недостачу 1.
  По обновлённой сверке сборка закрылась, складской факт проведён, обмен с 1С
  подтверждён. Неизменяемость снимка после изменения остатков и подпиток
  проверена в полном прогоне SQL-тестов.

**Контрольная точка** — на этапе закрытия старое решение о меняющейся
недостаче отвергается, а успешное закрытие сохраняет актуальную историю.

## Фаза 9. Сквозная проверка и действующая документация (заключение этапа 5)

- [x] T063 Проверить сквозное соответствие кода `Wms.Domain/`, `Wms.Application/`, `Wms.Infrastructure/`, `Wms.WebApi/`, `Wms.Contracts/`, `Wms.Mobile/`, `Wms.WebApp/`, `Wms.Tests/` и `scripts/` требованиям `specs/030-picking-reservation-dispatch/spec.md`: убрать оставшиеся активные ссылки на ReplenishmentRechecks/старый фоновый обработчик, дублирующее виртуальное покрытие/выделение свободного количества при подтверждении, проверить сохранение единственного пути проведения и соответствие EF модели проверенной миграции `Wms.Infrastructure/Data/Migrations/ApplicationDbContextModelSnapshot.cs`. Старые зафиксированные миграции оставить историей.
- [x] T064 Принять результаты полного набора `Wms.Tests/Wms.Tests.csproj`, сборок WebApp, WebApi и Mobile и проверок A–F по `specs/030-picking-reservation-dispatch/quickstart.md`.
  Разработчик подтвердил успешный полный прогон и сборки. A и B проверены
  вручную, C и D покрыты SQL-тестами. Основной рабочий путь E подтверждён на ТСД,
  закрытие F — в Web с обменом 1С. Сложные ветки E и сохранение снимка F
  подтверждены автоматическими проверками и просмотром кода.
- [x] T065 Перенести реализованные правила резервирования, остаточной потребности, подпитки, ручного выбора и закрытия в `.specify/memory/current/inventory.md`, рабочие действия и данные экранов в `.specify/memory/current/clients.md`, правила инвентаризации/перемещений в `.specify/memory/current/other-workflows.md`, изменившиеся правила источников приоритетов/закрытия в `.specify/memory/current/integration.md` по фактической реализации. В `.specify/memory/architecture.md` описать действующую очередь, порядок блокировок, самостоятельные ревизии, сохранённый выбор и безопасность повторов. Подробные правила хранятся в одном ответственном документе со ссылками из остальных.
- [x] T066 Сверить все 21 FR и 9 SC по `specs/030-picking-reservation-dispatch/spec.md`, завершить отметки `specs/030-picking-reservation-dispatch/tasks.md`, проверить итоговый `checklists/requirements.md` и отразить фактический статус принятия в `spec.md` после проверки разработчиком. Зафиксировать краткую сводку этапа и оставить согласованную спецификацию как историю решения.

## Зависимости и порядок исполнения

```mermaid
flowchart TD
  S[Фаза 1 — подготовка] --> F[Фаза 2 — общая очередь, блокировки, схема]
  F --> U1[Фаза 3 — US1: резервирование излишка]
  U1 --> U2[Фаза 4 — US2: все события доступности]
  U2 --> U3[Фаза 5 — US3: конкуренция старта]
  U3 --> U4[Фаза 6 — US4: повтор и очистка]
  U4 --> U5[Фаза 7 — US5: рабочий выбор и ревизии]
  U5 --> U6[Фаза 8 — US6: актуальное закрытие]
  U6 --> V[Фаза 9 — сквозная приёмка и документы]
```

| Этап из plan.md | Фазы задач | Граница проверки |
| --- | --- | --- |
| 1. Очередь и транзакционные ресурсы | 1–2 (T001–T018) | Новый механизм очереди, конкуренция, схема, действующая подпитка |
| 2. Согласование резервов и подпиток | 3 (T019–T033) | Основной кейс излишка, синхронный старт и выполнение подпитки, версия маршрута |
| 3. Полное покрытие источников | 4–6 (T034–T046) | События других операций, конкуренция, повторы/очистка совместного обработчика |
| 4. Рабочий выбор и ревизии | 7 (T047–T055) | Предварительный резерв, FEFO, рабочие версии и ТСД |
| 5. Закрытие и приёмка | 8–9 (T056–T066) | Актуальное решение менеджера, история, финальная проверка и документация |

US1 включает синхронный старт (FR-006), так как он необходим для проверки
излишка первой подпитки; US3 проверяет общий защитный инвариант после
подключения источников событий. Для US4 базовая очередь и очистка входят в
основание, а проверка совместного результата и повтора выполняется после
US1–US3. US5 и US6 используют уже готовые резервы и очередь; самостоятельного
параллельного изменения общего алгоритма ими не предусмотрено. Так каждая
пользовательская история имеет конкретную проверку, а зависимые общие пути
изменяются один раз.

### Параллельные возможности

- T002 и T003 работают с различными новыми доменными сущностями; конфигурация
  T005 начинается после обеих и T004.
- На этапах пользовательских сценариев изменения общих `PickingAssemblyStore`,
  `AdjustPickingRouteStock`, `CommandExecutionStore` и `PickingSupplyCoordinator`
  остаются последовательными. Это важнее искусственного разделения по файлам.
- После стабилизации соответствующего прикладного API можно независимо
  подготавливать контрольные сценарии и изменения ТСД/Web, если их файлы
  не пересекаются; в чек-листе такие зависимые задачи оставлены без `[P]`.

### Стратегия реализации

Выполнять по одному из пяти этапов плана за задачу реализации, оставляя
контрольную сводку и ожидая результатов проверок разработчика. Первый полезный
промежуточный результат — US1 после T033; эти сценарии проверяются до расширения
матрицы событий. Для согласованного выпуска функции требуются все шесть
историй, включая рабочий выбор, восстановление и закрытие. После T066
готовность определяется спецификацией и актуальными документами WMS.

## Покрытие требований

| Требования | Основные задачи |
| --- | --- |
| FR-001–004 | T020–T025, T028 |
| FR-005 | T022, T030–T031, T053 |
| FR-006 | T007, T026, T041–T043 |
| FR-007–009 | T027–T029, T031–T033 |
| FR-010–011 | T009, T034–T040 |
| FR-012 | T002, T005, T009–T013, T035–T040, T044 |
| FR-013–015 | T006–T008, T020, T025–T027, T041–T045, T049 |
| FR-016 | T010–T012, T044–T046 |
| FR-017 | T029–T030, T058, T061–T062 |
| FR-018 | T010–T012, T014, T045–T046 |
| FR-019–020 | T003–T005, T022, T047–T055 |
| FR-021 | T056–T062 |

SC-001 проверяется T019/T032–T033, SC-002 T034–T040, SC-003 T041–T043,
SC-004 T030–T033, SC-005 T044–T046, SC-006 T058/T061–T062, SC-007 T011/T045–T046,
SC-008 T047–T055, SC-009 T056–T062. Итоговая проверка всех SC — T064–T066.
