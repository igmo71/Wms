# Current storage and inventory

## Storage and inventory

A warehouse contains pickable storage (`Storage`, displayed as `Комплектация`),
reserve (`Reserve`, displayed as `Хранение`), transit, receiving, and shipping
zone types. New receiving putaway can post into either Storage or Reserve.
Picking can use Storage and eligible one-SKU Reserve cells. Inventory counts
cover both zones. [Transfers](other-workflows.md#intra-warehouse-transfer) use
both zones for their physical endpoints.

Locations form an arbitrary-depth physical tree within one warehouse. A folder
may have no functional zone; an operational location belongs to one active zone
of its warehouse.

- Folder locations are structural and cannot participate in inventory
  operations.
- WMS manages system transit locations. Physical topology administration,
  address scanning and label printing apply to ordinary locations. Accounting
  views can show system locations under the transit label.
- `Zone.Code` is unique within a warehouse. `StorageLocation.Code` is the stable
  compact address, unique within the warehouse, independent of zone and parent.
  Manual addresses accept Latin letters and digits, with common visual
  separators ignored. This distribution center uses room, rack row, section,
  cell and level in that order, for example `1S02C3`. The physical tree groups
  by room, row, section, level, then cell; level and cell have reversed order
  relative to the address. Other warehouses may use a different tree.
- Existing locations cannot be moved or readdressed. Activation follows the
  parent chain, and a node with active children cannot be deactivated.
- `PickSequence` is optional; duplicates use the location code as stable
  secondary ordering.
- A location barcode carries the compact address, looked up within the selected
  warehouse. Printed Code 39 labels encode that value; scanner input must not
  add an unknown prefix or suffix.
- Administrators can preview and confirm topology from one bounded XLSX export
  containing both topology and source balances. This stage creates no inventory.
  It includes accepted empty cells, derives functional zones from physical area
  and cell kind, shares room-row-section-level folders between picking and
  reserve, and places gate cells directly under a `Ворота` root. Repeated source
  addresses create one cell; matching existing cells are reused. A changed
  preview, conflicting parent, zone, activation or SKU-mixing permission blocks
  confirmation. Both cutover stages exclude legacy shipping addresses and their
  stock. `8F88A1`, `9Z99A1`, `9Z99A2`, and `9Z99A3` are identified by address
  even when a source row carries another label. Other gate addresses labelled
  `Отгрузка` are excluded after normal address validation. Conflicting receiving
  and shipping labels on such an address block import. Gate addresses classified
  as receiving are eligible for import. The preview also shows the excluded
  `0A00A0`, `0A00A1` and virtual addresses and the empty mismatched-room `4A10A1`.
  Stock at `4A10A1` blocks confirmation until its disposition is decided.
- Managers can generate up to 1,000 five-segment location addresses into
  a selected active folder. The preview expands room, row, section, cell, and
  level ranges, checks warehouse-wide code conflicts, and blocks creation when
  any imported folder in the physical path disagrees with the generated address.
  Range generation under the special `Ворота` root or its descendants is blocked.
  Creation saves the accepted batch atomically and does not make nested folders.
- The A4 location-label preview prints active operational addresses above a
  Code 39 barcode carrying the compact address. Five-segment addresses use
  middle-dot separators in the printed text; other addresses print as stored.
  One label or up to 120 direct child locations of a folder can be printed; labels
  are approximately 40 mm high. Exact adhesive-stock dimensions remain open.

## Stock information

[Mobile stock information](clients.md#mobile-stock-information) sums the
nonzero signed accounting balance groups across expiration dates for each
cell and SKU pair. It covers active operational cells in the selected warehouse
and includes their accounting balances while the cells are held or the stock is
reserved. The lookup is read-only and requires the Operator role.

## Stock availability

Availability is calculated by warehouse, cell, SKU and nullable expiration
date. Free quantity is the accounting balance minus stored route reservations,
active confirmed-pick reservations and disputed shortage quantity, with a
minimum of zero. A cell hold makes the entire cell unavailable for new work.
When picking uses its own assembly's
hold, the hold itself does not reduce availability, and all active reservations
are still subtracted. The general stock report uses availability for new work.

Issuing a picking assembly's reserved quantity uses the accounting balance
after protecting other confirmed-pick reservations, route reservations and
disputed quantity. A fully reserved group can therefore have zero available
for new work while covering the owning
assembly's issue. Physical scans, FEFO and assembly authorization are checked
by each workflow.

The shared posting handler supports a dated picking issue against the exact
reservation of a picking entry, a Reserve-to-Storage replenishment under its
own source hold, and stock corrections. A picking issue completes its reservation
in the movement's commit. Replenishment retains the source hold after posting.
Corrections preserve picked stock and can consume the disputed quantity of the
referenced shortage. The Manager use case resolves that report in the same
session. Receiving putaway cannot occupy a cell held by picking or replenishment.

## Manual cell stock correction

The correction applies one signed quantity change to one SKU and expiration
group in an active Комплектация or Хранение cell. Additions
may create a group or increase existing stock. A cell hold blocks posting.
Deductions are limited to current free stock by the shared posting rules.
The operation preserves route reservations, confirmed picks and shortage
blocks. Added stock becomes available under normal picking rules and can be
selected by scanning the cell from an active assembly's SKU. It enters the
assembly's fact when the operator confirms the pick.

A correction commits the movement, balance, turnover, audit event and command
receipt together. The movement uses «Корректировка остатка». The separate
manual correction audit records actor, cell, SKU, expiration, signed change
and movement ID. An exact retry returns the original movement.

## Expiration day

Picking and replenishment use the application server's local date for expiry
checks and warnings. A dated group expires after its stated date. Receiving
uses the [UTC day](receiving.md#cycle-and-receiving-work) for receiving LPNs.

## Picking

After all active 1C documents confirm their start, the assembly waits for
stock allocation. The warehouse orders ready assemblies by the highest
current queue priority of their active documents, then by the time the last
document was confirmed and assembly ID. The priority order is live queue,
collect by date, own delivery, then unspecified. Starting an assembly
allocates available stock to its route and records the assembly in progress
in the same command, including when no stock is available. Later starts
leave already allocated quantities in place.

Initial allocation applies FEFO to free stock. The working route applies the
same order to the assembly's reservations, earliest known expiration first,
then unknown dates. It excludes expired groups, can recommend an eligible
whole one-SKU Reserve cell before Storage top-up, and reports unmet demand
separately. The picking route's physical address order is room descending,
row ascending, section ascending, level descending, then cell ascending.
The horizontal components follow the distribution center's right-to-left labels.
Picking can inspect a selected or scanned
Storage or Reserve cell. Only active Storage and Reserve cells participate in
the expiration order for picking, including scan validation and whole-pallet
checks. An unknown date prompts a visual expiry check for a
SKU that tracks expiration. The confirmed fact retains the unknown date.
Confirming a pick records editable fact and its confirmed reservation without
moving stock. The same command consumes the route reservation at the scanned
address or releases the replaced quantity when the operator chooses another
eligible address. Release uses ordinary cells first. A route reservation for
an unheld Reserve pallet is released as a whole, and any returned demand is
allocated again. Other held pallets remain assigned to their assembly.
Reducing a fact requires a scan of its original cell and confirmation that the
released quantity is physically there; the matching reservation is reduced
in the same command. The return checks available stock for the reopened
demand. A plan increase does the same for newly added demand. A plan decrease
releases the excess route quantity and keeps established physical pallet
holds until their own release. A scan in Комплектация offers the route-reserved
quantity if present, otherwise the available free quantity, up to the remaining
plan. A single confirmed pick can include the offered reservation plus free
stock from the same SKU, cell and expiration group, within remaining demand
and FEFO. The command rechecks these limits and reserves the confirmed total.
When the operator finds less than the offered quantity,
including zero, the found quantity means the entire remaining physical stock
of that group in the cell. Expected physical quantity excludes confirmed
picks and includes quantities still in the cell for other assemblies.
The shortage command records the found fact, blocks the missing quantity and
releases all route reservations in the group together. It searches other
groups for replacements in queue priority order, then by assembly start time
and ID. Uncovered quantities remain route gaps. A Manager either
posts a stock correction for the blocked quantity or releases a mistaken block,
preserving the report and decision. This stock decision does not approve a
shipping plan/fact discrepancy. A direct Reserve pick first holds the whole
one-SKU cell; each confirmed date group must be taken in full. Its hold can be
released after a confirming scan when no positive fact remains from that cell.

## Replenishment

Replenishment moves one SKU from Reserve to Storage and can serve multiple
picking assemblies in the same warehouse. Starting picking reserves the route
first and reconciles replenishment in the same transaction. The dispatcher
calculates remaining demand from confirmed picks, usable route reservations and
a shared pool of free Storage stock, in picking priority and expiration order.
For remaining demand, it considers available, unexpired Reserve stock after
holds, shortages and picking commitments. Receiving stock is informational.
The dispatcher orders only the quantity that available Reserve stock can cover.

Each warehouse and SKU has at most one open replenishment task, ordered or in
progress. Every task receives a unique `yyMMdd-HHmmss` number when ordered.
Before the first source scan its assembly contributions adjust as needs and
availability change. An order with no remaining quantity is cancelled and stays
in history. After the first scan the task keeps its membership and ordered
volume. Existing contributions can decrease. New demand waits for the active
task while the dispatcher continues reconciling its original live demand.
After completion is committed, the dispatcher recalculates demand from current
stock, including transferred surplus, and orders only the coverable shortage
that remains.
Warehouse facts that change demand or usable stock queue a recalculation. Placement
adds the fact with its stock posting. The dispatcher uses the current balances
and active assemblies when it processes the fact.

The recommended Reserve source follows FEFO among eligible cells, with known
expiration dates before unknown dates. For cells with the same earliest
eligible expiration, the dispatcher prefers the smallest total available
quantity of the task's SKU across its eligible date groups. Address and cell
identity break ties. Cells already completed by this task are considered when
no unused eligible source remains. The quantity ranking is advisory.
The source scan checks available stock and expiration order and holds the
selected cell for the task. While a source cycle is open, its actual held
address is retained. After confirming the return, the task receives a current
next-source recommendation if a contribution still needs coverage. Later
rechecks adjust the recommendation as availability changes.

Each transfer posts the actual quantity of one expiration group to an eligible
Storage cell. The source group's available quantity limits the transfer. Active
contributions receive route reservations in picking priority up to their live
need. The remainder stays free. The movement, balances, turnovers, historical
distribution, reservations, audit and command receipt commit together. The
source hold is released only by the separate source-completion scan. The task
completes when its contributions require no further coverage and no source is held.
If another transfer covers the remaining need while this task holds a source,
the worker can return the pallet or transfer additional stock to a free balance.

A Manager can correct a posted step with its actual quantity and a reason.
A separate dated correction movement posts the difference under the same stock
protection rules. The audit preserves the correction and the original step
keeps its distribution history. Replenishment reconciles against the resulting
balances and current reservations.

A positive replenishment transfer or positive step correction records the
covering task for each active assembly/SKU whose actual shortage changes from
positive to zero. This uses the shared demand calculation before and after the
posting, including usable route reservations and eligible free Storage stock.
It includes assemblies whose needs were covered by surplus. The result
identifies the most recent task that covered the shortage. Later shortages
are evaluated from current stock, and another successful replenishment can
replace that reference. The result remains in assembly history after full
picking and closure. It carries no ordered or reserved quantity of its own.

## Picking assembly closure and cancellation

«Закрыть и отгрузить» posts the warehouse shipment when the picking assembly
closes. This is the sole outbound stock posting point. The command rechecks
each positive entry against its own active reservation and protects other
reservations and shortage blocks before issuing from the
original cell and date group. All movements, signed turnovers, balances,
allocation rows, closure result, released route reservations and pallet holds,
audit and command receipt commit together. A zero fact creates no stock movements. There is no
intermediate Shipping-zone balance.
The closure also records the assembly's shortages view immediately before
the change to closed status, shipment posting and release of its reservations.
It includes plan and fact, available quantities, current tasks and retained
successful replenishment results, including shared tasks without an explicit
contribution. The snapshot is committed with the closure even for a Manager
decision with unmet demand or zero fact. It remains immutable through later
warehouse changes and closure or exchange retries. An empty snapshot records
a closure without shortage or retained result cards.
Closing a picking assembly removes its live replenishment need. Other assemblies
retain their contributions, and posted transfers remain in their destination
cells. An open source cycle can still be returned.

A Manager can request cancellation of an unclosed picking assembly only after
every picked quantity has been returned through its original-cell scan, all
confirmed-pick reservations are gone, and any direct-pick pallet hold has been
released after its return scan. The acceptance command frees unpicked route
reservations immediately, including for an assembly with pending work.
Cancellation posts no stock movement. It removes the assembly's live replenishment
need and records any open source cycles that still require a physical return
for that assembly. The assembly stays pending until those cycles are returned
and no linked 1C source remains. The replenisher may continue the shared task
for other assemblies after that return. A physical shortage remains a separate
blocked stock group for Manager review.

## Opening stock cutover

The Administrator confirms opening stock separately from topology on the Web
cutover page, using a separately selected XLSX file after SKU catalog
synchronization. The stock file may differ from the topology file. The preview
requires a previously imported topology, a declared snapshot time, active
target cells with matching functional purposes, known SKU GUIDs, and
matching canonical units. It blocks operational stock or work, unsupported
quantities, and changed warehouse state. Missing SKUs and cells are not
created during stock confirmation. Only one opening snapshot can
be confirmed per warehouse between operational-data resets. An exact retry with
the original command key returns the recorded result; a new request for the same
or another workbook conflicts while that snapshot exists. The operational-data
cleanup resets the stock stage and its command receipts while preserving topology;
the next snapshot is previewed and confirmed against the retained cells.

Accepted source rows with nonzero quantities produce one posted movement of
positive magnitude and one signed turnover per row. A positive source quantity
has only a destination; a negative quantity has only a source. The stock preview
and saved stock protocol group excluded quantities by source address and unit,
with row counts and separate positive and negative quantities. Balances
accumulate by warehouse, cell, SKU and nullable
expiration date, so repeated source rows share one balance while retaining
separate movements and turnovers. A supplied past date remains as supplied;
an absent required date remains unknown. An accepted source `Да` enables the
SKU's local expiration requirement without disabling any existing requirement.
Accepted zero rows make no movement. The import status, declared time, stock
file name and hash, source summary, stock effects, SKU flags, audit and command
receipt commit together; failed confirmation leaves the topology-only stage intact.

The initial topology import permits several SKUs in these cells: `1C09A1`, `1G09A1`,
`1K09A1`, `1M09A1`, `1O09A1`, `1Q09A1`, `1U11A1`, `2O01A1`, `2O02A1`,
`2O03A1`, `2O04A1`, `2O05A1`, `2O06A1`, `2O07A1`, `2O08A1`. The stock stage
uses the current cell permissions to identify mixing violations, including
when they have been edited since the topology stage. In the opening snapshot,
a Комплектация or Хранение cell with mixing disabled may retain
several SKUs with nonzero balances across dates. The preview warns about each
such cell for manual correction after cutover, and confirmation records the
addresses in the import summary and audit. Receiving cells may contain several
SKUs in the opening snapshot. Normal operations apply the
[cell mixing rules](#cell-holds-and-sku-mixing). The current violation clears
when the cell contains at most one SKU with a nonzero balance or the Manager
enables mixing.

## Cell holds and SKU mixing

An active operational location may have one active lock. A lock keeps the
location visible and excludes it from competing warehouse work.
A locked location cannot be deactivated or converted to a folder. Managers
own manual locks; an inventory-count draft owns its lock until posting or
explicit deletion. Lock release removes the active record; separate lock
history is not retained.

The Manager controls the permission to hold several SKUs for Storage and Reserve
locations through a separate Web topology action. The Manager can change it while a
count holds the cell. It is off by default for manual creation and range generation.
New receiving putaway applies it to both Storage and Reserve destinations;
Receiving and Shipping positions remain flow locations. With permission off,
the final recorded stock in a storage-purpose location may contain nonzero balances
of only one distinct SKU. Different expiration dates of that SKU are allowed;
retained zero rows do not occupy the location, while negative balances count
as nonzero. A Manager cannot turn permission off while several SKUs
remain. Receiving putaway, direct and transit-backed transfers, inventory
count posting, and current picking rollback reject a final mixed state
without partial effects. A count may replace one SKU with another when its
final state contains only the latter. Destination recommendations retain
their existing scope; a scanned destination is checked at posting.

The [mixed stock report](clients.md#mixed-stock-report) lists Storage and
Reserve cells that disallow mixing and have more than one distinct SKU with
a nonzero recorded balance. Multiple expiration groups for a SKU count once.

## Quantities and dimensions

Inventory uses one canonical unit per SKU. Operational quantities are C#
`decimal` persisted as SQL Server `decimal(15,3)`, matching the current 1C
`Number(15,3)` boundary; unsupported scale or range is rejected, not rounded.
Physical dimensions remain `double`. Imported weight is kilograms per canonical
unit and volume is cubic meters per canonical unit. Invalid or unavailable
physical data is `null`, never numeric zero, and reports mark affected totals as
incomplete. Physical properties are current catalog values rather than
historical snapshots.

Dimensions use meters, maximum weight uses kilograms, and coordinates use the
warehouse-local meter system. Usable volume is
`Volume * (VolumeFactor ?? 1)`. Capacity values are stored but not enforced.
The current integration requires document quantity and package quantity to
match 1:1. The canonical unit comes from the SKU's base unit of measure:
for example, a SKU named "(500 шт)" can be counted as five `упак` when its
base unit is `упак`; the number in the name does not multiply its quantity.
Refilling into another pack size is represented by a different SKU. Package
keys and characteristics do not participate in SKU identity.

## Balances, movements, and turnovers

`InventoryBalance` is current signed quantity by warehouse, location, SKU,
and nullable expiration date. SQL Server keeps one balance key even when the
date is `null`. Posted `InventoryMovement` records warehouse movement with
its LPN provenance when applicable, and `InventoryTurnover` is its immutable
before/delta/after history. Closing a receiving LPN posts the receipt at its
original Receiving location. Each confirmed partial putaway posts immediately
from there to Storage or Reserve; order completion posts nothing. Zero balance
rows are retained and support historical-location suggestions.
The Web balance list shows one row per warehouse, location, SKU and expiration
date, with an explicit "Не указан" for a balance without a date. Different dates
remain separate even after the SKU's expiration-tracking flag is turned off.
The Web movement and turnover lists show the receiving order's WMS number
in «Основание» and support filtering that history by the same number.
The separate Web report for undated expiration stock lists current nonzero
balances without a date for SKUs whose local expiration flag is now enabled.
It shows warehouse, location, SKU and signed quantity, including negative
balances; zero rows and dated groups do not appear. The report only reads stock.

Posting validates active topology, folder status, locks, and the
workflow-specific zone route in the caller's save. Putaway also requires
enough physical balance at the source for the selected SKU and date.
Receiving correction and reversal can leave a signed negative balance when
their own rules permit it; the Web deletion preview makes this explicit.
Posting and eligibility-changing topology or lock updates advance
`StorageLocation.OperationalRevision`. Transfers additionally use transfer and
balance concurrency tokens plus named database constraints. Only recognized
inventory concurrency failures become business conflicts.

Transfer and inventory-count boundaries are in
[other warehouse workflows](other-workflows.md). The outbound stock rules are
described above; the 1C exchange rules are in [integration](integration.md).

## Cell stock statement

The [Web statement](clients.md#cell-stock-statement) uses signed posted turnover
for the selected warehouse and physical addresses. Opening quantity sums
changes before the first local calendar day. Incoming and outgoing quantity
sum positive changes and the magnitude of negative changes within the inclusive
date range. Closing quantity is opening plus incoming minus outgoing. For the
current day, the statement includes postings visible at generation time.
Each row combines expiry groups of one SKU at one address. A row is included
when either balance is nonzero or the period has incoming or outgoing quantity.
The closing-quantity filter applies to address rows before totals by SKU.

The known start of stock history is the posting time of the opening import
when available. A period that ends before the start of known history yields
an unavailable-data result.

## Empty cells report

The [Web report](clients.md#empty-cells-report) uses the current active physical
topology for the selected warehouse, address scope and location types. For a
past date it sums posted turnover through the end of that local calendar day.
For today it includes postings up to generation time. If the date ends before
the known start of stock history, the report indicates that data is unavailable.

An address is empty when every SKU and expiration group has zero accounting
quantity, including groups without an expiration date. An address with no
recorded turnover qualifies as empty once stock history is available. Holds and
reservations leave accounting quantities intact.

## Stock reconciliation

Stock reconciliation compares accounting balances by warehouse and SKU. The
WMS side sums signed `InventoryBalance` quantities across all cells and
expiration dates, including stock in Receiving. Reservations and holds
do not reduce the total. The 1C side sums the [register balances](integration.md#stock-reconciliation-source)
by the same catalog GUIDs. One row represents each pair with a nonzero total on
either side. An absent pair in a successfully read source contributes zero.
The signed difference is WMS minus 1C in the SKU's base unit, with exact decimal
comparison.
