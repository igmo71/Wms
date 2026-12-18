# Модель чтения отчёта

Эта функция использует существующие сущности WMS. Новые таблицы, статус инвентаризации или поля для отчёта не нужны. Даты и время источника сохраняются, на экране и в выгрузке отображается локальное время WMS.

## Сохранённые сущности

| Сущность | Ключевые поля и связи |
|---|---|
| InventoryCount | Id, Number, WarehouseId, StorageLocationId, Status (Draft/Posted), Date, CreatedAtUtc/By, UpdatedAtUtc/By, PostedAtUtc/By, RowVersion. Одна ячейка на документ. |
| InventoryCountItem | Id, InventoryCountId, LineNumber, StockKeepingUnitId, ExpirationDate (nullable), ExpectedQuantity, ConfirmedPickQuantity, CountedQuantity (nullable), ExpirationConfirmed, данные авторов. Уникальная группа документ/SKU/срок. |
| StorageLocation | Id, WarehouseId, ZoneId, ParentId, Code, IsFolder, DeletionMark, OperationalRevision, ActiveLock. Zone задаёт функциональный тип и активность. |
| StorageLocationLock | StorageLocationId (PK), OwnerType, OwnerId, Reason, LockedBy и время. |
| StockShortage | WarehouseId, StorageLocationId, StockKeepingUnitId, ExpirationDate, ExpectedQuantity, FoundQuantity, ResolvedAtUtc. Незакрытый спор о количестве. |
| InventoryMovement | Id, RecorderType, RecorderId, RecorderLineNumber, StockKeepingUnitId, ExpirationDate, Quantity, SourceStorageLocationId, DestinationStorageLocationId, PostedAtUtc. |
| WarehouseAuditEvent | StorageLocationId, EventType, OccurredAtUtc, ActorUserId, AfterValuesJson, MovementIdsJson, полный ключ квитанции команды. |
| StockKeepingUnit / пользователь | ID, актуальное имя и код SKU, базовая единица и штрихкоды, имя сотрудника и ID, при необходимости устойчивый fallback. |

Для карточки соотносятся строки движений с RecorderLineNumber. Связь аудита с конкретным InventoryCount определяется точным ID из AfterValuesJson в событиях inventory-count.* по ячейке, не по автору либо торговой позиции.

## Фильтры и результаты

Имена типов ниже отражают проектируемую структуру, не вводят новых хранимых сущностей.

| Модель | Поля |
|---|---|
| InventoryCountReportScope | From/To (DateOnly), WarehouseId nullable, ZoneId nullable, LocationId nullable (папка либо ячейка), UserId nullable, SkuId nullable. Преобразованные FromUtc/ToUtcExclusive на границе запроса. |
| InventoryCountHistoryFilter | Scope, Status nullable, DifferenceFilter (Any/With/Without), OpenDraftsOnly. |
| InventoryCountHistoryRow | Id/Number, WarehouseId/Name, LocationId/Code/ZoneName, Status, CreatedAtUtc, PostedAtUtc, EmployeeId/Name, LineCount, DifferenceLineCount. Для черновика возможны время и сотрудник последнего изменения. |
| InventoryCountHistorySummary | PostedCount, DistinctCountedCells, WithDifferencesCount, WithoutDifferencesCount, WithDifferencesPercent nullable. |
| InventoryCountCoverageFilter | Scope с обязательным WarehouseId, включая только территориальные поля и период; режим All/Counted/Missed. |
| InventoryCountCoverageRow | LocationId/Code, ZoneId/Name, PeriodPostedCount, LastPostedAtUtc/By nullable, DraftId и DraftOpenedAtUtc/LastActionAtUtc/By nullable, активное чужое удержание и список неразрешённых недостач. |
| InventoryCountCoverageSummary | TotalCells, CountedCells, MissedCells, CoveragePercent nullable, время формирования. |
| InventoryCountDiscrepancyRow | SkuId/Name/Code/Unit, ShortageQuantity, SurplusQuantity, NetQuantity, AffectedCellsCount. |
| InventoryCountDiscrepancyDetail | CountId/Number, ItemId/LineNumber, SkuId, ExpirationDate, Unit, WarehouseId/Name, LocationId/Code, PostedAtUtc/By, SignedCorrection. |
| InventoryCountReportDetail | снимок Count со строками по срокам, маршрутные резервы текущего черновика, движения и события аудита, отображаемые имена. |

Постраничный результат истории и сводки имеет TotalRows и список страницы; полная выгрузка возвращает те же проекции без Skip/Take. Изменяемые фильтры не входят в параметры состояния домена.

## Ключевые вычисления

- Разница строки для отчёта = CountedQuantity + ConfirmedPickQuantity − ExpectedQuantity, при отсутствии факта результат null. Расчёт в SQL выполняется по сохраняемым полям. Идентификатор строки используется один раз независимо от числа движений.
- История: отфильтрованный Queryable документов с Any по SKU/расхождению, затем агрегаты по проведённым документам и сортировка/пагинация. Если выбран SKU, DifferenceLineCount и классификация наличия расхождений относятся к этому SKU согласно FR-006.
- Охват: область из текущих физических адресов, считаемых в инвентаризации; группировка проведений по StorageLocationId и отдельный последний posted для всей истории. Если проведений в периоде нет, PeriodPostedCount = 0. Фильтр режима применяется к строкам после подсчёта охвата. Действующие препятствия подгружаются по ключам ячеек одним набором с причиной и состоянием.
- Расхождения: группировка по SKU, ShortageQuantity = сумма абсолютных отрицательных корректировок, SurplusQuantity = сумма положительных, NetQuantity = SurplusQuantity − ShortageQuantity. AffectedCellsCount = число различных LocationId в строках с ненулевой корректировкой.

## Переход состояния черновика

Draft → Posted выполняет действующий операторский путь. Draft → удалённый документ выполняет один общий эффект удаления с двумя строго авторизованными входами (Operator на ТСД, Manager в Web). Posted доступен только для чтения. В записи менеджерского удаления сохраняются CountId, ячейка, актор, время и квитанция. Подтверждение в UI не заменяет проверку роли, удержания и состояния в командной транзакции.
