# Implementation Validation: Single open replenishment per warehouse and SKU

The developer executes commands from the repository root on Windows with .NET
10 and SQL Server LocalDB available. Follow the existing local database and
application configuration. The agent reviews the generated migration and the
developer's reported results.

## Schema and build checkpoints

The first migration `SingleSkuReplenishment` has been generated and reviewed
for the task number, combined open-task index and result table. After the
increment 5 closure snapshot entity/model changes are ready, generate the
second migration:

```powershell
dotnet ef migrations add PickingClosureShortagesSnapshot --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj
```

Review the second migration and EF snapshot for the required closure snapshot
column, and confirm the first migration's schema remains intact, as described in
[data-model.md](data-model.md#migration-and-existing-data). The developer
clears the operational data in the development database before applying the
feature migrations. Use the existing cleanup script version matching the pre-migration
schema or recreate the development database. The updated scripts target the
schema with the new result table. When the reviewed migration is ready, apply
it to the configured development database and run the relevant automated scenarios:

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj
dotnet test Wms.Tests/Wms.Tests.csproj --filter "FullyQualifiedName~Wms.Tests.Replenishment"
```

Check that the tests cover the existing movement/hold and receipt protections,
the one-open-task index under concurrent creation, distinct numbers even for
tasks staged together, completion followed by recalculation, coverage-result
atomicity and replay. Test database fixtures apply the same reviewed migration.
The new history relationship also affects the existing clear scripts. Extend
one existing maintenance cleanup scenario to exercise it if needed and run
the focused maintenance tests:

```powershell
dotnet test Wms.Tests/Wms.Tests.csproj --filter "FullyQualifiedName~Maintenance_cleanup"
```

After Mobile and endpoint changes, build the existing clients and server:

```powershell
dotnet build Wms.WebApi/Wms.WebApi.csproj
dotnet build Wms.Mobile/Wms.Mobile.csproj
```

Use the existing IDE launch configuration for the Web and API applications and
the normal Mobile Debug/device workflow. The following actions are manual
acceptance scenarios, using test warehouse data and authorized users.

## Scenario A - Ordered and active replenishment

1. Seed an eligible Reserve group with at least 20 units of one SKU, and no
   usable stock in Storage. Choose quantities and cells that avoid whole-pallet
   direct picking. Start a picking assembly A for 10 units. Confirm one ordered
   replenishment with number N1, 10 units and a blue icon on `Недостачи`.
2. Start assembly B for 4 units before the first source scan. Confirm N1 grows
   to 14 units and both pickers see N1. The replenisher sees N1 in the queue
   header, linked assembly numbers below, and N1 again in the task detail.
3. Start N1 by scanning its source. Start another assembly C for the same SKU
   in the same warehouse. Confirm N1 stays at 14 units and C sees N1 in yellow
   even with its own ordered quantity zero. A second replenisher receives no
   independent open task for that warehouse/SKU.
4. Repeat concurrent stock-fact/recheck and picking-start requests. Confirm the
   single open task remains. Other SKUs and warehouses can have their own tasks,
   each with unique numbers even when created during the same second.

## Scenario B - Full surplus and retained notification

1. Use a fresh SKU with the initial task ordered for 10 units, start it, and add
   a late assembly with a shortage of 4 units. Keep the late assembly's picking
   page closed throughout the transfer.
2. Transfer 14 units to eligible Storage, refresh the first picker's shortages
   while its source pallet is held. When available stock covers its remaining
   pick, its card is green with N1. No second task is issued while the pallet
   is held.
3. Complete the source cycle, then open the late assembly's shortages page for
   the first time since the task began. Confirm its green result shows N1 and
   its own contribution remains absent. There is no successor order for the
   two assemblies. Confirm the free surplus was available under the ordinary
   stock protection rules. The replenisher automatically returns from the
   completed task to the refreshed queue, with N1 gone from that queue.
4. Pick all units of the SKU in the late assembly. Return to `Недостачи`,
   refresh and reopen the app. Confirm the green card and N1 remain with an
   actual shortage count of zero. Closing the assembly saves its final view
   for the historical review in scenario F.

## Scenario C - Residual shortage and new task number

1. Repeat Scenario B with a transfer of 12 units and sufficient eligible Reserve
   stock for the remaining demand. While N1 is still active, the initial
   assembly is green and the late shortage remains yellow with N1, including
   after the transfer and before return.
2. After source return and normal recheck, confirm N2 is ordered for 2 units.
   The still-short assembly shows N2 in blue. The covered assembly's card
   continues to show N1 in green. If no eligible Reserve stock remains, the
   shortage stays gray with no number and the strike overlay is absent.
3. Cover the remaining shortage with actual replenishment N2. Confirm the late
   assembly shows N2 in green. If need increases again or available stock
   decreases, its card reflects current shortage and actual shortage count.

## Scenario D - Warehouse facts and source lifecycle

Validate the focused SQL scenarios for an active task between source cycles,
the completion of an original contribution by other available stock and
positive/negative Manager corrections. A positive correction that actually
covers a late shortage records the covering task. A correction that reopens
the shortage uses the current open state. Final recalculation sees posted stock
and released holds. Retry of a successful posting returns its original receipt,
with no duplicate movement or duplicate result row. The failure/rollback case
leaves no result without its authoritative posted stock.

## Scenario E - Source recommendation

1. Prepare eligible Reserve cells with available balances of 5, 12 and 20
   units of the same SKU and identical earliest expiration. Use cells that
   are eligible for replenishment and avoid whole-pallet direct picking, for
   example mixed-SKU Reserve cells. Start demand for replenishment. Confirm
   the queue and task detail recommend the 5-unit cell.
2. Add another SKU-stock cell with a smaller balance but a later expiration.
   Confirm FEFO keeps it behind the earlier-date candidates. Use equal earliest
   dates with different quantities split into date groups to verify the
   comparison uses the total eligible balance of the requested SKU in each
   cell. Confirm held cells and cells with picking commitments are excluded,
   and only eligible quantities enter each candidate's available balance.
3. Scan the 12-unit cell while the 5-unit recommendation is eligible with the
   same FEFO date. Confirm the source scan succeeds. A scan that violates
   existing FEFO eligibility still fails as before.
4. Transfer part of the task's ordered quantity and complete the source cycle
   with live demand remaining. Confirm the same task now recommends the smallest
   eligible balance at the earliest date among its remaining preferred sources,
   using current availability. Check that the actual source stays displayed
   while its pallet is physically held, and the task page remains open with the
   next recommendation after the return. When no unused eligible source remains, an eligible
   previously completed source can be recommended again.

## Increment 5 - Closure snapshot automated verification

After the second migration is generated and reviewed, run the focused
replenishment, picking and maintenance scenarios together. The disposable
LocalDB fixtures apply both migrations independently of the development
database. Also rebuild WebApp because Manager closure uses the shared closure
command, as well as WebApi and Mobile.

```powershell
dotnet test Wms.Tests/Wms.Tests.csproj --filter "FullyQualifiedName~Wms.Tests.Replenishment|FullyQualifiedName~Wms.Tests.Picking|FullyQualifiedName~Maintenance_cleanup"
dotnet build Wms.WebApp/Wms.WebApp.csproj
dotnet build Wms.WebApi/Wms.WebApi.csproj
dotnet build Wms.Mobile/Wms.Mobile.csproj
```

Check that a closure rollback leaves no snapshot, replay and exchange retry
preserve the original one, and frozen data survives later task and stock
changes. Review the Manager mismatch and zero-fact closure outcomes.

## Scenario F - Historical shortages after closure

1. Cover an assembly SKU through actual replenishment, record its full fact,
   and confirm the green card and task number remain in `Недостачи`. Also
   include a result-only SKU if its plan and fact have been removed. Close the
   assembly. From the picking queue scan any of its linked 1C shipping
   documents again, including after exchange finishes. The closed assembly
   opens; `Недостачи` displays the saved green cards and zero shortage count.
2. Use another assembly with approved unmet demand. Prepare unresolved SKUs
   with an ordered task in blue, an in-progress shared task in yellow (with
   zero own contribution) and a shortage that cannot be replenished in gray.
   Record the visible cards, numbers, plan/fact, reserve/free quantities,
   shortages, count and the replenishment dialog. Close it via the normal
   Manager workflow with an approved discrepancy. Reopen by scanning a
   linked 1C document as an authorized operator, including a different
   operator. Verify the same saved quantities and colors with the closing
   time shown, including gray without a task number.
3. Finish or cancel the originally open tasks as appropriate, allow a
   successor for other assemblies and change the SKU stock. Refresh and
   reopen the closed assembly. Verify the snapshot and count still match
   step 2. Open the dialog and verify its saved own quantities and shared-task
   indication. Check the original result, task and movements remain in history.
4. Close an assembly with no shortage or retained result. Reopen its
   shortages; confirm the successful empty message. Simulate a failed saved
   read and verify the error can be refreshed without presenting a false
   empty list or a live replenishment state.
5. In closed SKU and shortages, verify the closing-state label and read-only
   presentation. The route and pick/return/live stock actions are unavailable.
   Navigate to `Документы 1С`, confirm exchange state and, if pending, retry
   only the normal exchange operation. Reopen and verify the snapshot is
   identical. Scan a document belonging to another warehouse and confirm
   the existing warehouse check rejects it.

## Mobile completion and number display follow-up

Rebuild Mobile after the UI changes. Confirm every visible replenishment
number on SKU, shortages, route, replenishment queue and task detail retains
all digits and shows the last four 30 percent larger than the preceding digits.
Check that the number and associated fact remain readable on the TSD screen.
Try completing a source with a rejected or unconfirmed command. Verify the
task page stays open with the error and applicable retry. When a retry or
refresh confirms the final task is completed with no pending command, the
queue opens and reflects the latest tasks. Return of a pallet with live
demand remaining keeps the same task page open.
