# Current 1C integration

## Warehouse cutover export

The cutover XLSX reader accepts one worksheet with the ten known 1C columns,
bounded to 20 MB and 100,000 data rows. It returns typed values, original row
numbers and parse issues without changing WMS data. WebApp uses this reader for
the topology preview and confirmation. After topology and SKU catalog loading,
the separate opening-stock stage accepts its own workbook and requires a declared
snapshot time. It checks stock addresses and purposes against the imported
topology and resolves source SKU GUIDs against the local catalog and
requires the source unit to match the SKU's canonical unit; it does not infer
package conversion or skip unknown stock. The exact source unit text may match
the base unit's 1C display description, full name or abbreviation; all three
labels belong to the same base-unit record. The application command rebuilds
the preview inside a serializable transaction and posts accepted rows through
WMS history. The cutover import reads 1C data and writes no stock result back
to 1C.

## Catalogs and receiving sources

Manual catalog imports are available from the WebApp catalog lists and the
`GET /api/1c/.../import` endpoints. The access rule is in
[identity.md](identity.md). The API returns `200 OK` after a successful import
and `502 Bad Gateway` with the expected import error when one occurs. The
resources are delivery directions (`Catalog_ЗоныДоставки_Endpoints`), SKUs
(`Catalog_Номенклатура`), partners (`Catalog_Партнеры`), warehouses
(`Catalog_Склады`), organizational units (`Catalog_СтруктураПредприятия`),
individuals (`Catalog_ФизическиеЛица`), units
(`Catalog_УпаковкиЕдиницыИзмерения`) and SKU barcodes
(`InformationRegister_ШтрихкодыНоменклатуры`). The 1C HTTP client uses the
`OneCClient` section for its address and credentials. WebApp and WebApi load
`OneCClient:BaseAddress` from the active environment's `appsettings` file.
The Docker deployments supply `OneCClient:Username` and `OneCClient:Password`
as environment variables. The [deployment runbook](../../runbooks/staging.md#2-configure-the-environment-and-database)
describes environment selection.

Each resource also has a `POST /api/1c/{resource}/notify` endpoint. Receiving
and shipping use the same path pattern with
`Document_ПриходныйОрдерНаТовары` and `Document_РасходныйОрдерНаТовары`.
The 1C extension configures the destination URLs in its settings and calls
WebApi through the integration network. The request body contains a string
`Ref_Key`. The barcode endpoint takes an array of these objects and queues
one synchronization per SKU key. `200 OK` acknowledges enqueueing in the
current WebApi process. Each instance has one background reader and each
notification has its own dependency scope. The worker applies
`WmsSettings:ImportDelay` in seconds before synchronizing receiving or
shipping orders. It logs failures with the notification type and key. To retry
a failed notification or one lost when WebApi stops, 1C sends it again.

The Dev and Test HTTPS API addresses require separate 1C Basic Auth accounts
in Caddy for notification POSTs. Caddy removes the credential header before
forwarding to the corresponding WebApi. Manual imports use their application
authorization through the integration network. The
[staging runbook](../../runbooks/staging.md#test-1c-over-https) covers setup and
verification.

Full partner and SKU imports read and save batches. SKU imports first update
units of measure. Enabled weight and volume are converted to kg and m³ using
the imported units. Invalid values remain unknown and are logged. Full SKU
import also reports counts of invalid weights and volumes. Warehouse imports
update the operational revisions of its locations in the same save when the
warehouse's activity changes. SKU imports preserve the WMS-owned
expiration-tracking flag described in [receiving.md](receiving.md).
Single-item and batch SKU imports store the 1C `Артикул` attribute separately
from `Code`. A blank article number clears the stored value.

The SKU barcode register has a separate import rule. Both single-SKU
notifications and full imports read the complete requested 1C set in one
response before changing stored barcodes, then reconcile that set in one
database transaction.
Existing barcode rows are treated as 1C-owned. A 1C-owned pair absent from a
successful source response is removed; a WMS-owned pair absent from 1C remains.
When 1C supplies the same SKU and barcode as a WMS-owned pair, that pair becomes
1C-owned without a second row. The original manual-addition audit remains
after promotion or later source removal. The same barcode value may be
imported for different SKUs; barcode
lookup must not silently choose between them. A failed source read or save
retains the previously stored set. Barcode imports do not write to 1C.
The barcode catalog list can identify values linked to more than one distinct
visible SKU. A Manager may remove a current WMS-owned pair with an audit event;
the command rechecks ownership and rejects a pair already promoted to 1C.
Imported pairs remain under 1C control and cannot be removed locally.
Removing a local pair changes future barcode lookup only; receiving and
inventory history remain unchanged.

The receiving reader fetches the current 1C document by `Ref_Key` and returns
its JSON response. A successful check stores a new immutable source version
only when content changes. An unchanged response updates the last successful
check time and rebuilds line projections after catalog changes. Source lines
remain separate: unsupported quantities and unknown SKUs retain reasons
without hiding valid quantities of other SKUs. A failed read or unreadable
response records the attempt error without replacing the last successful
version. For linked WMS orders, successful checks recalculate only the current
plan as described in [receiving.md](receiving.md).
Linked-source checks also enforce the order's stored sender GUID. A changed or
invalid sender is recorded as a failed check without replacing the accepted
version or plan.
The 1C sender type `StandardODATA.Catalog_Партнеры` denotes a reference to the
partner catalog. Receiving views resolve its reference to the locally imported
partner name when available; the source snapshot retains the original ID and
type.

The 1C receiving notification checks and stores the source document. It does
not create a WMS receiving order; a Web Manager or Mobile receiving worker
creates that order explicitly from selected sources. Web Managers may check all
sources of one WMS order manually.
Manual checks record their outcome in audit.

Receiving and putaway do not write status, item tables, or comments to 1C.
WMS owns its receiving location, facts, cycles, LPNs, movements, users, and
timestamps. Current receiving has no direct line-comment command. Historical
receiving comments remain WMS-owned annotations, not warehouse facts.

## Stock reconciliation source

The Web stock reconciliation reader makes one authenticated OData GET to
`AccumulationRegister_ТоварыНаСкладах/Balance()` for all warehouses, selecting
`Номенклатура_Key`, `Склад_Key`, and `ВНаличииBalance`. It reads signed quantities
in the SKU's base unit. A transport error, invalid payload, or continuation
marker fails the read as a whole. An empty valid collection is a successful read.
See the [comparison rules](inventory.md#stock-reconciliation).

## Outbound source and exchange

Shipping notifications use the `Wms.Integration` reader and
`SynchronizeShippingSource` use case. They read both item tables and preserve
the current raw document JSON on the 1C source projection, including rows
needed for later reconciliation and PATCH construction. A failed read or
unsupported quantity records an error without turning it into a zero plan.
For a linked draft assembly, a valid same-warehouse source updates its plan;
after the first start attempt, source changes update only the 1C projection.
Starting a picking assembly freezes its source set and WMS plan before any 1C
write. Under the document exchange lock, WMS checks posting and the frozen
content in a fresh GET, records PATCH intent, and writes `Статус = КОтбору`.
WMS projects the PATCH response onto the same business fields selected by GET,
including both item tables. It compares status and posting separately and
ignores OData metadata. If the response confirms the target status and
`Posted = true` but its content differs from the frozen snapshot, WMS reads and
saves the current document with one fresh GET. POST requires a checked snapshot
with the target status, `Posted = true` and unchanged content. After successful
posting under the [shared exchange rules](#warehouse-order-posting), WMS saves
that checked snapshot to its local source projection. The HTTP calls run outside
the warehouse transaction.

Start exchanges for up to two different orders in the same assembly can overlap.
Each exchange keeps the per-document lock and the documented order of calls.
A failed document leaves the assembly in preparation. A retry skips confirmed
documents. With recorded PATCH intent and no outstanding POST, a fresh GET can
confirm the PATCH and allow POST. A saved successful POST response allows
verification to continue by GET. An unknown POST result is shown for Manager
review and blocks automatic resubmission. An unposted document stops the
exchange. A per-assembly lease prevents overlapping start attempts. After all
sources confirm, WMS [allocates stock](inventory.md#picking) from persisted
confirmations.

For a started assembly, a Manager may change the WMS plan of one linked 1C
document. The command checks the assembly revision and requires the source JSON
shown during review to match the current stored projection. It records the
reviewed source fingerprint, reason and each changed SKU quantity in audit;
the source projection itself is not edited. A later source check still applies
before closure. Allocation preview uses the approved per-document WMS plan and
the physically confirmed aggregate fact: a single document or a complete
multi-document SKU allocates automatically; a partial shared SKU needs an
explicit Manager split within every document's plan. The allocation becomes
warehouse history only when closure posts it.

The closure check fetches every linked 1C document again, updates
its current projection, and compares it with the stored start snapshot. An
unreadable source, missing posting, changed warehouse or warehouse operation,
unexpected status or deletion mark blocks both roles. A changed receiver or
item plan is shown for Manager review; queue, planned date and direction do
not block closure. The check also compares the aggregate WMS plan with picked
fact, flags known expired groups and previews the document allocation. A
failed GET leaves the former projection visible as historical data, not as a
successful current check. Closure still has to recheck its database state
under the command revision before posting.

The close command performs the fresh check before opening its
stock transaction, then verifies the same source JSON and assembly revision
inside that transaction. It stores an immutable per-document target decision:
the approved WMS plan, allocated SKU quantities, intended `Shipped` status and
reviewed source JSON. Before posting any stock movement, closure asks the
Integration target builder to construct every document's PATCH rows from the
saved source and reviewed state. Missing or insufficient order-reference rows,
or any other locally unbuildable target, blocks the entire closure without
posting stock or saving an exchange target. The builder turns that decision
and the saved original source rows into a concrete 1C PATCH body. It fills each
SKU's original lines in order within their original quantities; an approved
increase can use reviewed source quantities. Unshipped plan remains in
`НеОтгружать` rows. Zero allocation keeps applicable rows as `НеОтгружать`
and empties the basis table. Deleted original lines can be restored from the
saved source with their original requisites and order references. The builder
copies only writable row fields into PATCH. The stock commit does not call 1C.
Both tabular sections are sent in source-line order with consecutive
`LineNumber` values starting at one, encoded as JSON strings. Added split
rows follow the original rows. Read-back matching compares row data in
line-number order and accepts older numbering with gaps.
For a closed assembly, the per-document executor serializes attempts by
Ref_Key. It checks `Posted`, deletion mark and the approved source in a fresh
GET, then records the PATCH request before sending the item tables and
`Отгружен` status. The PATCH response must confirm the status, both tables and
`Posted = true` before WMS calls `/Post`. On retry, fresh GET can confirm a
target already reached by a recorded PATCH request. A source change outside
that request requires Manager review. An explicitly unposted document stops
the exchange. Deletion mark requires restoring and reviewing the document.

Shipment uses the [shared exchange rules](#warehouse-order-posting). The
database checks the order of saved attempts and confirmations. An approved fresh source
increments that document's decision revision and resets exchange progress
while preserving the closed WMS target and stock fact.

«Закрыть и отгрузить» commits the warehouse shipment once, then attempts each unconfirmed 1C document
independently in the same action. Its response receipt distinguishes
replay of a lost answer from a new retry ID after a known failure. The same
Mobile and Web close action retries only unconfirmed documents after warehouse
closure. Any Operator can retry the exchange regardless of who closed the
assembly; the original closing user remains recorded in the closure and audit.
The active list retains the assembly until every document is confirmed.
Per-document stages and errors remain visible in its detail.
For a new discrepancy, the Manager approval
command requires the exact fresh source JSON that was reviewed, records a
reason, and advances only that document's decision revision; the warehouse
fact and target quantities stay fixed.

Cancelling an unclosed picking assembly does not call 1C inside the warehouse
transaction. Source links with no confirmed or intended start PATCH are
released immediately. Sources with a confirmed start or an uncertain PATCH
intent remain linked to the assembly in `CancellationPending`, preventing a
new assembly from taking them. Once the warehouse command commits, WMS attempts
to restore each pending source to `Prepared` through 1C. A retry processes only
sources still linked to the assembly. Return checks the frozen document content
and requires `Posted = true` in the fresh GET and in the PATCH response. It
records PATCH intent before HTTP and confirms the target status and content
from the response. An unchanged document still in `Prepared` after an
unconfirmed start intent can be released based on GET. An actual return uses the
[shared exchange rules](#warehouse-order-posting). An unknown POST result, an
unposted document or an unexpected source change leaves the document linked and
shows the error to the Manager. On confirmation WMS saves the checked
`Prepared` snapshot and releases its link in the same transaction. Cancellation finishes
after all sources and started replenishments are done. The cancellation
request and its reason are audited.

Notification delivery uses an in-memory channel and can be lost on restart.
WMS-to-1C multi-step transitions are not atomic across systems.

## Warehouse order posting

Address picking and store queue transitions use the same OData writer and
confirmation rule. An initial GET checks the current source. WMS usually
verifies the target status, expected content and `Posted = true` from PATCH.
WMS saves the POST request before calling `/Post` and records the successful
HTTP response before confirming locally from the checked snapshot. The normal
path uses that snapshot for local confirmation without another GET.

After an interruption WMS reads the current order again. A saved successful POST
response allows local confirmation once GET matches the target. A rejected POST
can be retried after a fresh source check. A missing POST response or an HTTP
502 or 504 leaves the result unknown and requires Manager review, even when the
source already has the expected status and `Posted = true`. In store queues the
card flags the need for manual review and blocks further scans for that
transition. The writer logs rejected
responses with the Ref_Key, method, status code and bounded error text.
Order readers and the writer log outbound methods, Ref_Key and HTTP results.

Store start sends the working status as the only PATCH field. The store
exchange rechecks with a fresh GET if PATCH returns the target status and
`Posted = true` but the returned content differs. POST requires that GET to
confirm the target status, posting flag and expected content. A subsequent
badge scan can recheck an earlier blocked attempt if PATCH was requested but
unconfirmed and POST never started. A matching GET in the target status
confirms the saved PATCH. For start, a matching GET in the initial status
allows the start PATCH to be sent again.

The store completion adapter applies validated fact by source line number.
Receiving writes the complete `Товары` table with the fact in both quantity
fields. Shipping marks positive fact as `Отгрузить` and keeps the remainder as
`НеОтгружать`. When all quantities match the plan, the PATCH writes the
status and shipment rows. A changed quantity also replaces
`ТоварыПоРаспоряжениям` with the positive fact allocated to the original basis
rows. Before POST the exchange checks the resulting rows and actions against
the saved PATCH target. A table row's optional OData `Ref_Key` is equivalent
to its absence when it matches the parent order. The completion comparison
logs the first differing field name or table position.
Completion checks the current card version. When the working plan differs from
the plan at store start, the operator must confirm reconciliation for that
version. The first accepted attempt retains every original line's plan, fact
and discrepancy reason name. Recovery uses that decision and the original
badge holder. The audit event links to the same transition for the line details.

## Warehouse queue source reads

Successful source imports record an audit event when an order with confirmed
store history returns from its final status to an initial or working status.
The comparison uses the latest confirmed queue status if it is newer than the
stored source. The event records both statuses and the check time in the same
transaction as the source snapshot. An unchanged status keeps the existing
event.

The warehouse queue queries read the last successful receiving snapshot and the
stored current shipping snapshot. A confirmed store transition supplies its
checked 1C snapshot to these queries until a newer successful source import.
This makes the board and print view reflect the transition immediately.
Lists and detail lookups select posted, non-deleted orders within the user's
warehouse scope. The monitor lists initial statuses. Store lists also have
working and completed selections. In the
overview, a warehouse without a configured mode uses the monitor rules.
The working and completed selections include only Store warehouses. An
unfinished completion remains on the working selection while its source is
posted, including when PATCH has already set the final 1C status. The
completed selection returns up to 50 orders of the selected kind, ordered by
WMS confirmation time or by document date when an order was completed in 1C.
Number and warehouse filters apply before that limit. Direct
detail lookup by kind and `Ref_Key` allows any source status within the scope.

Barcode lookup first checks both stored document kinds. If neither is available,
it reads both 1C resources by `Ref_Key`. An empty result is distinct from a
failed read. A unique posted, non-deleted document within the user's warehouse scope
is saved through the existing source import. A shipping source can be first
imported after `Подготовлен`. Attaching it to an address picking assembly still
uses the separate picking eligibility rules.

Detail rows retain the document's line numbers. When a receiving row lacks a
usable 1C line number, its position can identify it on screen. Completion
validation requires an explicit number to match that row when writing fact.
Receiving reads `Количество` and checks it against `КоличествоУпаковок`
when the latter is present. Shipping requires both values to be present and
equal. In a completed shipping document, `НеОтгружать` contributes zero fact when the source
quantities are valid. The original plan is unknown for completed documents
read from the current source snapshot alone. A completion confirmed in WMS
shows the saved original lines, plan, fact and historical reason names.
An empty package reference uses the SKU's base unit and weight. The unit label
uses the imported description and falls back to the full unit name. With a
nonempty package reference, the unit
and weight remain unknown until package metadata is available. Zero fact
contributes zero weight. An order's known weight is partial if any row weight
is unknown.
