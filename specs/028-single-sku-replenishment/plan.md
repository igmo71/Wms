# Implementation Plan: Single open replenishment per warehouse and SKU

**Branch**: `028-single-sku-replenishment` | **Date**: 2026-12-22 | **Spec**: [spec.md](spec.md)

## Summary

Use the existing replenishment dispatcher, warehouse/SKU command locks and
durable rechecks to maintain one shared open task. A database constraint will
protect the invariant across concurrent commands. Assign a unique date-time
number when a task is ordered.

Record the last actual replenishment that covered each assembly/SKU shortage
in the same transaction as the transfer. Expose that result and the current
open task through the existing Mobile replenishment reads. Show the current
task for unresolved shortages and retain the green result until assembly
closure. Recommend Reserve sources using existing FEFO priority, with smaller
available SKU balances first when the earliest dates are equal. See
[research](research.md), [data model](data-model.md), and
[Mobile V1 contract](contracts/mobile-v1.md) for the design decisions.

## Technical Context

| Area | Context |
|---|---|
| Language / framework | C# / .NET 10, EF Core 10.0.10, ASP.NET Core, Android MAUI |
| Storage | SQL Server with existing `ApplicationDbContext`, migration chain and command transactions |
| Relevant workflows | Picking start, replenishment dispatch, source scans and transfers, Manager transfer correction, Mobile picking and replenishment |
| Testing | `Wms.Tests` xUnit, disposable SQL Server LocalDB fixtures and manual Mobile verification |
| Performance | Preserve the existing single assembly replenishment request, batch per-assembly/SKU reads and calculate before/after coverage only for positive postings of the affected SKU |
| Scope | Existing Domain, Application, Infrastructure, Contracts, WebApi and Mobile projects and dependencies |

## Constitution Check

| Principle | Before design | After design |
|---|---|---|
| I. WMS owns warehouse inventory | Pass | Actual movement and stock determine coverage. Numbers and result references are WMS operational data. |
| II. One posting path | Pass | Result reference is committed with the original movement and allocations in the existing command session. Retry replays the original receipt. |
| III. Explicit 1C boundary | Pass | Existing WMS picking states and priority drive replenishment. The 1C exchange contract is unaffected. |
| IV. Direct feature-oriented implementation | Pass | Reuse dispatcher, stock and route calculation, task store and Mobile endpoints. One new persistence entity owns the result reference. |
| V. Verification follows material risk | Pass | Focused SQL integration scenarios protect serialization, numbers, atomic coverage results and replay. The developer performs operational and UI verification. |

## Project Structure

### Documentation

```text
specs/028-single-sku-replenishment/
  spec.md
  plan.md
  research.md
  data-model.md
  contracts/mobile-v1.md
  quickstart.md
```

### Source code

| Project / location | Work |
|---|---|
| `Wms.Domain/ReplenishmentTask.cs` | Stable task number and format validation |
| `Wms.Domain/` | Assembly/SKU replenishment result entity |
| `Wms.Application/Replenishment/` | Dispatcher, positive transfer/correction coverage comparison, query view, queue/detail projections and store ports |
| `Wms.Infrastructure/Data/` | Replenishment store, model configuration, migration, number allocation and known constraint conflicts |
| `Wms.Contracts/Mobile/V1/MobileReplenishmentContracts.cs` | Task number and per-SKU references |
| `Wms.WebApi/Mobile/MobileReplenishmentEndpoints.cs` | Map existing read responses |
| `Wms.Mobile/Pages/Picking/` | Shared indicator, shortages cards, retained results, number, dialog |
| `Wms.Mobile/Pages/Replenishment/` | Queue and task card numbers |
| `Wms.Tests/Replenishment/` | Existing lifecycle and posting integration scenarios |

## Implementation Sequence

### Increment 1 - Single open task and numbering (FR-001–008)

1. Change `ReplenishmentDispatcher.ReconcileAsync` to branch on the single open
   task for a warehouse/SKU. Keep the existing demand calculation and ordered
   update/cancel path. For a started task, reduce existing live contributions.
   While its status is `InProgress`, finish reconciliation without creating an
   order. This applies to every caller, including assembly start and recheck.
2. Keep the existing physical source-return sequence in
   `CompleteReplenishmentSource`. When reconciliation itself completes a task
   between source cycles, stage a dedicated `ReplenishmentRecheck` in the same
   successful transaction, using the completed task ID as the fact identity.
   Evaluate a successor only after the terminal state is committed. Receipt
   replay and failed commands follow existing command semantics.
3. Allocate a number when creating a task, using the date-time convention of
   `PickingAssemblyStore.AssignNumberAsync`. Check both persisted and same-session
   staged tasks, because one assembly start may create orders for multiple SKUs.
   Apply the open-task and number constraints, update known conflict mapping,
   and prepare the migration as specified in [data-model.md](data-model.md).
4. Update the existing lifecycle integration scenario that currently asserts a
   parallel waiting order. Exercise residual demand after completion,
   between-source completion, simultaneous recalculation and number collisions.

### Increment 2 - Durable coverage result and read contract (FR-005–014)

1. Extract a focused callable shortage calculation from existing
   `ReplenishmentDispatcher.CalculateCoverage`. Use raw unmet quantities before
   accounting for ordered contributions, for the affected SKU and all active
   assemblies in their existing priority order.
2. In `ConfirmReplenishmentTransfer`, take a before snapshot, perform the
   existing posting and route allocation, and calculate coverage again with
   staged balances and reservations. Persist a result for each assembly that
   transitions from positive actual shortage to zero. Apply the same comparison
   around positive Manager `CorrectReplenishmentTransfer` postings. The result
   upsert participates in the existing transaction and SKU lock.
3. Read the current open task by warehouse/SKU and the retained successful
   result by assembly/SKU in `GetPickingReplenishments`. Preserve its own
   contribution list and `Deficits` meaning. Include result-only SKUs whose
   plan was subsequently removed, with their catalog display fields for the
   shortages page. Add number to queue/detail task views and the Mobile V1
   responses described in [mobile-v1.md](contracts/mobile-v1.md).
4. Verify full and partial surplus, result persistence on replay and rollback,
   successor read semantics, and corrections that cover or reopen a shortage.
   Reuse existing SQL scenarios where they already cover the same warehouse
   risk.

### Increment 3 - Prioritize smaller source balances (FR-015–016)

1. Replace selection of the first recommended Reserve supply in the dispatcher
   with one focused source-ranking operation. Group the eligible availability
   snapshot by cell, compare the earliest usable expiration date first, total
   available quantity of the SKU second in ascending order, then existing
   address and ID. Apply the existing completed-source preference. Use this
   ranking for recommendations independently of the demand coverage algorithm.
2. Maintain the recommendation both for ordered tasks and for in-progress
   tasks that still need another source. Add the narrow domain update of the
   recommended source for an in-progress task between source cycles. Preserve
   the currently held source while a cycle is open.
3. After successful source return, refresh the same task's recommendation from
   its post-release stock state when it remains in progress. Reuse the ranking
   operation and the command session so the next task-detail read can show the
   next source immediately. The command-session location view must account for
   the staged release of the returned hold. Existing rechecks also refresh
   recommendations when availability changes. A task with no eligible source
   has an empty recommendation.
4. Preserve source-scan authorization, stock protection and the FEFO validation
   in `StartReplenishmentSource`. Quantity priority guides the recommendation.
   Verify the existing FEFO safety scenario and run the [manual ranking scenario](quickstart.md#scenario-e---source-recommendation).

This increment can be reviewed and verified independently using the existing
recommended-source fields and Mobile queue/detail response.

### Increment 4 - Mobile display and documentation (FR-008–014)

1. Use the existing `PickingReplenishmentAction` for status selection, number,
   colors, actual coverage and information dialog. Apply the selection and
   rendering rules in [mobile-v1.md](contracts/mobile-v1.md) to SKU, route and
   shortages pages. Keep the badge count based on actual shortage, and make the
   empty-list state depend on displayed cards.
2. Display the task number in the replenishment queue card header and task
   detail, with linked assembly numbers on a separate line in the queue.
3. The developer runs migration, targeted automated verification, builds and
   device validation per [quickstart.md](quickstart.md). Inspect the generated
   migration before application. Once implementation is complete, update the
   owning [inventory](../../.specify/memory/current/inventory.md#replenishment)
   and [clients](../../.specify/memory/current/clients.md#mobile-replenishment)
   sections and the lasting persistence convention in
   [architecture](../../.specify/memory/architecture.md).

The storage migration incorporates the task number, open-task invariant and
coverage-result table in one feature migration. Generate it after both model
changes are ready. Source-level increments can be reviewed in dependency order,
with operational verification after the required schema is available. The
developer clears operational data from the development database ahead of
migration, so the schema is applied to empty replenishment tables.

## Verification Scope

The first-scan lifecycle scenario `First_scan_freezes_contributors_and_successor_uses_actual_surplus`
must reflect the new business rule. Extend it for full surplus, exact result
identity for an assembly that never contributed, and replay. Add the minimum
distinct SQL cases for residual successor after terminal commit, completion by
demand reduction, uniqueness under concurrent/staged orders, and atomic
results from posting/correction. Keep existing stock movement and hold tests.
The [validation guide](quickstart.md) covers the observable outcomes and
developer-owned execution checkpoints.
