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
If mixing caused the rejection, a Manager can allow mixing and the Operator
can post the same draft. To redistribute the goods first, the Operator deletes
the draft, the warehouse moves the goods and the Operator recounts the cell.

## Intra-warehouse transfer

The legacy transfer path creates movements without an expiration date and
uses the former Storage-only rules for storage cells. Source quantities follow
the [free-stock calculation](inventory.md#stock-availability) for the undated group.
Transfer creation, movements, completion and Web draft deletion share application
commands. State, movements, balances, turnover and receipt save together without
intermediate saves or 1C calls.

Direct, pick-to-transit, and put-from-transit movements post immediately. One
transit location belongs exclusively to one active transfer and must be empty
before completion. Posted movements and completed transfers are immutable; an
unused draft may be deleted. Rejected or uncertain Mobile commands remain on
the operation screen for recovery. Storage destinations follow the
[SKU-mixing rule](inventory.md).

Mobile transit transfers expose pick-to-transit and put-from-transit actions;
direct movement is offered only for transfers without a transit location.
Like WebApp, Mobile disables completion while the transit location has stock.
Before posting, Mobile can clear a selected transfer SKU and quantity and
return to scanning or search without losing the source location or transit
cart. Selection cannot be changed while posting or awaiting a repeat-safe
retry. A SKU with no available source stock does not advance to quantity entry.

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
