# Mobile V1 Replenishment Read Contract

## Existing read endpoints

| Method and route | Response change |
|---|---|
| `GET /api/mobile/v1/picking-assemblies/{assemblyId}/replenishments?warehouseId=...` | Assembly contribution task numbers, per-SKU open-task / covered-task references and optional closing snapshot timestamp |
| `GET /api/mobile/v1/replenishment-tasks?warehouseId=...` | Task number on every queue item |
| `GET /api/mobile/v1/replenishment-tasks/{taskId}?warehouseId=...` | Task number in task detail |

Continue using the existing authenticated Mobile V1 endpoints, warehouse checks,
active assembly ownership check and task GUIDs for command requests. Closed
snapshot reads use the existing Operator permission for closed work. Assembly
revision and pending-command handling remain the existing source of picking
command concurrency control. The feature adds fields to the existing read
responses and does not add a separate request to load replenishment status.

## Assembly response

In `MobilePickingReplenishmentsResponse`, retain `revision`, `work`,
`pickableBySku`, `stockBySku`, `deficits` and `tasks`. Add
`replenishmentBySku` keyed by SKU ID, obtained through batched queries in the
existing response for the current assembly/warehouse, including retained
result-only SKUs.

| Field | Value |
|---|---|
| `currentTask` | Nullable reference to the unique open warehouse/SKU task |
| `coveredTask` | Nullable reference to the last task that covered this assembly's shortage |
| `skuCode`, `skuName`, `unit` | Catalog display fields for a retained result SKU, needed when it is absent from `work.skus` |

Both task references carry `id` (GUID), `number` (string `yyMMdd-HHmmss`) and
`status` (existing enum). A reference contains no assembly quantity. Current
task metadata is available to each affected assembly even if its own
contribution was never created. The covered reference persists across normal
refresh, task closure and a later task for the SKU.

The existing `tasks` collection represents explicit assembly contributions and
gains each task's `number`. Its `orderedQuantity` and `remainingQuantity`
remain specific to that assembly. `deficits` continues to mean actual
shortage remaining after the assembly's own outstanding ordered contributions.
Actual current shortage is calculated as

```text
max(0, plannedQuantity - confirmedQuantity - pickableBySku[sku] - freeStorageQuantity)
```

Example for a late picker while a shared task is in progress, with no explicit
contribution and four units actually short (only relevant fields shown):

```json
{
  "deficits": [{ "skuId": "125acc61-7362-44ad-8121-2db1f9510a91", "quantity": 4 }],
  "tasks": [],
  "replenishmentBySku": {
    "125acc61-7362-44ad-8121-2db1f9510a91": {
      "currentTask": {
        "id": "66f93505-1738-4ea9-a392-f36ac459d8ef",
        "number": "261222-091500",
        "status": 1
      },
      "coveredTask": null
    }
  }
}
```

After the transfer makes this SKU's actual shortage zero, `coveredTask`
identifies that task even if `currentTask` is null or refers to a successor
for different assemblies. `coveredTask` can also refer to the current task
while its source cycle remains open. `status` still conveys the actual task
lifecycle (`Ordered = 0`, `InProgress = 1`, `Completed = 2`, `Cancelled = 3`).

## Picking client presentation

Select the state from known actual shortage and the references, on the shared
`PickingReplenishmentAction` used by Mobile picking SKU and route pages.

| Current actual shortage / result | Icon | Task number in shortages |
|---|---|---|
| Positive shortage, ordered current task | Standard interface blue | `currentTask.number` |
| Positive shortage, in-progress current task | Yellow | `currentTask.number` |
| Positive shortage, no current task | Gray, without strike | Empty |
| Zero actual shortage, covered result | Green | `coveredTask.number` |
| Zero actual shortage, no covered result | Hidden | Empty |

Use the established `DocumentStatusSymbols` blue palette, existing yellow,
green and gray action colors, and contrast appropriate to the existing icon.
In `PickingSkuPage.xaml` show the selected number beside its icon and remove
the diagonal overlay in both SKU/shortages and `PickingRoutePage.xaml`.
Use the ordinary 12-unit caption size; increase the last four digits by
30 percent while retaining the entire number.
Retain the compact card's information dialog and ensure its accessible name
includes the relevant number and state. The dialog shows the picker-specific
quantities `Доступно к отбору`, `Заказано`, `В работе`, `Без покрытия` and
identifies the shared task when the assembly is waiting without a contribution.

In `PickingSkuPage.xaml.cs`, the shortages list includes one card per SKU with
current shortage or retained result. A fully picked SKU keeps a green card
in that list until assembly closure. A result-only SKU absent from `work.skus`
is informational in shortages, with catalog display name/unit and zero plan
and fact. It appears only on the shortages page. The shortage
badge and initial auto-navigation after start use `PickingStockSummary.CountShortages`.
Suppress the empty-message display whenever any card is visible. Preserve
unknown-availability behavior (`null`) on failed reads and the current
revision guard for the route. Entry, swipe refresh and return from work
continue to reload the existing response.

## Closed assembly response and presentation

Extend the assembly response with nullable `snapshotAtUtc`. Active responses
have a null timestamp and retain the existing owner check. Closed responses
carry the `PickingClosure.ClosedAtUtc` timestamp and use the persisted view
for `work.skus`, `work.entries`, `tasks`, `deficits`, `pickableBySku`,
`stockBySku` and `replenishmentBySku`. The response and nested `work` carry
the closed assembly identity/revision and `work.status = Closed`. In this
branch, references (including `currentTask`) and quantities denote their
values at closure. The query performs no live availability or task
recalculation for these saved values. For a failed snapshot read use the
existing Mobile problem response; empty saved collections are valid.

The existing warehouse-scoped barcode resolve opens the closed linked
assembly; the Mobile client then loads this response. The closed assembly
allows SKU, `Недостачи` and 1C document navigation. Its SKU and shortages
pages show the timestamp with a concise closing-state label. Use the same
shortage filter, selection rules, colors, quantities, badge and dialog as
the active view against the saved data. Historical information dialogs are
available to any authorized viewer (including a different operator). Picking,
returning and live stock-by-cell actions on the historical cards are disabled,
and the route stays disabled. The ordinary assembly overview supplies current
1C exchange status and permitted retries.

If the historical read fails, show the error and keep refresh available.
Only a successful snapshot with no visible cards displays `Недостач нет`.

## Replenisher queue and detail

Add required `number` to `MobileReplenishmentQueueItemResponse` and
`MobileReplenishmentTaskResponse`. `assemblyNumbers` continues to list actual
linked contributors. Task ordering and linked assembly data still use the
existing queue rules.

Existing `recommendedSourceLocationId`, `recommendedSourceCode` and
`recommendedSourceName` fields carry the FEFO and smaller-balance recommendation
when a new source is needed. The task detail continues to display the actual
held source during an open cycle and receives the next recommendation after
source return when the task remains in progress.

Propagate number from `ReplenishmentStore.ReadQueueAsync` / `ReadTaskAsync`
through `ReplenishmentQueueEntry`, `ReplenishmentTaskDetail`,
`GetReplenishmentTasks` and `MobileReplenishmentEndpoints`.

- `ReplenishmentQueuePage.xaml` and its row view use the new number in the
  upper card header (formerly assembly numbers) and show those assembly numbers
  separately below.
- `ReplenishmentTaskPage.xaml` / `.xaml.cs` display the same number in the
  task's document header, following `DocumentPageTitle`.

Both replenisher views use a 13-unit number with its last four digits 30
percent larger. Task detail places the number on a separate title line. Upon
confirmed `Completed` status and with no pending command, the task page
returns to the queue, which refreshes on appearance. In-progress work with
another source remains on task detail; failed commands and task reads show
the corresponding error there. A failed detail read after a successful
command retains its request for idempotent retry.

The existing Web Manager task summaries keep actual contributions and transfer
allocations as their basis. Shared Mobile references and result records do not
enter their cancellation or correction logic.
