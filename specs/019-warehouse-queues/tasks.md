# Задачи складских очередей

Основание — [спецификация](spec.md), [план](plan.md), [контракт 1С](contracts/1c-orders.md) и [проверка](quickstart.md).

Задачи расположены по зависимостям. Идентификаторы сохраняются при перестановке и добавлении задач. Запись в 1С включается после проверки соответствующего перехода на тестовой базе. Разработчик выполняет операционные проверки и создает миграции по правилам репозитория.

## Этап 1. Настроить рабочее место и открыть ордер [US1]

- [X] T002 [P] Добавить настройку режима СО по складу и разрешение склада сессии из `ApplicationUser.DefaultWarehouseId` в `Wms.Application/WarehouseQueues/WarehouseQueueWorkspace.cs` и `Wms.WebApp/Program.cs`. Проверять роль при открытии рабочего места.
- [X] T003 [P] Перенести общее преобразование GUID из `Wms/Integration/OneS/OneSDocumentBarcodeCodec.cs` в `Wms.Integration/OneS/OneSDocumentBarcodeCodec.cs` для чтения обоих видов ордеров и печати. Убрать замененное преобразование из `Wms.Integration/OneS/ShippingDocumentBarcodeCodec.cs`, сохранив валидацию мобильных вызовов в `Wms.WebApi/Mobile/MobileReceivingOrderEndpoints.cs` и `Wms.WebApi/Mobile/MobilePickingEndpoints.cs`.
- [X] T023 [P] [US1] Сохранять `Артикул` номенклатуры 1С отдельно от `Code` в действующем импорте SKU. После миграции и синхронизации показывать артикул из каталога WMS в товарных строках карточки.
- [X] T004 [US1] Вывести статус, очередь и строки обоих ордеров из действующих источников в `Wms.Application/WarehouseQueues/GetWarehouseQueueOrders.cs` и `Wms.Infrastructure/Data/WarehouseQueueQueryStore.cs`. Применить проверку рабочего места из T002 и ограничение склада ко всем запросам доски и карточки. Добавить условия FR-008, выборку последних 50 завершенных по виду, поиск по номеру до применения лимита, единицы и вес по FR-013.
- [X] T005 [US1] Добавить навигацию, доски магазина, группировку, сортировку и карточку с товарной таблицей в `Wms.WebApp/Components/Layout/NavMenu.razor` и `Wms.WebApp/Components/Pages/WarehouseQueuePages/Index.razor`. Обновлять открытую доску по FR-012.
- [X] T006 [US1] Подключить обработчик сканов на доске и в карточке. Определять вид ордера по ресурсу, проверять склад и при необходимости импортировать ордер из 1С, включая проведенный расходный ордер, впервые прочитанный после начального статуса.
- [X] T024 [US1] Добавить обзор и фильтр складов по FR-014. Сохранить складской фильтр при открытии карточки кликом и по штрихкоду и при возврате на доску.

## Этап 2. Подготовить монитор и печать [US2, US3]

- [X] T007 [US2] Подготовить печатный лист с реквизитами, плановыми строками с артикулом из T023 и штрихкодом `Ref_Key` в `Wms.WebApp/Printing/WarehouseQueueOrderPrintDocument.cs`.
- [X] T008 [US2] Добавить адресный монитор и ручную печать в `Wms.WebApp/Components/Pages/WarehouseQueuePages/Index.razor` и `Wms.WebApp/Components/Pages/WarehouseQueuePages/Order.razor`.
- [X] T009 [US3] Добавить «Печать бейджа» в `Wms.WebApp/Components/Pages/UserPages/UserDialog.razor` и печатную карточку имени и QR в `Wms.WebApp/Printing/EmployeeBadgePrintDocument.cs`.

## Этап 3. Применить общий обмен 1С в действующей отгрузке

- [X] T010 Выделить общий OData-писатель в `Wms.Integration/OneS/OneSDocumentWriter.cs` и подключить его к `Wms.Integration/OneS/ShippingSourceWriter.cs`. Для обоих видов ордеров отправлять PATCH и POST, возвращать доступные признаки из ответа PATCH и различать `2xx`, HTTP-ошибку и потерю ответа.
- [X] T025 Применить общий [контракт](contracts/1c-orders.md#запись) в `Wms.Application/Picking/ExchangeShippingDocument.cs`. Проверять `Posted` и цель в ответе PATCH, фиксировать отправку POST и его успешный ответ перед локальным подтверждением.
- [X] T026 Применить общий контракт при переводе в `КОтбору` в `Wms.Application/Picking/StartPickingAssembly.cs`. Хранить этапы PATCH и POST на связи сборки с РО.
- [X] T019 Применить тот же контракт в `Wms.Application/Picking/RestoreShippingSourceStatus.cs`. Убрать замененные пути отправки, включая невостребованные методы записи `Wms/Integration/OneS/OneCClient.cs`.

## Этап 4. Взять ордер в работу в магазине [US3]

- [X] T011 [US3] Сохранить намерение, стадии обмена, подтвержденный снимок плана и итог в `Wms.Infrastructure/Data/WarehouseQueueTransitionStore.cs` и `Wms.Infrastructure/Data/ApplicationDbContext.cs`. Обеспечить взаимное исключение по `Ref_Key`, продолжение сохраненной попытки с исходным исполнителем по FR-006 и согласованную запись результата, аудита и квитанции.
- [X] T027 [US3] Реализовать обмен начального перехода в `Wms.Application/WarehouseQueues/WarehouseQueueOrderExchange.cs` и `Wms.Integration/OneS/WarehouseQueueOrderSource.cs`. На имитации 1С проверить стадии и восстановление через действующее хранилище.
- [X] T028 [US3] Подготовить серверную команду `Wms.Application/WarehouseQueues/StartWarehouseQueueOrder.cs`. Проверять роль, режим магазина, актуальные склады сессии и владельца бейджа, начальный статус, версию карточки и существующую связь с адресным процессом WMS.
- [X] T020 Проверить на имитации 1С остановку при `Posted = false`, восстановление после сбоев обмена и защиту от повторной записи в действующей отгрузке WMS и при магазинском взятии в работу. Для СО проверить одну запись аудита при параллельных попытках и отсутствие складских движений.
- [X] T001 [US3] Подтвердить переход рабочего статуса на одном приходном и одном расходном ордере в тестовой 1С по [сценарию проверки](quickstart.md#проверить-взятие-ордеров-в-работу-в-тестовой-1с). Записать результат в [контракт](contracts/1c-orders.md).
- [X] T012 [US3] По результатам T001 подключить магазинское взятие в работу через `Wms.Application/WarehouseQueues/StartWarehouseQueueOrder.cs`. Отразить результат и ошибки в `Wms.WebApp/Components/Pages/WarehouseQueuePages/Order.razor`, обновить проекцию ордера и открыть печать один раз при первом подтверждении.

## Этап 5. Завершить ордер с фактом [US4]

Проверка — оператор сверяет изменения источника, проводит факт по строкам, а причина видна в завершенной карточке и аудите. Отказ 1С оставляет принятую команду доступной для восстановления.

- [X] T014 [P] [US4] Добавить справочник с названием, применимостью и пометкой удаления в `Wms.Domain/WarehouseQueueDiscrepancyReason.cs`, а создание, изменение и пометку — в `Wms.WebApp/Components/Pages/WarehouseQueueReasonPages/Index.razor` и `Wms.Infrastructure/Data/WarehouseQueueReasonStore.cs`.
- [X] T029 [P] [US4] Проверить факт по сверенной версии, исходным номерам строк и действующим причинам в `Wms.Application/WarehouseQueues/ValidateWarehouseQueueCompletion.cs`. Подготовить план, факт и название причины по каждой измененной строке для команды завершения.
- [X] T013 [US4] Проверить в тестовой 1С запись и проведение полного факта приемки сверх плана и частичной отгрузки по [контракту](contracts/1c-orders.md). Зафиксировать состав таблиц по ответу PATCH и результат POST.
- [X] T015 [US4] По итогам T013 сформировать тела завершающего PATCH из исходных строк и проверенного факта в `Wms.Integration/OneS/WarehouseQueueTargetBuilder.cs`, переиспользуя логику `Wms.Integration/OneS/ShippingTargetBuilder.cs` для совместимых правил. Отправить их общим писателем T010 и проверить сохраненные строки и проведение. Причины остаются в WMS.
- [X] T016 [US4] Подключить проверку T029 и запись T015 к `Wms.Application/WarehouseQueues/CompleteWarehouseQueueOrder.cs`. Проверять подтверждение сверки актуального плана и правила упаковок по контракту 1С. Сохранять факт и историческое название причины по исходной строке при подтверждении завершения через `Wms.Infrastructure/Data/WarehouseQueueTransitionStore.cs`. Использовать сохраненные план и факт в карточке, а время подтверждения в порядке завершенных ордеров.
- [X] T017 [US4] Добавить редактирование факта, сверку измененных строк, подтверждение QR и показ результата с причинами и аудитом в `Wms.WebApp/Components/Pages/WarehouseQueuePages/Order.razor`. При фоновом обновлении сохранить введенные правки открытой карточки.

## Этап 6. Посмотреть результаты работы [US5]

Проверка — начало и завершение отображаются за соответствующими сотрудниками в аудите. В отчете только одна запись за завершившим с длительностью ордера.

- [X] T018 [US5] Включить подтвержденные магазинные приемки и отгрузки в `Wms/Application/Reports/EmployeePerformance/EmployeePerformanceReportService.cs` и `Wms.WebApp/Components/Pages/ReportPages/EmployeePerformance/Details.razor`. Показать фактические строки, вес и интервал обработки в соответствии со спецификацией.

## Этап 7. Приёмка

- [X] T030 Проверить и применить миграцию номера цикла СО. По FR-015 проверить возврат ордера из 1С, аудит, повтор старой команды и отчёт по нескольким завершениям одного ордера.
- [X] T021 Обновить реализованные правила в `.specify/memory/current/integration.md`, `.specify/memory/current/identity.md`, `.specify/memory/current/clients.md` и `.specify/memory/current/other-workflows.md`. Описать техническую структуру в `.specify/memory/architecture.md`.
- [X] T022 Провести [сквозную приёмку](quickstart.md#сценарии-приемки-в-wms). Результат принят 2026-12-01.

Переключение магазина с Whs выполняется отдельно по [плану запуска](plan.md#последовательность-работ).
