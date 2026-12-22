# Tasks: Single open replenishment per warehouse and SKU

**Input**: [spec.md](spec.md), [plan.md](plan.md), [research.md](research.md),
[data-model.md](data-model.md), [Mobile V1 contract](contracts/mobile-v1.md),
[quickstart.md](quickstart.md)

**Branch**: `028-single-sku-replenishment`

**Execution**: Work in reviewable increments. The developer runs migration
creation/application, database cleanup, builds, tests and manual device
verification. At each operational checkpoint supply the documented command,
wait for the developer's result and review generated migration files before
continuing. The agreed migrations start with empty operational data.

**Tests**: Follow the existing [testing policy](../../.specify/memory/architecture.md#testing-strategy).
Extend the existing replenishment integration scenarios for the material risks
in the plan: duplicate open orders and numbers, lost or premature successor
orders, incorrect stock/result attribution, non-atomic posting and replay.
Extend the closure tests for atomic and immutable snapshot persistence. Source
recommendation ordering and Mobile presentation use the manual scenarios.

**Format**: `[P]` marks independent tasks that can proceed in parallel once
their listed dependencies are complete. `[US1]` through `[US5]` identify the
corresponding user stories. Paths are relative to the repository root. Task
IDs from the first four increments are preserved; their final verification
tasks follow the newly added fifth increment.

## Phase 1 - Setup

- [x] T001 Confirm `.specify/feature.json` points to `specs/028-single-sku-replenishment`, the active branch matches it, and the agreed plan, requirements checklist and existing validation workflow apply. Use the existing solution and dependencies.

## Phase 2 - Shared model and migration foundation

**Checkpoint goal**: Both model changes are represented in one reviewed feature
migration before the SQL integration tests. See [data-model.md](data-model.md).

- [x] T002 [P] Add `Number` to `Wms.Domain/ReplenishmentTask.cs` as a required string, 13 characters, `yyMMdd-HHmmss`. Validate it and assign it only once following `Wms.Domain/PickingAssembly.cs`. In `Wms.Infrastructure/Data/Configurations/ReplenishmentTaskConfiguration.cs` add the required length/format constraint and unique `UX_ReplenishmentTasks_Number`. Replace the ordered-only index with unique `UX_ReplenishmentTasks_OpenWarehouseSku` on `(WarehouseId, StockKeepingUnitId)` using `[Status] IN (0, 1)` for `Ordered` and `InProgress`. Update the index names and known conflict handling in `Wms.Infrastructure/Data/DatabaseObjectNames.cs` and `Wms.Infrastructure/Data/CommandExecutionStore.cs`.
- [x] T003 [P] Add `Wms.Domain/PickingReplenishmentResult.cs` with `PickingAssemblyId` (Guid, required FK to `PickingAssembly`, first part of primary key), `StockKeepingUnitId` (Guid, required FK to SKU, second part of primary key), and `ReplenishmentTaskId` (Guid, required FK to the replenishment task that covered the shortage). Configure the composite primary key `(PickingAssemblyId, StockKeepingUnitId)` and restrict deletion of referenced operational records in `Wms.Infrastructure/Data/Configurations/PickingReplenishmentResultConfiguration.cs`. Register `PickingReplenishmentResults` in `Wms.Infrastructure/Data/ApplicationDbContext.cs`.
- [x] T004 Update `scripts/clear-wms-operational-data.sql` and `scripts/clear-database-except-identity.sql` to remove result rows before the referenced replenishment tasks and picking assemblies. (Depends on T003.)
- [x] T005 Developer checkpoint: generate one migration named `SingleSkuReplenishment` in `Wms.Infrastructure/Data/Migrations/` using the migration-creation command in `specs/028-single-sku-replenishment/quickstart.md`. Wait for the generated files. (Depends on T002 and T003.)
- [x] T006 Review the generated `SingleSkuReplenishment` migration and `Wms.Infrastructure/Data/Migrations/ApplicationDbContextModelSnapshot.cs` against `specs/028-single-sku-replenishment/data-model.md`. Ensure direct schema creation for the cleared database, replacement of the old filtered index, required unique formatted number and correct result keys/deletion behavior. Incorporate necessary corrections before operational application.

## Phase 3 - User Story 1: Consolidate replenishment work (P1)

**Goal**: A warehouse/SKU has at most one open replenishment task across both
statuses, with one stable unique number. The order can grow while waiting and
the started order keeps its fixed membership and ordered quantity.

**Independent test**: Trigger simultaneous starts/rechecks and source scans, and
issue several SKU orders during the same second and within the same command.
Check one open task per warehouse/SKU, distinct numbers, stable IDs and ordered
quantity and contribution membership. Requirements FR-001–004, FR-007–008.

- [x] T007 [US1] Add number allocation to `IReplenishmentDispatchStore` in `Wms.Application/Replenishment/ReplenishmentDispatcher.cs` and implement it in `Wms.Infrastructure/Data/ReplenishmentStore.Dispatch.cs` following `Wms.Infrastructure/Data/PickingAssemblyStore.cs`. Acquire `replenishment-number` after the existing ordered SKU locks, format `OrderedAtUtc.LocalDateTime` invariantly, advance collision candidates by seconds, and check persisted numbers and Added tasks in the same EF session. Return conflicts through existing command handling. Assign the allocated number before staging each new task in the dispatcher.
- [x] T008 [US1] In `Wms.Application/Replenishment/ReplenishmentDispatcher.cs`, replace the parallel-order calculation with a single open-task branch. Reconcile or cancel the `Ordered` task in place using actual demand and coverable Reserve stock. Reduce only live contributions of the `InProgress` task and suppress order creation as long as it remains in progress, including when its last transfer is posted and a source cycle is still open. Keep the existing warehouse/SKU lock scope in the dispatcher and `Wms.Infrastructure/Data/ReplenishmentStore.Dispatch.cs` for starts, source actions and background facts.
- [x] T009 [US1] Update `Wms.Tests/Replenishment/ReplenishmentTaskStateTests.cs` and `Wms.Tests/Replenishment/ReplenishmentPostingSafetyTests.cs` task construction/fixtures for the required number, preserving physical source and posting assertions. Adjust existing constructor call sites in `Wms.Tests/Replenishment/ReplenishmentTestScenario.cs` and `Wms.Tests/Picking/PickingRouteReservationTests.cs` if affected by the store/dispatcher changes.
- [x] T010 [US1] Update the existing `First_scan_freezes_contributors_and_surplus_reconciles_the_next_order` scenario in `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` to expect one open task instead of a parallel waiting order. Exercise post-start late demand, repeated recalculations, source-start conflict and immutable ordered quantity/membership.
- [x] T011 [US1] Extend focused SQL lifecycle coverage in `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` for the distinct material risks of the combined open-task constraint (concurrent order creation and direct conflicting `Ordered`/`InProgress` state), and duplicate numbers when orders are staged together or created concurrently. Confirm different warehouse/SKU keys remain independent and completed/cancelled tasks permit a successor.

**Checkpoint**: Existing start and replenishment commands preserve the combined
open-task invariant and persist correctly numbered orders. Independent SQL
verification can use the reviewed migration. The developer verified this
increment with the replenishment and maintenance-cleanup filter: 17 passed.

## Phase 4 - User Story 2: Use transferred surplus before ordering again (P1)

**Goal**: A successor is ordered only after committed completion and actual
remaining demand is recalculated. The identity of the replenishment that
actually covered a shortage is available to the following picking client story.

**Independent test**: Order 10 units, add a late shortage of 4 and compare
full, partial and zero surplus outcomes. Check the original allocation and
stock history, delayed/replayed rechecks and atomic result persistence.
Requirements FR-005–007, FR-011 and FR-014.

- [x] T012 [US2] In `Wms.Application/Replenishment/ReplenishmentDispatcher.cs`, detect completion through `ReduceStartedDemand` between source cycles and enqueue the durable `replenishment.task.completed` recheck with completed task ID as request/resource identity in the successful command transaction. Return without inserting a successor in that transaction. Verify `Wms.Application/Replenishment/CompleteReplenishmentSource.cs` retains the reconcile, source completion, hold release and durable post-return recheck ordering, so `Wms.Application/Replenishment/ProcessReplenishmentRecheck.cs` issues any residual successor from committed balances, reservations and terminal task state.
- [x] T013 [US2] Extract the raw per-assembly shortage snapshot from `CalculateCoverage` in `Wms.Application/Replenishment/ReplenishmentDispatcher.cs` before subtracting explicit order quantities. Reuse shared priority, FEFO, usable route and free Storage coverage for the affected SKU, keeping a consistent application-local date and input demand order across the before/after comparison. Use tracked stock and location state in `Wms.Infrastructure/Data/StockAvailabilityStore.cs` and `Wms.Infrastructure/Data/ReplenishmentStore.cs` so the after snapshot sees staged destination groups and route allocation, including empty destinations.
- [x] T014 [US2] Add a focused result upsert port in `Wms.Application/Replenishment/IReplenishmentStore.cs` and implement it in `Wms.Infrastructure/Data/ReplenishmentStore.cs` under the existing pair lock and command session. Validate the referenced task has the same SKU and warehouse as the assembly, use the composite assembly/SKU key, and upsert only on positive-to-zero actual shortage transitions. Preserve formal contributions and transfer allocations. Map any new named result constraint conflicts in `Wms.Infrastructure/Data/CommandExecutionStore.cs` where needed.
- [x] T015 [US2] In `Wms.Application/Replenishment/ConfirmReplenishmentTransfer.cs`, take the before snapshot and perform the existing posting plus `Wms.Application/Picking/AdjustPickingRouteStock.cs` allocation, then calculate after coverage and persist qualifying results through T014. Retain the same authoritative movement, balances, turnovers, provenance, recheck, audit and command receipt transaction. (Depends on T013–T014.)
- [x] T016 [US2] Apply the same coverage/result recording around a positive quantity change in `Wms.Application/Replenishment/CorrectReplenishmentTransfer.cs`. Negative corrections and other warehouse facts recompute current shortage and retain the prior result. Preserve correction and transfer history, command replay and stock protection. (Depends on T013–T014.)
- [x] T017 [US2] Extend the existing `First_scan_freezes_contributors_and_successor_uses_actual_surplus` (full/partial/zero surplus) and `Demand_reduction_between_sources_commits_completion_before_successor` cases in `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` with late result identity and zero explicit contribution. Include replay/recheck assertions for no duplicate result row and preservation of actual allocation/free surplus. Extend the existing rollback/replay scenario in `Wms.Tests/Replenishment/ReplenishmentPostingSafetyTests.cs` for atomic result persistence and positive/negative correction behavior where not already protected.

**Checkpoint**: Fully covered late demand produces a durable result and no
successor, residual demand produces only the necessary order, and established
movement/hold/receipt protections still pass. The developer confirmed the
replenishment test suite and WebApi build after the result and read-contract changes.

## Phase 5 - User Story 4: Recommend sources with smaller balances (P2)

**Goal**: Recomputation and source return recommend the smallest available SKU
balance among cells with equal earliest eligible FEFO date, on the same task.

**Independent test**: Use equal-date balances 5, 12 and 20, differing dates and
mixed date groups, then scan another eligible source and return a pallet with
remaining demand. Verify [scenario E](quickstart.md#scenario-e---source-recommendation).
Requirements FR-015–016. This is the separately agreed source-priority increment.

- [x] T018 [US4] In `Wms.Application/Replenishment/ReplenishmentDispatcher.cs`, rank recommendation candidates separately from the demand coverage algorithm. Group eligible Reserve stock by cell, compare earliest available expiration first (unknown last), then ascending total available balance of the target SKU across eligible expiration groups, then stable address/ID. Prefer uncompleted eligible sources for this task, with eligible completed sources as fallback. Use this operation for the ordered task's initial and updated recommendation.
- [x] T019 [US4] In `Wms.Domain/ReplenishmentTask.cs` add the narrow domain update of the existing `RecommendedSourceStorageLocationId` between source cycles while live demand remains. Use it in the active branch of `Wms.Application/Replenishment/ReplenishmentDispatcher.cs` during rechecks, preserving the actual held source throughout an open cycle and clearing the recommendation when no source is eligible.
- [x] T020 [US4] Refresh the same in-progress task's next-source recommendation in `Wms.Application/Replenishment/CompleteReplenishmentSource.cs` after releasing the source hold. Use the existing command session and update the command-session location view in `Wms.Infrastructure/Data/ReplenishmentStore.cs` as needed so the staged hold release is reflected immediately. Retain `Wms.Application/Replenishment/StartReplenishmentSource.cs` eligibility/FEFO checks, with quantity rank advisory. Verify existing FEFO protection and successful alternate eligible scans. (Depends on T018–T019.)

**Checkpoint**: Existing queue/detail source fields show the ranked address on
initial order, refresh and subsequent source selection. A committed source cycle
retains its physical address until return. The developer verified 14
replenishment tests successfully. The device scenario E is included in T033.

## Phase 6 - User Story 3: See the shared replenishment in picking (P2)

**Goal**: Every still-short assembly sees its current open warehouse/SKU task.
Covered cards keep the correct successful task number in green until assembly
closure. The replenisher sees the same number in the queue and task detail.

**Independent test**: View two affected assemblies, including a late assembly
that did not contribute, before and after transfer, task completion and a
successor. Refresh/reopen after full pick and check correct number, icon, actual
shortage count and retained zero-plan result. Requirements FR-008–014.

- [x] T021 [US3] Extend the assembly-specific read port and application view records in `Wms.Application/Replenishment/IReplenishmentStore.cs` and `Wms.Application/Replenishment/GetPickingReplenishments.cs`. Read current open task by warehouse/SKU and covered task by assembly/SKU with separate references (`Id`, `Number`, `Status`), including all retained results and catalog display fields for result-only SKUs. Keep `Tasks` as explicit contribution data, add its task number and preserve `Deficits` after own contributions. Keep current authorization and assembly revision semantics.
- [x] T022 [US3] Implement batched open/result reads and number projection in `Wms.Infrastructure/Data/ReplenishmentStore.cs` for assembly tasks, `ReadQueueAsync` and `ReadTaskAsync`. Propagate the number through `ReplenishmentQueueEntry`, `ReplenishmentTaskDetail` in `Wms.Application/Replenishment/IReplenishmentStore.cs` and `Wms.Application/Replenishment/GetReplenishmentTasks.cs`. Maintain actual contributor assembly numbers and Manager contribution/allocation history. (Integrate with T021.)
- [x] T023 [US3] Add `replenishmentBySku` with nullable current/covered task references, catalog display fields and task numbers to `Wms.Contracts/Mobile/V1/MobileReplenishmentContracts.cs` per `specs/028-single-sku-replenishment/contracts/mobile-v1.md`. Map the existing assembly, queue and task-detail GET responses in `Wms.WebApi/Mobile/MobileReplenishmentEndpoints.cs`. Continue using task GUIDs for commands with no added round trip. (Depends on T021–T022.)
- [x] T024 [US3] Extend existing lifecycle query assertions in `Wms.Tests/Replenishment/ReplenishmentLifecycleSafetyTests.cs` for late surplus-only waiting/covered references, actual shortage versus own ordered quantities, first read after task completion, successor for another assembly and retained result after full picking. Check that the successor does not replace a covered assembly's prior result. (Depends on T021–T022 and T017.)
- [x] T025 [US3] Update `Wms.Mobile/Pages/Picking/PickingReplenishmentAction.cs` to select the current task for actual shortage and the covered result for zero shortage. Use the standard blue, yellow, green and gray icon states with number and accessible description, accurate own quantities and shared-task indication in the existing dialog. Preserve unknown availability and allow green for fully picked SKUs in the shortages presentation. (Depends on T023.)
- [x] T026 [P] [US3] In `Wms.Mobile/Pages/Picking/PickingSkuPage.xaml.cs` and `Wms.Mobile/Pages/Picking/PickingSkuPage.xaml`, render one row per actual shortage or retained result, including an informational result-only SKU absent from the current work plan. Keep green until assembly closure/cancellation, show the selected number beside its icon, remove the gray strike, and base the empty-list message on visible cards and available data. Use current `PickingStockSummary.CountShortages` in `Wms.Mobile/Pages/Picking/PickingStockSummary.cs` for the actual shortage badge and automatic navigation. (Depends on T025.)
- [x] T027 [P] [US3] Integrate the shared indicator into `Wms.Mobile/Pages/Picking/PickingRoutePage.xaml.cs` and `Wms.Mobile/Pages/Picking/PickingRoutePage.xaml`, keeping the existing first-card summary, route revision guard, status dialog and refresh behavior. Show the selected number next to the icon and remove its diagonal overlay. (Depends on T025.)
- [x] T028 [P] [US3] In `Wms.Mobile/Pages/Replenishment/ReplenishmentQueuePage.xaml` and `.xaml.cs`, display the task number in the card header and linked assembly numbers on a separate line below. Show the same number in `Wms.Mobile/Pages/Replenishment/ReplenishmentTaskPage.xaml` and `.xaml.cs` using the existing `Wms.Mobile/Pages/DocumentPageTitle.cs` convention. Preserve task navigation by GUID, source/cycle actions, progress and task priority. (Depends on T023.)

**Checkpoint**: Existing Mobile reads support accurate shared task and covered
result information, and both workplaces display the agreed numbers and states.

## Phase 7 - Increment 4 verification checkpoint

- [x] T029 Extend the existing two-script scenario `Maintenance_cleanup_clears_queue_transitions_and_respects_configuration_scope` in `Wms.Tests/Receiving/ReceivingSafetyTests.cs` with a persisted replenishment result and its referenced task, SKU and assembly. Verify both scripts delete the result and referenced operational rows in the correct order while preserving the original cleanup assertions.
- [x] T031 Developer checkpoint: run the focused replenishment and maintenance-cleanup test commands in `specs/028-single-sku-replenishment/quickstart.md` from the repository root. Review outcomes for T010–T011, T017, T024 and T029 and resolve material regressions. Use the existing disposable SQL Server LocalDB fixtures. Earlier focused story-level verification can run the relevant existing class/method after T006.
- [x] T032 Developer checkpoint: build `Wms.WebApi/Wms.WebApi.csproj` and `Wms.Mobile/Wms.Mobile.csproj` using the commands in `specs/028-single-sku-replenishment/quickstart.md`. Review reported results and resolve build issues.

**Checkpoint**: The developer reported 18 successful focused tests and successful
Web API and Mobile builds. The development database migration and device
acceptance scenarios remain pending.

## Phase 8 - User Story 5: Review shortages of a closed assembly (P2)

**Goal**: Persist the final shortages view as part of warehouse closure and
allow the historical view to be reopened by scanning a linked 1C document.

**Independent test**: Close with a retained green result and a Manager-approved
unresolved shortage, including a late assembly sharing a task without its own
contribution. Change stock and task state, then reopen the closed assembly.
Verify the saved cards, quantities, task number/status, count, read-only
navigation and unchanged closing snapshot across replay. Requirements
FR-017–019 and [scenario F](quickstart.md#scenario-f---historical-shortages-after-closure).

- [x] T037 [US5] Extend `Wms.Domain/PickingClosure.cs` and `Wms.Infrastructure/Data/Configurations/PickingClosureConfiguration.cs` with `ShortagesSnapshotJson` (required `nvarchar(max)`, valid JSON object, versioned application projection with `Version = 1` and `View` containing the pre-close `PickingReplenishmentsView` data). Accept the snapshot in `PickingClosure.Create`, validate it and stage it with the existing closure; a successful empty view is represented by empty collections. Use the existing `ClosedAtUtc` timestamp.
- [x] T038 [US5] Refactor `Wms.Application/Replenishment/GetPickingReplenishments.cs` into one shared live/closure projection calculation; allow it to use the current `ICommandExecutionContext` and one local date. Add the needed session-aware work, contribution, open/covered result and batched demand reads in `Wms.Application/Picking/IPickingAssemblyQueryStore.cs`, `Wms.Application/Replenishment/IReplenishmentStore.cs`, `Wms.Application/Replenishment/ReplenishmentDispatcher.cs`, `Wms.Infrastructure/Data/PickingAssemblyQueryStore.cs`, `Wms.Infrastructure/Data/ReplenishmentStore.cs` and `Wms.Infrastructure/Data/ReplenishmentStore.Dispatch.cs`. Share existing query cores and use session-aware stock/location readers. Preserve actual shortage vs own deficits and the retained result-only SKU semantics.
- [x] T039 [US5] In `Wms.Application/Picking/ClosePickingAssembly.cs`, capture and serialize the versioned projection after successful validations and before `assembly.Close`, shipment movements, or releasing route reservations and pallet holds. Keep all capture reads in the existing serializable command session and preserve warehouse lock order. Pass the snapshot to `PickingClosure.Create`. Resolve affected constructor/DI and fixture call sites in `Wms.Tests/Picking/PickingPostingSafetyTests.cs`, `Wms.Tests/Picking/ShippingExchangeSafetyTests.cs` and elsewhere. Preserve rollback, command replay and exchange-only retry. (Depends on T037–T038.)
- [x] T040 [US5] Developer checkpoint: generate `PickingClosureShortagesSnapshot` in `Wms.Infrastructure/Data/Migrations/` using the command in `specs/028-single-sku-replenishment/quickstart.md`. Review the required JSON column and EF snapshot, retaining `SingleSkuReplenishment`, removing any fabricated historical default and checking that the cleanup scripts already delete closure history. (Depends on T037 and compiling model/call sites.)
- [x] T041 [US5] Add closure snapshot lookup in `Wms.Application/Picking/IPickingAssemblyQueryStore.cs` and `Wms.Infrastructure/Data/PickingAssemblyQueryStore.cs`. In `Wms.Application/Replenishment/GetPickingReplenishments.cs`, support a closed assembly for authorized Operators in the selected warehouse using the saved view, with closed work identity/status/revision and `snapshotAtUtc` from the closure. Read the closed header and snapshot without querying live stock or task state. Keep current owner checking for active assemblies. Expose nullable timestamp in `Wms.Contracts/Mobile/V1/MobileReplenishmentContracts.cs` and `Wms.WebApi/Mobile/MobileReplenishmentEndpoints.cs`; return the established error response for a failed snapshot read. (Depends on T038–T039.)
- [x] T042 [US5] In `Wms.Mobile/Pages/Picking/PickingSkuPage.xaml.cs`, `.xaml`, `PickingSectionBar.xaml.cs`, `PickingSourcesPage.xaml.cs` and the route section bar call site, enable historical `Недостачи` for closed work with the existing scan/resolve flow, load the saved response for closed assemblies and show a closing-state label with timestamp on SKU/shortages. Reuse `PickingReplenishmentAction.cs` and `PickingStockSummary.cs` against saved values, including the badge when navigating via 1C documents. Allow the dialog for authorized viewers, disable route and pick/return/live stock actions on historical cards, preserve 1C section and exchange retry, and distinguish failed read from valid empty snapshot. (Depends on T041.)
- [x] T043 [US5] Extend `Wms.Tests/Picking/PickingPostingSafetyTests.cs` and `Wms.Tests/Picking/ShippingExchangeSafetyTests.cs` for a failed closure with no persisted snapshot, successful retry with a single immutable snapshot, zero-fact closure, and later exchange retry preserving the original snapshot and movement count. Reuse the existing closure and 1C transport fixture in `Wms.Tests/Picking/ShippingExchangeSafetyTests.cs` for a Manager-approved closure with unresolved shared-task demand and a retained covered result, proving saved references, quantities and actual shortage count inputs survive subsequent task/stock changes. Exercise no-explicit-contribution and empty/result-only cases where applicable. (Depends on T039–T041 and T040 for SQL execution.)
- [x] T044 [US5] Developer checkpoint: run the final focused picking, replenishment and maintenance-cleanup tests and build WebApp, WebApi and Mobile using the increment 5 commands in `specs/028-single-sku-replenishment/quickstart.md`. Review results and resolve failures. (Depends on T040–T043.)

**Checkpoint**: Closure snapshot is stored atomically, historical reads are
independent of later warehouse facts, and the closed picking UI is available
through the existing barcode lookup. The focused test run reported one failure
in the new closed-assembly scenario; the test's Operator role fixture was
corrected. The developer confirmed the targeted rerun passed and the rebuild
succeeded. The reviewed snapshot migration is ready for development database
application and manual acceptance.

## Phase 9 - Cross-cutting verification and current-state documentation

- [x] T030 Developer checkpoint: clear operational data in the development database using the cleanup script matching its current schema, or recreate the database. Apply both reviewed feature migrations in `Wms.Infrastructure/Data/Migrations/` using the database-update command in `specs/028-single-sku-replenishment/quickstart.md`. Wait for the result and resolve any issue before application launches. (Depends on T006, T040 and code/model completion.)
- [x] T045 Apply the Mobile acceptance follow-up for FR-008 and FR-020 in `Wms.Mobile/Pages/Replenishment/ReplenishmentTaskPage.xaml.cs`, `.xaml`, `ReplenishmentQueuePage.xaml`, `.xaml.cs`, `ReplenishmentNumberText.cs`, `Wms.Mobile/Pages/DocumentPageTitle.cs`, `Wms.Mobile/Pages/Picking/PickingReplenishmentAction.cs`, `PickingSkuPage.xaml`, `PickingRoutePage.xaml` and `Wms.Mobile/Services/ReplenishmentTaskProcess.cs`, `MobileReplenishmentClient.cs`. Return to the refreshed queue on confirmed completion without a pending command, preserve task detail and retry identity for failures and unfinished work, and emphasize the final four digits of the complete replenishment number in all card and detail views.
- [x] T033 Developer checkpoint: rebuild Mobile after T045, launch using the existing application/device workflow and complete manual scenarios A–F and the Mobile completion and number display follow-up in `specs/028-single-sku-replenishment/quickstart.md`. Verify all numbers, shortage states, green cards, source ranking, alternative FEFO scans, historical snapshot reopening and completion navigation. Record actual results and resolve acceptance issues. (Depends on T030, T044, T045.)
- [x] T034 [P] Update `.specify/memory/current/inventory.md` for the implemented single open task, successor calculation, posting/result, source recommendation and immutable closure snapshot rules, and `.specify/memory/architecture.md` for the changed index, lock order, durable recheck and result/closure persistence conventions. Keep detailed stock rules in the owning current-state section.
- [x] T035 [P] Update `.specify/memory/current/clients.md` for the implemented current/covered replenishment read, shortage card retention/count, color and numbering display, replenishment task/queue source behavior and closed assembly historical view/access and navigation. Retain linked assembly and actual quantity semantics. (Can proceed alongside T034.)
- [x] T036 Check all FR-001–020 and SC-001–011 against the completed feature and `specs/028-single-sku-replenishment/quickstart.md`. Review the final diff, close completed tasks in this file and leave a concise handoff identifying developer verification results and any real remaining blocker. Keep the delivered feature artifacts as decision history.

**Checkpoint**: The developer confirmed operational data was cleared and both
`SingleSkuReplenishment` and `PickingClosureShortagesSnapshot` were applied
successfully. The developer confirmed automatic return to the replenishment
queue on completion; the number emphasis was adjusted to 30 percent after UI
feedback. After integration of the master picking-card performance changes,
the developer confirmed a successful Mobile build and correct behavior on the
TSD and accepted feature 028 as a whole. Individual manual scenario results
were not separately reported. The lasting rules are recorded in the current
inventory, clients and architecture documentation.

## Dependencies and execution order

| Phase / story | Depends on | Output and verification |
|---|---|---|
| Setup | Agreed branch/specification | Current feature context |
| Foundation | Setup | Initial model and reviewed migration |
| US1 | Foundation | Open-task invariant, number, core lifecycle assertions |
| US2 | US1 | Committed successor/recheck behavior, durable result, stock safety assertions |
| US4 | US1 and US2 dispatcher changes | Advisory source ranking and immediate next-source recommendation |
| US3 | US1 numbers, US2 result records, US4 recommendation changes for integrated delivery | Mobile read projections and all agreed screens |
| US5 | US2 result records, US3 read/display | Closing projection, second migration, closed historical reads, tests and Mobile review |
| Cross-cutting | All five stories | Developer migrations, tests/builds/manual acceptance and current-state documentation |

The two P1 stories form the minimum operational increment. US4 and US3 have
equal priority. The planned sequence places source recommendation before final
Mobile integration for an independent review of its dispatcher changes. US3
does not logically depend on the ranking rule, but both phases touch shared
replenishment projections so the recommended execution order avoids overlapping
edits. Deliver all five stories for feature 028. US5 follows the verified
fourth increment; T030 and final acceptance follow schema and code completion.

### Parallel work examples

| Tasks | Opportunity |
|---|---|
| T002, T003 | Task number/index model and result entity/configuration are distinct files. Review both before migration creation. |
| US1, US2 | Sequential, as both change `ReplenishmentDispatcher` and lifecycle tests. |
| US4 | Execute as a separate reviewable increment after the dispatcher core, then run its targeted validation. |
| T026, T027, T028 | Once contract and shared action changes are complete, SKU/shortages, route and replenisher screens can be implemented in separate files. |
| T037, T038 | Closure storage mapping and shared projection extraction can proceed independently. |
| T034, T035 | Inventory/architecture and clients documentation have separate owners after verification. |

## Implementation strategy

1. Prepare the foundational schema changes and reviewed migration with the
   developer's migration-creation checkpoint.
2. Deliver US1 and US2 as the operational MVP, verifying concurrency and
   actual stock results with the existing SQL safety suites.
3. Implement and independently verify the smaller-balance source recommendation
   (US4), followed by the shared picking information and notification (US3).
4. Implement the closed assembly snapshot (US5) with its second migration,
   final focused tests and historical viewing UI.
5. Perform the agreed clean-data migration and developer validation, finish
   current-state documentation, and review the complete feature against its
   specification.
