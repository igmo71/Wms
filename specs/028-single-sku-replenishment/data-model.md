# Data Model: Single open replenishment per warehouse and SKU

## ReplenishmentTask

Extend the existing entity and table with `Number` (required string, 13
characters, `yyMMdd-HHmmss`). Task `Id` remains the identity used by commands,
movement recorder references and foreign keys.

| Invariant | Enforcement |
|---|---|
| One open task for `(WarehouseId, StockKeepingUnitId)` | Replace `UX_ReplenishmentTasks_OrderedWarehouseSku` with a filtered unique index `UX_ReplenishmentTasks_OpenWarehouseSku` using `[Status] IN (0, 1)` for `Ordered` and `InProgress`. |
| One number per task, unique among all replenishments | Required format validation, length/format constraint following `PickingAssemblyConfiguration`, and unique `UX_ReplenishmentTasks_Number`. |
| Number generated once | New order receives its number within the command session before it is saved. Updates and state transitions reuse it. |

Map both new index names in `DatabaseObjectNames` and
`CommandExecutionStore.IsKnownConflict` in place of the old ordered-only name.
Number allocation uses the existing transaction-owned application-lock pattern
and invariant-culture date-time format. Start with `OrderedAtUtc.LocalDateTime`,
advance by seconds until unique, including numbers staged in the same EF
session, and fail through the existing command conflict mechanism if allocation
cannot complete. No number is reissued when a task is cancelled or finished.

### State transitions

| Current state | Condition | Result |
|---|---|---|
| No open task | Coverable actual demand | Create one `Ordered` task with number and explicit contributions. |
| `Ordered` | Demand/stock changes before first scan | Update the original quantities and retain its number. Cancel when its order becomes empty. |
| `Ordered` | Accepted first source scan | `InProgress`, assign operator and hold source. |
| `InProgress` | Demand or usable stock changes | Reduce existing live contributions. While still in progress, suppress all successor orders. |
| `InProgress` | No held source and live demand remains | Update existing `RecommendedSourceStorageLocationId` from the current source ranking, without changing frozen order or contribution membership. |
| `InProgress` | Zero live contribution demand and no held source | `Completed`. Commit, then recalculate remaining demand via durable recheck. |
| `Completed` / `Cancelled` | Subsequent actual need | Retain terminal task. Dispatcher can create a different `Ordered` task. |

`CompleteReplenishmentSource` already queues its post-return recheck. If
`ReduceStartedDemand` itself finishes the task within the dispatcher, create the
dedicated durable `replenishment.task.completed` recheck with the completed task
ID as request/resource identity. Its transaction includes the status change.
False/stale source-start requests may roll back their provisional reconciliation.
The pending stock/demand fact recheck still performs the completion. During a
valid completion the old row exits the filtered index before successor creation
is attempted in a new transaction.

## PickingReplenishmentResult

Persist the last task that actually covered a shortage of an assembly's SKU.

| Field | Type / relationship |
|---|---|
| `PickingAssemblyId` | Guid, required FK to `PickingAssembly`, first part of primary key |
| `StockKeepingUnitId` | Guid, required FK to SKU, second part of primary key |
| `ReplenishmentTaskId` | Guid, required FK to the replenishment task that covered the shortage |

Use the composite primary key `(PickingAssemblyId, StockKeepingUnitId)` and
restrict deletion of referenced operational records. The task must have the
same SKU and warehouse as the assembly. Enforce this at the existing
warehouse/SKU transaction boundary. Register `PickingReplenishmentResults`
in `ApplicationDbContext` and its EF configuration, map any named constraint
conflicts as appropriate, and update both existing database-clear scripts to
delete result rows before the referenced tasks and assemblies.

The row is a result reference. Formal `ReplenishmentContribution` rows and
`ReplenishmentTransferAllocation` rows continue to carry only actual ordered
and allocated quantities. The result requires no quantity, reservation or
operator action of its own.

### Record and display lifecycle

1. Immediately before a positive replenishment posting, calculate each active
   assembly's actual shortage for the affected SKU using the shared coverage
   calculation. Calculate it again after the actual posting and its staged
   route allocations, with the same application-local date and input demand
   ordering. Raw shortage is the remaining demand minus usable route and
   shared free Storage coverage, before deducting explicit ordered quantities.
2. Upsert a result for each assembly that changes from positive shortage to
   fully covered. This includes late surplus-only assemblies. An existing row
   changes task only on a later successful transition. Persist in the same
   transaction as stock, transfer and receipt. The existing SKU lock serializes
   competing updates.
3. Use current shortage to determine the visible state. A subsequent shortage
   takes precedence over a prior result. Negative corrections and other facts
   recompute coverage but retain the last successful result reference. A
   covered assembly continues to refer to its own result when another task
   opens for other assemblies.
4. The row survives full picking, refresh and application restart. At closure
   its display data becomes part of the closing snapshot. Cancellation ends
   its active display. Retain the reference with other operational history,
   even if the SKU leaves the plan.

## PickingClosure shortages snapshot

Extend the existing one-to-one `PickingClosure` entity and table, keyed by
`PickingAssemblyId`.

| Field | Type / relationship |
|---|---|
| `ShortagesSnapshotJson` | Required `nvarchar(max)`, valid JSON object, versioned application projection with `Version = 1` and `View` containing the pre-close `PickingReplenishmentsView` data. A successful empty view is represented by empty collections. |
| `ClosedAtUtc` | Existing closure timestamp, also the snapshot time. |

The saved view retains plan/fact work rows and entry display fields,
including SKU code, name and unit, reserved route and eligible free stock,
receiving information, task contribution quantities, deficits and both task
references, including retained result-only SKUs. The existing display rules
derive cards, states, selected numbers, actual shortage count and dialog
quantities from these captured values. Task IDs and numbers in the JSON are
historical values. The existing task/result/transfer records continue to own
their operational relationships.

`ClosePickingAssembly` captures the view before the status change, stock
posting and release of route reservations or holds, using the existing
serializable command session and the same projection as the active read.
The closure constructor accepts the snapshot once, validates the JSON object
and persists it with the existing movements, allocations and command receipt.
Every successful warehouse closure has this value, including a zero fact
closure. Failed commands roll back the snapshot with the closure. Closed
reads use that stored view and the recorded closing timestamp. Replay and
subsequent 1C exchange use the original closure record.

## Migration and existing data

`SingleSkuReplenishment` is the reviewed first migration for the required
task number, format/unique constraints, combined open-task index and result
table. Keep it in the migration chain. Increment 5 adds a separate reviewed
`PickingClosureShortagesSnapshot` migration with the required snapshot column
on `PickingClosures`. Generate it after the new entity mapping is complete.
The developer clears the operational data before applying the feature
migrations; existing closure history needs no conversion. A synthetic empty
snapshot default would misrepresent historical closure, so the required
column has no fabricated backfill or persistent default. Both cleanup scripts
already delete closure rows with their assembly history.
