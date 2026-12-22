# Implementation Validation: Single open replenishment per warehouse and SKU

The developer executes commands from the repository root on Windows with .NET
10 and SQL Server LocalDB available. Follow the existing local database and
application configuration. The agent reviews the generated migration and the
developer's reported results.

## Schema and build checkpoints

After entity/model changes are ready, generate the migration:

```powershell
dotnet ef migrations add SingleSkuReplenishment --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj
```

Review the migration and snapshot for the required number, filtered open-task
index, unique number, result table and delete behavior described in
[data-model.md](data-model.md#migration-and-existing-data). The developer
clears the operational data in the development database before applying this
migration. Use the existing cleanup script version matching the pre-migration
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
   stock protection rules.
4. Pick all units of the SKU in the late assembly. Return to `Недостачи`,
   refresh and reopen the app. Confirm the green card and N1 remain with an
   actual shortage count of zero. Closing the assembly ends its active display.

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
   while its pallet is physically held, and the next recommendation appears
   after the return. When no unused eligible source remains, an eligible
   previously completed source can be recommended again.
