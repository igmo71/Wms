# Задачи реализации «Инвентаризация в Web»

**Ветка** 026-inventory-count-report

**Входные документы** [spec.md](spec.md), [plan.md](plan.md), [research.md](research.md), [data-model.md](data-model.md), [web-contract](contracts/web-report.md), [quickstart.md](quickstart.md).

Тестовые задачи включены для материального риска менеджерского удаления по конституции WMS. Проверки интерфейса и файлов выполняет разработчик. Номера US соответствуют пяти пользовательским сценариям в спецификации.

## Фаза 1. Подготовка и общие контракты

- [X] T001 Определить общие типы фильтров, проекций, итогов и результатов истории (проекции последующих представлений добавляются в T013 и T017) в Wms.Application/Reports/InventoryCountReportModels.cs по data-model.md.
- [X] T002 Реализовать IInventoryCountReportStore и GetInventoryCountReport в Wms.Application/Reports/IInventoryCountReportStore.cs и Wms.Application/Reports/GetInventoryCountReport.cs с проверками RequireOperatorOrManagerAsync, валидацией параметров и календарным интервалом UTC.
- [X] T003 Реализовать Infrastructure-часть общего отбора, авторизованные данные справочников (склад, зона, дерево адресов, SKU, сотрудники), согласованное многозапросное чтение и регистрацию в Wms.Infrastructure/Data/InventoryCountReportStore.cs и Wms.Infrastructure/Data/DependencyInjection.cs.
- [X] T004 Реализовать общий разбор/формирование URL, отображение и сохранение фильтров истории, включая профильный склад, all и возврат из карточки, в Wms.WebApp/Components/Pages/InventoryCountPages/InventoryCountReportNavigation.cs и компонентах Wms.WebApp/Components/Shared/CellStockAddressFilter.razor и CellStockLocationPicker.razor, сохранив права существующих отчётов.

## Фаза 2. US2 — История и карточка (P1)

**Результат проверки:** поиск по совместимым фильтрам, открытые черновики вне периода, итоги истории, точный отбор расхождений по выбранному SKU и просмотр всех строк документа. SC-003, SC-008, SC-011, SC-012.

- [X] T005 [US2] Реализовать фильтр документов истории с нужными статусами/датами/актёром, условиями Any по SKU/расхождению, быстрым режимом открытых черновиков, итогами проведённых документов до пагинации и устойчивой сортировкой в Wms.Infrastructure/Data/InventoryCountReportStore.cs.
- [X] T006 [US2] Дополнить чтение карточки аудитом с точным InventoryCountId из JSON, движениями RecorderType.InventoryCount, именами участников и данными удержания, сохранив reuse существующего чтения Mobile, в Wms.Infrastructure/Data/InventoryCountQueryService.cs и Wms.Infrastructure/Data/InventoryCountReportStore.cs.
- [X] T007 [US2] Переработать Wms.WebApp/Components/Pages/InventoryCountPages/Index.razor и Index.razor.cs в историю с фильтрами, итогами, пагинацией и навигацией, используя модели T001–T005. Удалить создание/старт инвентаризации из страницы.
- [X] T008 [US2] Переработать Wms.WebApp/Components/Pages/InventoryCountPages/Details.razor и Details.razor.cs в карточку просмотра факта, корректировок, движений, аудита и резервов с возвратом в исходный контекст. Удалить операторские кнопки и методы редактирования/проведения. Удалить бывший Web ListAsync в Wms.Infrastructure/Data/InventoryCountQueryService.cs при отсутствии вызывающих.

## Фаза 3. US3 — Удаление зависшего черновика (P1)

**Результат проверки:** Manager удаляет черновик с освобождением ячейки, Operator в Web не может удалить, Mobile сохраняет операторское удаление; при гонке с проведением сохраняется последовательный результат. SC-004, SC-005.

- [X] T009 [US3] Реализовать DeleteDraftAsManagerAsync с отдельным типом команды и проверкой Manager в Wms.Application/Inventory/Counts/InventoryCountCommandService.cs, сохраняя общее транзакционное тело удаления, блокировку ячейки, квитанцию и аудит.
- [X] T010 [P] [US3] Добавить в Wms.Tests/Inventory/InventorySafetyTests.cs минимальные SQL-сценарии Inventory_count_manager_* для нового входа T009: Manager-only и запрет для Operator, успешное удаление без движения с повтором квитанции, конфликт с проведением и сохранность проведённого факта/удержания. Использовать текущие CountService и fixture без новой тестовой инфраструктуры.
- [X] T011 [US3] Добавить в Wms.WebApp/Components/Pages/InventoryCountPages/Details.razor и Details.razor.cs менеджерское подтверждение удаления, сохранение RequestId для неоднозначного ответа, обновление при конфликте и возврат в историю.
- [X] T012 [US3] Предоставить разработчику команду целевой проверки Inventory_count_manager_* из specs/026-inventory-count-report/quickstart.md и после результата проверить сохранность существующего операторского пути через Wms.WebApi/Mobile/MobileInventoryCountEndpoints.cs. Ручная проверка ТСД входит в T023.

## Фаза 4. US1 — Контроль пересчёта ячеек (P1)

**Результат проверки:** 500 подходящих ячеек, 420 пересчитанных, 80 пропущенных, 84% охвата; повторные инвентаризации, пустые ячейки, актуальные препятствия и полная распечатка. SC-001, SC-002, SC-009, SC-012.

- [X] T013 [US1] Добавить проекции/контракты контроля в Wms.Application/Reports/ и реализовать область действующих ячеек, агрегации проведений в периоде, последний posted без ограничения периода, пакетный отбор черновиков и всех текущих препятствий, итоги и режимы списка в Wms.Infrastructure/Data/InventoryCountReportStore.cs. Сверить критерии с Wms.Application/Inventory/Counts/InventoryCountCommandService.cs и Wms.Infrastructure/Data/InventoryCountStore.cs.
- [X] T014 [US1] Добавить представление «Контроль пересчёта ячеек» с показателями, таблицей, причинами удержаний, черновиками и переключателем режима в Wms.WebApp/Components/Pages/InventoryCountPages/Index.razor, Index.razor.cs и при необходимости отдельном CoverageView.razor. Связать фильтры с общей навигацией.
- [X] T015 [P] [US1] Реализовать A4-рендеринг полного пропущенного списка с параметрами, состояниями, адресным порядком и местом для отметки в Wms.WebApp/Printing/InventoryCountMissedCellsPrintDocument.cs по contracts/web-report.md.
- [X] T016 [US1] Подключить авторизованный print-missed в Wms.WebApp/Program.cs и кнопку печати в Wms.WebApp/Components/Pages/InventoryCountPages/Index.razor. Использовать общий coverage-запрос, режим Missed независимо от страницы, текущий срез и no-store.

## Фаза 5. US4 — Расхождения (P1)

**Результат проверки:** недостача и излишек отдельно, даже при нулевом итоге, точная детализация по срокам, ячейкам, документам, сотруднику и складу. SC-006, SC-007.

- [X] T017 [US4] Добавить проекции/контракты расхождений в Wms.Application/Reports/ и реализовать отбор проведённых строк с ненулевой корректировкой, агрегирование по SKU, distinct ячейкам, пагинацию сводки и чтение её детализации с теми же фильтрами в Wms.Infrastructure/Data/InventoryCountReportStore.cs.
- [X] T018 [US4] Реализовать представление «Расхождения» и раскрытие SKU с детализацией, ссылкой на карточку, возвратом в выбранную строку и сохранением фильтров в Wms.WebApp/Components/Pages/InventoryCountPages/Index.razor, Index.razor.cs и при необходимости DiscrepanciesView.razor.

## Фаза 6. US5 — Excel (P1)

**Результат проверки:** три книги Excel полных выборок, итогов и фильтров, детализация вторым листом для расхождений, корректные числа, даты, пустые результаты и права. SC-010.

- [X] T019 [US5] Добавить ClosedXML 0.105.1 в Wms.WebApp/Wms.WebApp.csproj, реализовать три вида формирования книги (включая типы дат/чисел, текстовые ячейки, сводку и лист детализации) в Wms.WebApp/Reporting/InventoryCountExcel.cs.
- [X] T020 [US5] Обеспечить чтение всего отфильтрованного набора, среза итогов и деталей через те же методы отчёта, независимо от пагинации, в Wms.Application/Reports/GetInventoryCountReport.cs и Wms.Infrastructure/Data/InventoryCountReportStore.cs.
- [X] T021 [US5] Добавить защищённый GET export с типом Excel, именем файла и no-store в Wms.WebApp/Program.cs. Подключить кнопку экспорта для трёх представлений в Wms.WebApp/Components/Pages/InventoryCountPages/Index.razor и общую нормализацию параметров.

## Фаза 7. Итоговая проверка и действующая документация

- [X] T022 Сверить все требования FR-001–023 и SC-001–012, незадействованные кодовые пути, зависимости, возврат и сохранение фильтров, сообщения об ошибках и защиту от устаревших ответов в Wms.WebApp/Components/Pages/InventoryCountPages/ и Wms.Infrastructure/Data/InventoryCountReportStore.cs.
- [X] T023 Передать разработчику команды сборки и проверок из specs/026-inventory-count-report/quickstart.md. Проверить результаты Web, печати, Excel, ТСД и производительность на репрезентативной истории; при необходимости согласовать индекс и разработчиком создаваемую миграцию в Wms.Infrastructure/Data/Configurations/.
- [X] T024 После завершения реализации обновить реализованные правила в .specify/memory/current/clients.md, .specify/memory/current/other-workflows.md и .specify/memory/current/identity.md, а при долговременном изменении технического устройства — .specify/memory/architecture.md. Проверить итоговый diff и зафиксировать завершённый этап.

## Зависимости и стратегия

```text
Фаза 1 → US2: история и карточка → US3: управление черновиком
                               → US1: контроль и печать
                               → US4: расхождения
US1 + US2 + US4 → US5: Excel
Все фазы → итоговая проверка и действующая документация
```

Порядок доставки выбран так, чтобы сначала убрать Web-операции инвентаризации и дать менеджеру карточку с безопасным удалением, затем доставить контроль и печать, сводку и экспорт. Первый рабочий инкремент — US2 и US3, основной результат для руководителя достигается дополнением US1, полный согласованный объём включает US4 и US5.

T010 может готовиться рядом с реализацией T009 по согласованному контракту, а T015 — параллельно с T014 после определения проекции. Изменения в общих файлах запроса/страницы выполняются последовательно. Проверки каждого инкремента выполняются по quickstart без запуска сборок, тестов или приложений агентом без явной просьбы разработчика. Завершённые инкременты фиксируются отдельными коммитами.

## Приёмка

**Дата** 2026-12-19. Пользователь подтвердил завершение приёмки.

- Разработчик подтвердил успешные сборки WebApp после инкрементов и целевые SQL-тесты безопасности менеджерского удаления (Inventory_count_manager_*).
- Пользователь проверил контроль пересчёта и печать, сводку и детализацию расхождений, а также все три выгрузки Excel. Приёмка подтверждена после проверки результатов на рабочих данных.
- Сохранность операторского пути проверена по существующим Mobile-маршрутам и серверным сценариям инвентаризации. Отдельный ручной прогон на устройстве и численные замеры производительности не заявлены как выполненные. По результатам приёмки дополнительных миграций и индексов не потребовалось.
