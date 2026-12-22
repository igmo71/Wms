# Research: Single open replenishment per warehouse and SKU

## Replenishment lifecycle and concurrency

**Decision**: Make `ReplenishmentDispatcher.ReconcileAsync` enforce the rule
for every reconciliation cause. Protect it using the existing transaction-owned
warehouse/SKU application locks and a filtered unique index that covers both
open statuses. When a reconciliation changes a task to `Completed`, enqueue a
follow-up reconciliation and create any successor in a later committed command.

**Rationale**: `AllocatePickingStart` and `ProcessReplenishmentRecheck` already
acquire SKU locks. The source-start, transfer, return and correction loaders
in `ReplenishmentStore.LockTaskScopeAsync` acquire the same scope before loading
the task. The dispatcher currently reduces active contributions and then orders
the residual shortage into another waiting task. The domain can also finish a
started task by reducing demand when no source cycle is open.
`CompleteReplenishmentSource` already reconciles, completes the source, releases
its hold and stages a recheck atomically. A committed terminal state allows the
next calculation to use the released pallet and avoids depending on the order
of EF inserts and updates against the new unique index.

**Alternatives considered**: A check only on picking start would leave the
stock-fact dispatcher and direct reconciliations able to issue duplicate work.
Enlarging the started task would change the already frozen quantities and
membership. Both conflict with the specification.

## Unique date-time task numbers

**Decision**: Follow the assembly numbering convention for replenishment tasks
with an independent global number namespace. Use a transaction-owned
`replenishment-number` application lock and a database unique index.

**Rationale**: `PickingAssemblyStore.AssignNumberAsync` formats local date/time
as `yyMMdd-HHmmss` and advances the candidate by one second on collision. A
single assembly allocation may stage multiple replenishment tasks before saving,
so the number check must include the tracked Added tasks as well as persisted
rows. Allocate all needed SKU locks in the existing deterministic order before
the number lock. No other path takes these locks in reverse order.

**Alternatives considered**: A derived timestamp without persisted identity
would collide for tasks created in the same second. A sequence would change the
agreed number format.

## Durable green result

**Decision**: Persist one last successful replenishment task reference per
assembly/SKU. Detect a positive-to-zero actual shortage transition using the
existing shared coverage calculation immediately before and after each
positive replenishment transfer or positive transfer correction, inside its
serializable command session.

**Rationale**: The dispatcher already calculates actual shortage from confirmed
facts, usable reserved route and a priority-ordered shared free Storage pool.
The raw `CalculateCoverage.Needs` result precedes any adjustment for ordered
contributions. `ConfirmReplenishmentTransfer` calls the authoritative posting
handler and `AdjustPickingRouteStock.AllocateReplenishmentAsync`. The latter
allocates to original live contributors and leaves surplus free.
`StockAvailabilityStore.ReadSkusAsync(ApplicationDbContext, ...)` reads tracked
local balances, reservations and holds, including changes staged in the same
transaction. The after snapshot must also use the actual newly affected Storage
location and staged route allocation, including an initially empty destination.
Positive transfer corrections use the same posting handler and can resolve a
shortage. Using one application-local date and the same demand priority for both
snapshots provides event-specific attribution without introducing a second
inventory model. Return and negative corrections remain covered by normal
shortage recomputation, with dynamic shortage taking precedence in the UI.

**Alternatives considered**: Deriving the result from the latest completed
warehouse/SKU task on every read would incorrectly attribute a successor to
already covered assemblies. Recording the result in the client would miss
operators who open the page after the transfer. Using formal contributions or
transfer allocations to represent late waiting assemblies would change the
agreed distribution and reservation history. A delayed recheck can see later
stock events, losing the causal relationship to the transfer that covered a
shortage.

## Source recommendation and stock consolidation

**Decision**: Recommend eligible Reserve cells by the earliest available
expiration date and then by ascending total available balance of the target SKU
in the cell. Quantity sorting is a recommendation. `StartReplenishmentSource`
continues to validate the existing source eligibility and FEFO rules when an
operator scans a different cell.

**Rationale**: `ReplenishmentDispatcher.CalculateCoverage` currently sorts
individual stock groups by FEFO, zone and `ThenByDescending(x => x.Quantity)`.
It chooses the recommendation from the first Reserve group. Grouping by cell
and summing available quantities across eligible expiration groups reflects the
balance the worker can actually consolidate. Rank the recommendation with its
own cell-based ordering so the existing demand and shared Storage coverage
calculation continues to govern quantities and result attribution.

`ReplenishmentTask.CompleteSource` clears the source recommendation. The
replenishment task detail reads the stored recommendation immediately after
the command, and the task can remain in progress between cycles. Refresh the
recommendation for that state after releasing the source hold, and on later
reconciliation. Prefer eligible sources that have not yet completed a cycle in
this task, falling back to eligible previously completed sources when there is
no alternative, consistent with the existing FEFO source-scan rule. The current
source remains the one physically held during the active cycle.

**Alternatives considered**: Reversing the global stock group sort would also
change the demand/stock coverage calculation. Strictly rejecting a larger
source with the same eligible date would remove the replenisher's ability to
choose a feasible alternative in the aisle. The agreed improvement concerns
which source the system recommends.

## Read contract and display

**Decision**: Extend existing Mobile V1 read projections with the current open
task and retained result as separate task references. Preserve the assembly's
existing explicit quantities as their own data.

**Rationale**: `GetPickingReplenishments` currently reads contributor tasks only.
Its `Deficits` subtracts outstanding explicit contributions, whereas
`PickingStockSummary` calculates current shortage from plan, fact, usable route
and free Storage stock. The task shown for an unresolved shortage has to be
independent of an explicit quantity. The successful result must be read for the
whole assembly, including fully picked SKUs. `PickingAssemblyQueryStore.GetWorkAsync`
returns the union of plan and positive fact SKUs, so a SKU removed from both
still needs a small display projection for its retained green card.

**Alternatives considered**: Combining shared tasks into the assembly's existing
`Tasks` would make its ordered quantities inaccurate and interfere with Web
history and cancellation semantics. A second polling request would add traffic
and increase opportunities for inconsistent status.

## Historical shortages at assembly closure

**Decision**: Capture the existing picking replenishment projection during
`ClosePickingAssembly`, then persist its versioned JSON with the existing
`PickingClosure` record. Reuse the assembly replenishments GET for the closed
branch with a snapshot timestamp and the closed assembly identity/revision.

**Rationale**: `PickingClosure` already records the accepted warehouse fact
and reviewed source data in the closing transaction. Plan/fact entries and
the last covering replenishment reference survive closure, but live route
reservations and needs are released, task status and contribution quantities
continue changing, and a late waiting picker can have no contribution to its
shared task. The complete display inputs must be captured before these
changes. Extract the existing live projection calculation so both reads use
it. For closure, reuse the command session for work, stock, locations,
contributions, open/covered references and shared demand. Serializable reads
provide one consistent view relative to other warehouse commands. Pass the
same local date to route/shelf calculations and the work projection. Capture
before changing status or releasing any reservation or hold. The normal
command conflict/rollback and receipt handling protect closure and persistence.

The Mobile barcode resolver locates an attached assembly from its 1C source
link and already opens a closed assembly by scanning that source. The Mobile
operator work query already permits viewing closed work, regardless of the
former responsible employee. Extend the replenishment query's closed branch
with the same access and warehouse checks. The saved projection has sufficient
data for the existing shortage and indicator rules, including green while a
task was still active and yellow without own contributions. Reusing the
existing rendering inputs also preserves the shortage badge calculation.
The client distinguishes closing data by its timestamp and enables only
view actions on historical cards. The current 1C exchange UI remains driven
by the assembly overview.

**Alternatives considered**: Reconstructing the view from history on demand
cannot recover precise live availability or shared waiting-task identity at
closure. Capturing on the TSD would depend on its last refresh and would miss
Manager closures. A separate history table for card rows would duplicate the
one closure record and add relationships for a single immutable read payload.

All material implementation choices above are resolved. The feature uses the
existing projects, stock calculations, command receipt system and Mobile V1
transport.
