# WMS architecture

This document describes the implemented code and its detailed engineering
conventions. Project-wide principles live in the
[WMS Constitution](constitution.md).

## Current project map

| Project | Current responsibility |
|---|---|
| `Wms.Domain` | Extracted domain entities, transitions and shared value/result types; no WMS project dependencies. |
| `Wms.Application` | Command execution, catalog imports, receiving, outbound, transfer and inventory-count use cases, shared stock availability and dated posting. References Domain. |
| `Wms.Infrastructure` | EF Core context, configurations, catalog writes, Identity data types and migrations. References Application. |
| `Wms.Integration` | 1C HTTP readers, OData mapping, notification processing and cutover XLSX reading. References Application. |
| `Wms.Contracts` | Shared transport contracts. |
| `Wms.WebApi` | Authenticated Mobile API and 1C integration endpoints. |
| `Wms.WebApp` | Manager and warehouse Web interface. |
| `Wms.Mobile` | Android operator workflows. |
| `Wms.Tests` | Risk-based automated checks. |

The core project references point inward. Application references Domain.
Infrastructure and Integration reference Application. WebApi and WebApp
compose Application, Infrastructure and Integration.
Infrastructure supplies the shared EF context and
command execution store and resolves role membership from Identity during
command execution. Both hosts register the catalog imports and receiving and
shipping readers. WebApi owns the 1C HTTP routes and registers the notification
worker. Mobile consumes `Wms.Contracts`.

WebApi and WebApp each declare the Serilog packages used by their host
configuration. WebApi also declares its HTTP and SQL instrumentation packages.
`Wms.Tests` references Infrastructure directly for database-backed tests.
The Web and Mobile API catalog reads, user name lookups, and operational
location searches use EF query services registered by Infrastructure.
Location lookup criteria belong to Application.
Web inventory balance, movement, and turnover lists and the employee
performance report use Infrastructure queries and Application read contracts.
Web topology administration, manual location holds, and address printing use
Infrastructure services with Application topology contracts. The SKU-mixing
operation uses the Application command executor and the inventory posting store
to lock the same cell row as stock posting and check its nonzero balances.
Web user administration uses an Infrastructure service and Application
contracts. Identity writes resolve UserManager and the EF context in the
same scope so they share the transaction.

## Feature branches

Choose one name for each new feature before creating its branch or worktree.
Use the next available three-digit sequential number followed by a short,
meaningful hyphenated name (`NNN-feature-slug`). Check existing feature
directories, branches and worktrees when allocating the number. Use this exact
name for the Git branch, the worktree directory and, when a specification is
needed, the feature directory under `specs/`.

When preparing a worktree for Mobile debugging in Visual Studio, carry over the
local `Wms.Mobile/Wms.Mobile.csproj.user` from a checkout configured for the
connected physical Android device. The device selection is ignored by Git.
If the source configuration selects an emulator, select the connected device
in Visual Studio instead. Check device availability with `adb devices`.

## Opening stock import

WebApp registers the cutover XLSX reader and the topology and stock preview and
confirmation use cases. The reader supplies source rows to those use cases.

Both confirmations rebuild and verify their preview signature in a serializable
command session. Stock confirmation locks the warehouse's opening-import row
before reading stock state. The final save commits the stage effects, import
record, audit and command receipt. A unique warehouse import record and a
filtered unique index on opening movement recorder lines guard concurrent
saves. Opening movements use the import ID and worksheet row as provenance.
These constraint failures are classified as command conflicts.

The protocol query reads saved stage identities, actors, times and JSON
summaries. A separate live query derives mixed-cell violations from current
nonzero balances. See the [opening stock rules](current/inventory.md#opening-stock-cutover)
for confirmation, reimport and stock effects.

## Direction

Prefer a direct feature-oriented implementation:

```text
UI or HTTP endpoint
  -> application use case
       -> EF Core context for persisted and cross-aggregate state
       -> domain operations for local invariants and transitions
       -> application-owned port when the use case crosses into 1C

1C notification endpoint
  -> Integration.OneS queue and background worker
  -> application import or synchronization use case
```

The application layer owns orchestration and save boundaries. Domain code owns
rules decidable from in-memory state. EF Core is the unit of work; 1C transport
is an adapter. Introduce an abstraction for a demonstrated cohesive
responsibility in a real use case.

## Boundaries

### UI and HTTP

UI owns form and presentation state; endpoints own transport parsing and result
mapping. They call application use cases and do not repeat business rules or use
domain entities as mutable form models. Mobile endpoints decode 1C document
barcodes before passing document ids to application queries.

Web and Mobile sign-in use the shared Identity account query and password
validator. Account eligibility, sorting and password rules are described in
[current identity](current/identity.md).

WebApp loads warehouse queue modes from `WarehouseQueues:Warehouses`, a map
from warehouse GUID to `Store` or `Monitor`. `WarehouseQueueWorkspace` resolves
warehouse access and the applicable modes server-side from the signed-in account.
Warehouse queue reads use the existing snapshot parsers. Receiving headers are
part of the current snapshot JSON, so the receiving list applies its warehouse
and status filters in application memory. Detail reads select the document by
`Ref_Key` before parsing and batch-read SKU and unit data from the catalog.
The interactive board and working card own cancellable five-second timers
for reading the WMS projection. The working card keeps its draft in component
state. The selected order kind, tab and filters travel in the page URLs.
The warehouse queue scanner listener is installed by the board or detail page
after interactive render and released on disposal. It uses a capture-phase
browser handler and the shared 1C document barcode codec.
The print endpoint uses the same scoped order lookup as the card and returns
A4 HTML with the shared document code encoded as Code 128. Automatic printing
loads that page in a same-origin frame on first confirmation. Manual printing
opens it as a standalone page.
Reconciliation uses the plan recorded at start. If a newer 1C import lands
before the automatic print page loads, that page can show the newer plan.

### Application

An application service presents one recognizable use case. It loads state,
queries external facts, invokes domain operations or integrations, obtains time
and user identity, and makes persistence explicit. Database-backed,
authorization, cross-aggregate, and external-system checks remain here.

Application owns the receiving source reader port and shipping source and
execution-sink ports. Receiving notifications invoke source synchronization
directly. UI and endpoints do not compose concrete 1C services.

Organize application code by business feature. Separate command and query
services only when they are distinct public responsibilities; reads needed by a
command remain with that command. Add a type or folder for a distinct
responsibility rather than for each method.

An application use case may be an injectable class. Pass simple inputs as method
parameters; use an immutable command or query for a related set of inputs or
when required by the execution mechanism. Use a separate result type when it
conveys more than one ID or value. Return `OperationResult` for expected errors;
let unexpected failures surface as exceptions. Existing working use cases do
not need a structural rewrite for naming or type layout alone.

### Domain

`PickingAssembly` owns the WMS outbound document identity, responsible operator,
status and operational revision. Its source links retain attach/detach history
and the source JSON used for the working plan; plan lines are unique by assembly,
source and SKU. A filtered database index permits one active link per 1C shipping
order. Assembly relationships now constrain picking reservations and replenishment
tasks; warehouse audit can point directly to the assembly. The existing
`ShippingOrder` remains the 1C source projection after the old picking and
shipping commands were removed. The shipping reader supplies an Application synchronization
use case; the source projection retains its latest raw JSON and check outcome.
Notification handling calls that use case, while the existing warehouse plan
changes only for a linked draft assembly in the same EF transaction.
The source projection reads the order and its two line collections through
split queries in the same serializable transaction. Start progress commands
load the assembly and its source links. Draft plan validation and stock
allocation load the plan lines where they need them. Draft validation reads
the assembly graph through split queries in a serializable transaction.
Allocation loads the selected plan separately under the warehouse allocation
lock. Mobile warehouse checks read the assembly's warehouse ID.
New links and plan lines of an already tracked assembly are explicitly staged
for insertion; source synchronization likewise stages newly added draft lines.
The start use case records its freeze, short execution lease, source PATCH intent
and per-source outcome through command receipts and audit. During each start
attempt the source projection and assembly progress writes share one gate
because both access the assembly and its links. The gate covers local
transactions, and 1C calls for distinct orders run concurrently. The
Integration writer owns the outbound PATCH
and POST protocol. Once confirmations are persisted, each allocation command
takes a warehouse-scoped SQL application lock, selects the next ready assembly,
then locks candidate locations in ID order before rereading stock. It commits
the route reservations, location revisions, assembly status, audit and receipt
together. A repeated start can enter allocation from persisted confirmations.

The `Wms.Picking` activity source records a start summary with the assembly,
request, source counts, result and phase durations. Child spans time the 1C
requests, full EF reads, source projection writes, exchange milestones,
allocation locks, stock reads, route calculation and reservation commit.
Source comparison spans report the names of differing fields. A shipping
notification has its own background span and shares the order's `RefKey`
with the exchange spans.

Pick confirmation and shortage commands also take location locks in ID order.
They include the scanned address and the SKU's stock and reservation locations
so a manual substitution or a shared shortage can update all affected
reservations in a single command.
Confirmation of a replenishment transfer reserves its destination quantity for
the active ordering assembly in the posting transaction, under the same
destination lock.
Plan changes and scanned returns maintain the route reservations within their
command transaction. Closing or accepting cancellation releases outstanding
route reservations in that same warehouse transaction.
The picking query store returns assembly lists and details with the current
responsible user's display name, source check outcomes and WMS plan. Takeover
uses the assembly operational revision and the same command receipt/audit path;
readers observe the new owner on their next refresh.
Mobile picking request and response contracts and endpoint handlers are
registered under Mobile V1 with the dedicated Operator-only policy.
Mobile receiving and picking use the shared 1C document barcode codec in
`Wms.Integration` to convert decimal labels to Ref_Key at the HTTP boundary.
The codec also encodes Ref_Key as decimal text for printing.
Mobile has a picking queue, source-document, SKU, route and fact-entry pages
registered with dependency injection. The shared picking process
retains one ClientRequestId and its exact command input through an uncertain
HTTP response, then fetches the assembly before clearing the pending command.
The main navigation opens the replacement picking assembly queue; the old
Mobile shipping pages, contracts and endpoints have been removed.
The outbound fact schema has dated picking entries, per-source SKU allocations,
one immutable closure record per assembly, and one exchange target per
assembly/source. The closure factory compares aggregate fact and allocation
per SKU and rejects movements for a zero fact. Exchange targets retain the
reviewed source, neutral WMS target decision, status and independent PATCH/POST
progress. The target decision stores approved SKU plans and allocated fact;
the Integration adapter derives concrete 1C rows for PATCH. Domain transitions
and a database stage constraint require PATCH confirmation before POST
confirmation; an approved new source review advances only that target's
decision revision. The close command
uses the shared posting handler and the command executor's transaction to
commit stock issues, reservations, holds, allocation, target decisions, audit
and receipt together. It does not hold a database transaction across the fresh
1C GET. The per-document exchange executor holds a session-owned SQL
application lock for the Ref_Key across its HTTP calls, with no warehouse
transaction open during those calls. Short command transactions persist each
PATCH/POST confirmation or error with audit and receipt. A combined application
command uses the close command's receipt for warehouse posting and records a
separate response receipt after independent document attempts. Mobile and Web
close actions call this combined command.
Cancellation return progress lives on each active source link, and the same
per-document SQL application lock serializes its 1C calls. PATCH intent is
committed before HTTP; short command transactions persist return confirmations
and release the active source link only after the return is verified.
Application has a pure address comparer and picking-route builder over the
shared stock-availability view and supplied location metadata. The builder
keeps FEFO before cell-clearing choices, selects only fully available one-SKU
reserve cells for direct pallet picking, and reports unmet quantities. Initial
allocation uses free quantities. The working route and replenishment use the
same calculation restricted to the current assembly's route reservations.
Physical confirmation repeats stock and location checks in its own command.

The outbound domain model distinguishes route reservations (`PickingRouteReservation`),
confirmed-pick reservations (`PickingReservation`), reported shortages
(`StockShortage`), and whole-location holds (`StorageLocationLock`).
A route reservation stores positive quantity for one assembly and stock group.
Its unique index includes groups with an unknown expiration date.
Each shortage has a required foreign key to its picking assembly.
Picking and replenishment have separate hold owner types. The replenishment
aggregate stores source cycles, dated transfers and per-assembly contributions.
Each transfer links to one inventory movement and stores the original route
allocation by assembly. SQL Server enforces at most one open replenishment
task per warehouse and SKU with a unique filtered index covering Ordered and
InProgress. Task numbers have their own global unique index and are allocated
under a transaction-owned number lock acquired after the relevant SKU locks,
including numbers already staged in the command. A link from cancellation to
an open replenishment source cycle persists until the source is returned.

Picking start acquires the warehouse start lock, then replenishment pair locks
in SKU order and the route location locks. It runs the replenishment dispatcher
in the allocation transaction with the staged route and assembly. Commands
that update the replenishment aggregate and the event consumer acquire the
same pair lock before reading live stock and task state. Stock-changing
commands without a synchronous reconciliation stage a durable fact in their
own command session. The fact carries the source command key, resource and
warehouse/SKU pair. A unique index guards against duplicate publication.
When reconciliation completes a started task between source cycles, it stages
a completion fact in the same transaction. Source return stages its own fact
after releasing the hold. A successor order is evaluated after the terminal
task state is committed.
The WebApi worker reads the shared database, reconciles from current state
and records processing, audit and the receipt in one transaction. Failures
leave the fact available for delayed retry.

The shared stock-availability reader and reservation store live in Infrastructure,
behind Application-owned interfaces. Reservation and hold writes use a transaction
with an update/serializable hold on the existing location row before reading the
affected stock group. This protects empty reservation groups without serializing
unrelated groups through a warehouse-wide range read. The owning location revision
advances with every reservation or hold change. Queries include staged changes from
the same EF context when a command performs several actions before its final save.
Read-only route and replenishment queries load availability for their SKU set in
batches of at most 500, without EF tracking, and share location and hold reads
across that set. These SQL reads project only stock-group keys and quantities,
the route reservation's assembly ID, confirmed reservation entry/assembly IDs
and author, location ID/code/name, and hold
owner/reason/author. Active shortage projections calculate blocked quantity
as expected minus found; they omit report comments, lifecycle timestamps and
row versions. Availability is assembled by warehouse, location, SKU and nullable
expiration date using indexed in-memory lookups. Command-session reads retain tracking and include staged changes before the
final save. Replenishment reads location metadata for the availability set
and counts distinct SKU across all positive balances in those locations.
Command-session location views use the same staged hold state as stock
availability. Source return updates the next-source recommendation within
its transaction after releasing the current hold. Source ranking groups the
eligible supply by cell independently of the demand coverage order.
The dispatcher and assembly read model share the calculation of FEFO coverage
from free Storage stock. The assembly read model displays the currently usable
route, live contributions and uncovered demand. Historical task and movement
projections read the recorded contribution and allocation links.
Positive replenishment postings and positive step corrections calculate
actual assembly shortages before and after the staged stock and route changes.
The covering task reference is upserted into `PickingReplenishmentResults`
with a composite assembly/SKU key in the same posting transaction, under the
warehouse/SKU lock. Mobile assembly reads project open tasks and retained
results separately from formal contributions, with batched SKU queries.
Warehouse closure captures the same replenishment projection in its existing
serializable command session, including work rows, stock, shared demand and
task/result reads, before posting the shipment or releasing reservations.
The versioned `ShortagesSnapshotJson` on the one `PickingClosure` stores the
immutable projection with the closure timestamp. Closed assembly replenishment
reads use that stored projection and the closed assembly header. They require
Operator access and preserve the original numbers and quantities through later
stock, task and exchange changes.

Mobile assembly lookups use a separate overview projection: header with worker
display name, active source statuses with exchange errors, and the WMS plan.
These are three read-only SQL projections without loading source JSON or imported
document lines. The full Web detail projection continues to serve Manager review.

Domain operations own local invariants and transitions, accept time and user
identity as inputs, and expose controlled state rather than public mutation.
Domain code does not depend on commands, EF Core, UI, or 1C DTOs.

Use rich lifecycle behavior for WMS-owned and integrated-process aggregates.
Inventory facts have controlled creation and immutable posted history.
1C-owned catalogs are simple import models.

### Persistence and integration

EF configuration describes the persistence mapping. The single
`ApplicationDbContext` and its migration chain belong to `Wms.Infrastructure`
under the `Wms.Data` namespace.
`Integration.OneS` owns OData DTOs, metadata names, protocol statuses,
notification dispatch and HTTP mechanics. Its implementations use 1C names.
Application ports use WMS terminology. The catalog HTTP client shares
`OneCClient` configuration with the other 1C readers and traces source reads.
Application coordinates catalog imports and their batches through source and
store ports. Infrastructure applies the imported fields and persists them.
`OneSDocumentWriter` sends PATCH and `/Post` for receiving and shipping orders.
The writer records the HTTP status when received and exposes the updated
document, status and flags from readable PATCH bodies. The shipping adapter
uses the same document parser for GET and PATCH responses for assembly start,
shipment and cancellation. Application commands own transition and recovery
decisions. Assembly source links record the milestones for start and cancellation,
and shipment targets record the milestones for closure. Both keep the POST request, successful
response and local confirmation separate in short command transactions.
Warehouse queue transitions can persist an intent, its source snapshot and
target, PATCH and POST milestones, and the verified result. A filtered index
allows one unfinished transition per document, and a second uniqueness rule
keeps one transition per action and cycle. The transition store shares the shipping
exchange session lock by Ref_Key. Final confirmation uses `CommandExecutor`
to commit the transition, the original badge holder's audit event and the
session's command receipt together.
`WarehouseQueueOrderExchange` advances the saved transition under that lock.
`WarehouseQueueOrderSource` uses the existing readers and shared writer.
It checks the reviewed source and the saved target independently. For
completion, `WarehouseQueueTargetBuilder` builds the PATCH from validated
source line facts, reusing shipping row and basis allocation logic.
Queue order detail exposes a fingerprint of the stored document snapshot.
`StartWarehouseQueueOrder` compares that fingerprint before creating a new
attempt and loads the reviewed snapshot from server storage. The exchange checks
for an existing address receiving or picking link under the document lock.
`WarehouseQueueQueryStore` compares the working rows with the plan at store
start. `CompleteWarehouseQueueOrder` checks the same changes and reconciliation
version that the card shows. `ValidateWarehouseQueueCompletion` checks explicit 1C line numbers and
captures the reason name. The saved completion target contains the exact
PATCH and the validated local line facts. Only the PATCH goes to 1C. The
confirmation audit links to the saved target through the transition.
The employee report filters confirmed store transitions in the database and
reads the accepted rows from those targets. It combines them with the existing
address-picking report data before applying the shared ordering and paging.
The 1C SKU barcode adapter passes a complete source read to the
Application barcode synchronization use case. Infrastructure coordinates
barcode mutations across hosts with a database session lock and reconciles one
source scope atomically. This also prevents an older overlapping import read
from committing after a newer one.
Mobile barcode additions and Web local removals use the same lock through
their command receipt and audit save.

Commands using the Application executor and its Infrastructure store look up
the receipt before the operation. One EF save commits staged business state,
audit events, and the receipt.
The inventory posting handler locks the affected location rows in stable
order and loads tracked four-dimensional balances, reservations and shortages
through the Infrastructure store bound to that command session. It stages the
movement, balance changes and turnovers for the executor's single commit.
Receiving LPN closure and putaway use this handler. It also supports picking
issues, replenishment transfers, intra-warehouse transfers, stock corrections and inventory counts with
distinct recorder types. An authorized posting owner can use its own hold. A picking issue completes
the exact entry's reservation, while replenishment keeps its source hold until
the pallet-return command. Inventory count commands acquire the common cell row
lock before reading or changing the held draft. Count lines have a unique
document/SKU/nullable-expiration key. The count command validates the final cell
composition before staging movements through the shared handler. Count and
SKU-mixing audit events reference their cell.
Web inventory count history uses Application report contracts and an EF read
store. The detail read identifies count audit events by the cell and exact
InventoryCountId recorded in event JSON. Manager and Operator draft-deletion
entries share the command effect with distinct receipt and audit command types.
WebApp generates count report Excel files using ClosedXML from Application read
results. The export endpoints apply the same report filters and permissions;
the read transaction ends before workbook serialization.

Direct transfers use one Application command with both locations locked in ID
order. It compares the source composition snapshot and checks final SKU mixing
before staging the transfer and all its rows through the shared posting handler.
The command receipt points to the one transfer. Web transfer history uses posted
inventory movements and their recorder links.
LPN issuance uses the Application command executor. It stages the batch and
its labels and records one issuance audit event with the command receipt.
The audit references one label and records the batch ID and quantity.
SQL Server assigns the label codes on save. Web list and print requests
read those codes through Infrastructure.

The executor also handles a concurrent copy that reaches an expected rejection
after the winning copy changed the stock. It disposes its session before looking
up the winning receipt, and returns that recorded result when the request hash
matches. Recognized stock conflicts raised during the command operation follow
the same recovery as conflicts during the final save.
An EF optimistic concurrency failure during that final save is a command
conflict for any tracked entity. SQL deadlocks and known unique-index collisions
are also reported as conflicts, including when EF wraps their exceptions.
Persisted command types are stable strings, not CLR type names. Hashes use only
deterministic semantic input; Mobile V1 hash compatibility is preserved.

`CommandReceipts` is keyed by user, command type and request id and stores the
request hash and result resource id. An id reused with different input conflicts.
Hashes describe original input, never resolved database state. Mobile V1 retains
the `ClientRequestId` name; schema renames preserve existing receipt keys,
types, hashes and results. Location barcode parsing may precede the application
command at the API boundary; inventory-count barcode resolution follows receipt lookup.

The active receiving completion command checks linked source mirrors and saves
an immutable cycle decision without posting stock. Receiving LPN close posts
the receipt, and putaway posts each placement through the new executor.
`CloseAndShipPickingAssembly` invokes picking closure to post the warehouse
shipment and save per-document exchange targets atomically. It then attempts
1C PATCH and POST through per-document serialization and short database
commands. The same entry point retries pending exchange on closed assemblies.

Warehouse commands do not expose staging methods for Mobile receipt
orchestration. Use business-named private helpers only where they clarify
substantial logic. Administrative mutations and synchronization operations
retain their own explicit save boundaries.

Migrations are immutable after they may have reached a non-disposable database.
Schema correction then requires a new migration. Replacing history is permitted
only for an explicit pre-production baseline reset of every affected database.
The EF Core SQL Server provider uses compatibility level 120 for the reported
SQL Server 12.x deployment; SQL-dependent integration tests use the same level.
EF excludes SQL parameter values from diagnostics by default. Local diagnostics
can include them with the `Diagnostics:EnableSensitiveSqlLogging` setting.
Infrastructure references the SQL Server driver directly. WebApi, WebApp and
the database tests receive the same driver version through Infrastructure.
EF migrations are created and applied with EF commands; generated files are
reviewed, not edited manually. Migrations must avoid syntax introduced after
SQL Server 2014.

Use optimistic concurrency only where a stale save threatens a documented
invariant. Shared-resource coordination may use a targeted operational revision.
The new receiving work store provides EF concurrency guards for the plan
quantity of an order SKU row and the SKU expiration flag. A caller can mark
both loaded properties for conditional update in its final save; a changed
input then rejects every staged effect of that command.
Receiving order creation allocates its human-readable number under a
transaction-scoped SQL application lock and `Serializable` isolation. A unique
index and format constraint protect persisted numbers; number, source links,
receipt, and audit commit together. Web source-composition commands compare a
preview token after receipt lookup and guard the order revision and source
versions in the final save, so changed decision inputs reject the command.
Receiving close also conditionally writes the loaded source version and last
successful check time, so a concurrent 1C refresh invalidates the close before
its movement, audit and command receipt are committed.
Only recognized concurrency failures and named constraint violations become
business conflicts. Other persistence failures remain exceptions.
Infrastructure classifies conflicts for topology and imported warehouse
saves. Its command store classifies stock write conflicts before the
Application executor maps them to command conflicts. Application has no EF
dependency.

## Commands, validation, and outcomes

A command is an immutable application input. Introduce one for related inputs,
cross-field rules, or a meaningful editable boundary; keep a few obvious
parameters as parameters. `Request` is reserved for UI, HTTP, or integration
transport.

Place a rule at the lowest layer with enough information:

1. value object — valid construction;
2. command — input combinations;
3. domain operation — local transition;
4. application service — database, authorization, integration, or
   cross-aggregate state;
5. database constraint — final concurrent integrity.

A repeated database-backed eligibility rule may become one narrow named policy.
It does not own workflow, quantity, or persistence.

`OperationResult` and `OperationError` represent expected invalid input, missing
records, and business conflicts across domain, application, and integration.
Errors carry an informative user-facing message. Unexpected infrastructure or
programming failures remain exceptions and are handled at the outer boundary.

## Client organization

Web reads the active default warehouse through `CurrentUserWarehouse` and
`WarehouseQueries`. Each page keeps its own selection. Web
`DocumentStatusText` and Mobile `DocumentStatusSymbols` own status presentation
for their clients.

MAUI pages are grouped by operator workflow. Scanner adapters, feature HTTP
clients, session handling, and platform helpers remain technical components.
The shared `QuantityInput` layout adds decimal quantity step buttons around each
workflow's native `Entry` and preserves its data bindings and input events.
The Mobile project is the source of truth for build profiles. It embeds the API
origin and environment label in assembly metadata alongside the build's Android
identity. Navigation titles show the label in the page title or in the
page's existing title view. Build and installation commands belong in the
[staging runbook](../runbooks/staging.md#5-mobile).

Application-wide MAUI styles in `Wms.Mobile/Resources/Styles` own shared
workflow spacing, headings, cards, and control roles. Document pages use
`DocumentPageTitle` for the workflow name and document number. A page owns its
control layout, including the scrollable work area and fixed actions.
Picking SKU, shortages and route screens build their variable-height cards
directly from the loaded rows, creating optional views only when needed. The
cards are attached to a `ScrollView` within the `RefreshView` as one list.
Picking SKU card actions, including the fact and return pages, use bundled Material Symbols Outlined SVG assets under
`Wms.Mobile/Resources/Images/material_*.svg`, converted by MAUI at build time.
Asset comments retain upstream provenance and local modifications; the Apache 2.0
license is packaged in `Resources/Raw/material-symbols-license.txt`.
Feature clients and Mobile V1 contract source files are grouped by business
feature over one authenticated transport.
The Mobile stock information endpoint uses a dedicated EF read projection over
inventory balances. See [stock information](current/inventory.md#stock-information).
One singleton `CachedMobileSessionStore` wraps secure-storage persistence for
both the identity client and authentication handler. It caches the immutable
session snapshot and serializes initial reads and writes; its implementation
uses no MAUI APIs. Session restoration, expiration and invalidation rules belong
to [identity](current/identity.md).
Picking performance diagnostics use monotonic client timers and operation scopes
flowing through asynchronous calls. The transport and diagnostic collector are
platform independent. The collector exposes `INotifyPropertyChanged`; the MAUI
diagnostic view registers delivery of updates on the UI thread. Authentication,
transport, and picking and replenishment feature clients do not capture the UI
synchronization context across asynchronous waits. Pages resume on the UI thread
to apply the results. The shared
transport counts logical API calls,
including failed attempts, and accumulates their duration; successful response
JSON deserialization and page preparation belong to total operation time.
Nested loads contribute to their enclosing operation, including loads started
by navigation lifecycle callbacks. The diagnostic display retains the latest
load and action independently in memory. The packaged Mobile setting enables
client timers, measurement scopes and display together. See the
[diagnostic display](current/clients.md#loading-and-diagnostics).
Each operation retains its individual logical calls in start order, with start
offset, method, duration and status, for the expandable diagnostic display. Displayed paths omit
the common Mobile V1 prefix, query values and fragments, and replace GUID path
segments with `{id}`; headers and request or response bodies are not retained.
HTTP duration includes authentication refresh inside a logical call; it is not
a count of underlying network exchanges or database commands. Summed HTTP time
can exceed elapsed time for concurrent calls. Measurements do not capture frame
rendering or add server requests.
Measured Mobile V1 calls set `X-Wms-Measure-Duration: 1`. The API returns
`X-Wms-Server-Duration-Ms` only for these requests, in invariant-culture
milliseconds from before authentication through the response's `OnStarting`
callback. This measures processing until headers
start, not full response delivery or SQL alone. The Mobile authentication
handler records session-preparation duration in local
`HttpRequestMessage.Options`. This includes secure-storage reads and token
refresh or wait. The display marks token refresh attempts. Session and server
durations are optional components of the logical call's HTTP duration.
The handler also records a monotonic timestamp when response headers become
available to it. The transport splits HTTP duration into the time up to that
timestamp, including session preparation and server processing, and the time
after it, including response-buffer delivery and transport completion.
Transport diagnostics ignore invalid or out-of-range timing headers.

Mobile V1 preserves numeric values of existing location contexts.
`PutawayDestination` and `TransferCell` resolve Storage or Reserve and return
the actual zone type. Picking uses its own source
inspection endpoint to check Storage or Reserve under the
[picking rules](current/inventory.md#picking).
Receiving reads use separate Mobile queue, Web list, Mobile detail, and full
order queries. Mobile detail omits cycle history and destination-address data
used only by Web while preserving the Mobile V1 response.

A page retains controls, modes, scanner lifecycle, navigation, dialogs, and
rendering. Distinct operator tasks use separate mobile screens with explicit
navigation; sibling screens replace each other in the navigation stack when
Back should return to their common parent. A concrete feature process may own
retry-aware API sequences and stable request ids when that materially clarifies
the page.

Web and Mobile retain the original command inputs, request id and user for
explicit retry after transport failure, `408`, `5xx` or an unreadable successful
response. Success or definitive business/client rejection releases the attempt;
conflicting inputs and actions remain disabled while it is active or uncertain.
Recovery lasts only for the live page/process or Interactive Server component:
reload/recreation reads current server state and does not recover or replay the
old intent automatically. Mobile error codes remain `invalid_command`,
`resource_not_found`, `request_conflict` and `command_failed`.

Mobile transport converts HTTP timeout cancellation into `HttpRequestException`,
so existing uncertain-result handlers retain the command for explicit retry.
Explicit cancellation of the caller's token remains `OperationCanceledException`;
it is not a business rejection or evidence that a dispatched command did not
commit. The transport never retries automatically.

A multi-page workflow passes its retry process along the navigation chain rather
than making it an application singleton. One unresolved command retains its
original inputs and request id; refresh may update the display without replacing
that intent. Retry remains available while conflicting actions and back
navigation are blocked. The process is not persisted across a restart.

Treat roughly 300 lines as a review signal, not a limit. Extract a
business-named or clearly technical cohesive responsibility only when it
reduces the context required to follow the primary path. Keep cohesive
algorithms and aggregates intact.

## Conventions

- User-visible messages and expected-operation errors are in Russian; external
  protocol values keep their original spelling.
- Cross-project and deliberate assembly boundaries are `public`; implementation
  details are `internal`.
- Verification is proportional to change risk. Schema changes require a
  migration and migration-drift check; the task specification defines any
  additional checks.

## Testing strategy

This section owns the project's testing policy. `Wms.Tests` is the only
automated test project and uses xUnit. Keep only the minimum tests needed to
protect critical warehouse state. Coverage percentage, test count and a test
for every feature are not objectives. Routine changes default to no new test.

Before adding a test, identify the concrete failure it prevents, its material
consequence, and why existing tests do not already protect it. Justified risks
include lost or duplicated stock, data loss, non-atomic posting, unsafe replay,
and database constraint or concurrency failures. A changed file, new handler,
or conceivable edge case alone is not a reason to add a test.

Prefer integration tests with disposable SQL Server LocalDB databases when the
guarantee depends on EF Core, migrations, constraints, transactions, optimistic
concurrency, `InventoryBalance`, `InventoryMovement`, `InventoryTurnover`, or
`CommandReceipt`. Use a unit/domain test only when the complete invariant lives
in memory. UI, device, printer, and live-1C checks remain explicit developer
verification unless a task specifically automates them.

Cross-cutting command guarantees are tested once around `CommandExecutor` and
must not be repeated in every vertical slice. Feature tests protect only their
own business invariant. Do not add tests for trivial CRUD, accessors,
constructors, straightforward mapping, framework behavior, or multiple inputs
that exercise the same rule. Prefer extending a relevant existing scenario
over creating another suite, provided it keeps one clear purpose. Use the
smallest test that demonstrates the distinct risk; a feature may ship without
a new test when existing protection is sufficient. Do not expand test helpers
or infrastructure unless the necessary test requires it.

Execution ownership and verification checkpoints are specified in
[`AGENTS.md`](../../AGENTS.md). Local setup and commands belong in
[`Wms.Tests/README.md`](../../Wms.Tests/README.md).
