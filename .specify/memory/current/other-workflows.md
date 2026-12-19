# Current other warehouse workflows

## Inventory count

A count covers one active Комплектация or Хранение cell. Opening a cell resumes
its existing draft. A foreign cell hold blocks a new draft. An unresolved
shortage blocks opening and posting for the whole cell and identifies the cell,
SKU, expiration and disputed quantity awaiting the Manager's decision.
Route reservations and confirmed picks awaiting shipment permit a count.
Start atomically takes an exclusive cell hold and snapshots signed balances
and confirmed picks by SKU and nullable expiration date. The hold blocks
picking and shipment stock issues from the cell. Leaving the screen retains
the draft and hold. Deleting a draft releases the hold without changing stock.
An Operator deletes drafts on TSD. A Manager can delete an open draft in Web
under the same cell lock and command audit. Correct an erroneous posted count
by conducting a new count on TSD; both posted documents retain their history.

The Operator scans to add one or manually sets a nonnegative quantity for a
SKU and expiration group. A missing fact is uncounted and zero confirms that
the group is absent. For a SKU that tracks expiration or has dated count rows,
positive fact requires an explicit date or confirmation that the date is
unknown. A readable expired date is recorded as found. A date change is the
fact of the original and the discovered groups, each with its own quantity.

Posting verifies the complete fact, current balances and confirmed picks
against the snapshot, and the [SKU-mixing rule](inventory.md) against final
accounting stock. The correction for each SKU and expiration group is the
physical count plus confirmed picks awaiting shipment minus the signed
accounting balance. The physical count must cover current route reservations
in its group. A shortfall identifies the SKU, expiration and missing quantity
without changing stock or reservations. The operator deletes the draft to let
the warehouse resolve the shortfall, then counts the cell again.

Posting commits the document, movements, balances, turnovers, audit,
repeat-safe command receipt and release of the hold together. A repeat of the
same command does not duplicate movements. A rejected posting retains the
draft and hold.
If mixing caused the rejection, a Manager can allow mixing in
[Web topology](clients.md#web-topology) and the Operator can post the same draft.
To redistribute the goods first, the Operator deletes
the draft, the warehouse moves the goods and the Operator recounts the cell.

## Intra-warehouse transfer

An operator confirms a direct transfer on TSD between two active Комплектация
or Хранение cells on the same warehouse. Each line retains its exact SKU and
expiration group, including an expired or unknown date. The source uses
[free stock](inventory.md#stock-availability). Holds and the final
[SKU mix](inventory.md#cell-holds-and-sku-mixing) can block the operation.

One confirmation posts the complete set of lines with one operation number,
movements, balances, turnovers, audit and repeat-safe receipt. The Web
[transfer history](clients.md#inventory-transfer) is read-only and includes
manual transfers and replenishment. The workflow is internal to WMS.
## Store warehouse queues

Store receiving and shipping work directly with the corresponding 1C order.
The start and completion operations record their status transitions and audit
in WMS. Local stock, WMS receiving orders and picking assemblies are outside
this workflow. An address monitor serves as a read-only board with printing.
The exchange serializes document writes and checks for an active address link
before a store write. See [warehouse order posting](integration.md#warehouse-order-posting).

A posted 1C order returned to an initial or working status can start another
store cycle. The initial status allows start and print. The working status
allows completion with the current plan. A saved unfinished exchange takes
priority. The badge command identifies its cycle, and retries retain the
original transition and audit.

## Employee performance

The receiving-order LPN audit shows each worker's receiving contribution.
The picking report groups positive fact entries from closed assemblies by
assembly and confirming worker. The time span runs between that worker's
first and last confirmations. Weight totals use current SKU data and mark
incomplete results.

The same employee report lists store receiving and store shipping as separate
document types. It counts each confirmed completion once for the original
badge holder. The report counts positive fact lines from the saved completion
and uses known base-unit weights. A positive line without a known weight
makes the total incomplete. The period filters on confirmation of completion.
The processing interval runs from confirmed store start to confirmed
completion in the same cycle. A cycle that starts in 1C has an unknown interval.
Each report row links to the current card for that 1C order. Older rows retain
the fact of their own cycle. The card applies the queue's warehouse access rules.

Employee details open for the warehouse of the selected summary row. When the
summary shows all warehouses, returning from details restores that filter.
Clearing the warehouse in details also returns to the all-warehouses summary.

## Employee motivation report

The Web «Отчет по мотивации» follows the employee-performance report's
[access rules](identity.md#identity-and-access). It has one row per employee
and filters by calendar period, warehouse and employee. A selectable default
warehouse from the signed-in user's profile initializes the filter on a fresh
open. An explicit selection or an explicitly cleared filter survives a trip
to the breakdown. A clear filter combines work across the available warehouses.

The report counts one receipt per closed LPN and assigns it to the person who
closed it. The breakdown also identifies the person who opened the LPN.
Annulled receipts are excluded on refresh. Full placement counts once for the
person who confirmed the final part. One confirmed manual transfer counts once at destination, with each SKU and
expiration group visible in its breakdown. Each posted replenishment step
counts at destination.

Picking facts enter the report after WMS closes the assembly. An ordinary or
weight pick counts once per employee, assembly, source cell and SKU at the
first confirmation that still has positive quantity after returns. A pallet
counts once per evidenced hold with surviving positive facts and is assigned
to the last confirming employee in that hold. A posted inventory count is
classified as empty when all physical counts are zero, regardless of the
initial accounting balance.

The operation total adds the eight count columns. Picking weight sums each
positive fact once at its own confirmation time, using the current SKU unit
weight and marking incomplete totals. Refreshing recalculates past periods.
Breakdowns preserve the applied filters, link to related documents within their
existing access rules and list related shipping orders without repeating picked
weight per order.
