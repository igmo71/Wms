# Current receiving and LPN

This page records implemented receiving and putaway behavior.

## Sources and WMS orders

One WMS receiving order has its own ID, immutable human-readable `yyMMdd-HHmmss`
number, and fixed warehouse. The number starts from the creation second in the
WMS server's local time zone; if occupied, creation takes the next free second
under a transaction lock. The actual `CreatedAtUtc` remains unchanged by a
number collision. It may combine
several distinct 1C documents identified by `Ref_Key`. Web can create the order
from free sources; Mobile creates it from the first scanned document and attaches
subsequent scans to the unfinished order. A linked document can open its WMS order.
The mobile queue does not load a list of free 1C documents. Active source links
retain history. If the selected sources exactly match all active links of one
existing order, creation returns that order. Creation records the acting user,
source versions, command receipt, and audit event in the same transaction.
Repeating the same request ID returns its original order without another
creation event.
Receiving notifications update only the 1C source mirror and the current plan
of an already linked WMS order; they never create a WMS order.
The latest successful version supplies each source's own number, date, sender,
warehouse and business operations, and basis document in order details. Their
display values remain properties of individual sources.
The order also stores the common 1C sender GUID independently of the sender
reference type. Creation and attachment require a valid sender GUID and reject
documents from a different sender. After the first posted receiving LPN the
sender stays fixed even if all sources are detached, the LPN is deleted, or the
order is reopened. Before the first posted LPN, detaching the last source clears
the sender so another sender may be selected. Existing orders without a
confirmed sender need separate data review before new attachment.

Successful source checks retain separate source lines and immutable versions.
The current plan sums known contributions by SKU. An unposted, deleted, or
different-warehouse source contributes zero. An unresolved quantity or metadata
makes only the affected known SKU plan unknown; valid plans for other SKUs
remain visible. Former SKU rows remain stored with zero when their contribution
disappears, preserving fact, zero confirmations, and open LPN work. The current
Mobile plan/fact list shows only SKU from the latest versions of linked
sources or active closed LPNs; former SKU without either is hidden. The Web
plan/fact table also shows a stored SKU while it has an open LPN, with its
current plan and stored fact state. A posted
SKU without a current source line remains visible with known plan zero and its
fact. Newly known rows are added. An identical check does not advance
the order revision. A failed check records the error and retains the last
successful version and plan. Source changes do not rewrite the WMS warehouse,
fact, LPNs, movements, or lifecycle status.
If a linked 1C document changes its sender or loses a valid sender GUID,
its new version is rejected as a failed check; the previously accepted version
and plan remain in force.

An Operator may attach a freshly checked source through Mobile to an
unfinished order when its warehouse matches. An Operator may detach one through
Mobile before the first posted receiving LPN. Web source changes require Manager
and a matching preview token, including before the first posted LPN. After
completion, the Web-channel command permits attachment and detachment with the
same Manager requirement. Detaching the last source retains the order and its stored
SKU rows with zero plan. Web Managers can check all linked sources again,
including on a completed order; the view distinguishes an empty source list,
last successful checks, and latest attempt errors. Source changes and manual
checks retain command audit.
The Manager-only source-composition preview checks the target and shows changed
SKU plans before and after, posted fact, and projected excess without changing
the order, fact, or movements. For attachment
it first refreshes the free 1C source. The returned state token covers the order
revision, active links, source versions, and target link.
Stale Web preview state, including a changed fact, is rejected before its changes
are saved. The Web order shows current discrepancies separately from preserved
cycle snapshots and exposes manual source attachment/detachment audit with the
document, actor, and time. Command receipt replay still returns the original
result. Mobile source changes retain their existing
request and receipt behavior.

The Mobile LPN editor lists current order SKU from the order view and offers
manual search of the synchronized catalog by name, code, or barcode. A scanned
barcode resolves against the entire catalog. Adding a catalog SKU creates one
stored order row with known plan zero and unchecked fact; it enters the current
plan/fact list when it appears in a linked source or a receiving LPN is posted.
Repetition does not duplicate it. Later source checks can update that row's plan.
The Mobile order response also reports whether each current SKU has a barcode.
An Operator participating in the active cycle can add a scanned barcode for a
current order SKU through the Mobile API. The command trims and validates the
value, rejects a value assigned to another SKU with that SKU identified, and
records a local association, audit event, and replay receipt together. An
existing pair is left unchanged. The new pair is immediately available to SKU
lookup and does not change stock facts or write to 1C. A concurrent order-state
change rejects the save; barcode imports and manual writes share a database
lock.

## Cycle and receiving work

The active WMS order lifecycle is ready for receiving, in receiving, or received.
Joining checks linked sources and their posting, deletion mark, and warehouse.
The first current-cycle participant selects an active unlocked Receiving
location in the fixed warehouse. Later participants use that same location.
Joining does not write to 1C. Mobile lists unfinished WMS orders for the
selected warehouse; the order screen shows plan and fact separately.

An Operator participating in the current cycle binds an issued label to an open
receiving LPN. Its order,
creator, responsible user, creation time, and original receiving location are
retained. The code cannot be reused for another order, and one employee may
hold several open LPNs. An open receiving LPN has at most one current SKU row
with an absolute nonnegative quantity and optional expiration date. The
responsible Operator may edit or cancel it, including after editing; an Operator
with Manager may edit or cancel another user's open LPN in Mobile. Drafts and
cancellation do not post stock. An Operator in the current cycle may explicitly
confirm a SKU as checked zero when no active LPN contains it. An absent fact
remains unchecked.

The responsible Operator or an Operator with Manager may clear the current SKU,
quantity and expiration date from an open LPN. Clearing requires the LPN revision
shown to the user; a stale revision is rejected. The former item remains marked deleted
for audit, while the LPN stays open and can receive another SKU. Clearing does
not post stock or change the order's received fact.

Closing requires one SKU and a positive quantity. It checks every linked 1C
source first and uses the current plan when that succeeds. On a failed check it
uses the last numeric plan, marked unconfirmed. Plan excess or an unknown plan
requires Manager in addition to Operator in Mobile. The close posts one receipt
at the LPN's original Receiving location, updates the order's checked fact from
closed LPNs, and commits movement, audit, and command receipt together. Concurrent changes to its
decision inputs reject all staged effects. A closed LPN cannot reopen.
When every source has been detached during an active cycle, the known plan is
zero; closing a positive LPN then requires Manager in addition to Operator in
Mobile. A Web Manager may close an open LPN through the same posting command
after confirming the saved SKU, quantity, and date. If the LPN changed since it was
displayed for confirmation, Web closing is rejected and requires a refresh.

The local SKU expiration-tracking flag belongs to WMS. A Web Manager can switch
it with an audit event; catalog imports preserve it. Saving an LPN item or
closing its LPN requires an explicit date when the SKU flag is enabled. Any
supplied date must be at or after the current UTC day.
Closing rechecks a saved date even when the flag is off. Saved dates survive a
later flag change and keep their stock groups separate.

A current-cycle Operator in Mobile or Manager in Web can complete an order when
no receiving LPN is open. Completion tries to check every linked source, then
stores an immutable snapshot of that cycle's stored plan/fact rows, source versions, and check
failure. Discrepancy or unchecked fact does not require Manager approval.
Completion posts no stock and does not write to 1C. A Web Manager may reopen a
completed order as a new cycle with a new location and participant set. Earlier
cycle snapshots, participants, and closed LPNs remain in history; current plan
and fact can change independently of those snapshots.

## Putaway and corrections

Mobile starts putaway from its independent LPN screen by scanning a closed
receiving LPN, including before order completion. Receiving screens do not
offer putaway actions. Mobile takes the single active SKU directly from the
LPN. The operator confirms a positive quantity and scans a destination.
The command moves that quantity from the LPN's original Receiving
location to an active unlocked Storage or Reserve location in the same warehouse. It
checks both the unplaced quantity of that LPN and physical source balance,
retains its SKU and expiration date, and commits the linked movement, history,
audit, and command receipt together. The same commit records the placement fact
for the [replenishment dispatcher](inventory.md#replenishment).
Receiving orders have no placement status
or order-level putaway command. The destination also follows the
[Storage location SKU-mixing rule](inventory.md).
On the Mobile quantity screen, editing or focusing an amount revokes its
confirmation. Finishing input or choosing the entire remainder confirms a
valid positive amount. Scans queued before confirmation cannot post. After a
conflict, an insufficient remainder revokes confirmation. Busy or uncertain
commands use the shared explicit retry flow. A rejected destination leaves the
confirmed quantity available for another scan.

The destination suggestions show active unlocked Storage and Reserve locations with
positive stock of the LPN's SKU first, then locations with a retained zero
balance row for that SKU and no nonzero balances. Locations with negative
balances are not presented as empty; other empty locations are omitted. A
location that prohibits multiple SKUs is omitted while another nonzero SKU
remains in it. A location
with no `PickSequence` follows locations with a sequence; ties use address and
location ID. Suggestions are snapshots; an eligible cell may also be scanned
when absent from the list. Posting rechecks destination purpose, SKU-mixing
permission, topology and lock. The Mobile putaway barcode context
accepts Storage and Reserve destinations; the Storage context used by other
operations remains restricted to Storage. Capacity and storage groups do not
participate.

A Web Manager may correct a closed receiving LPN's quantity, including after
order completion, until its first putaway. The nonnegative replacement keeps
its SKU and expiration date. The difference posts at the original Receiving
location and updates the order fact. An increase is rejected if the saved date
has expired or the current SKU flag requires a date that the LPN lacks; a
decrease remains available. Any putaway blocks correction.

Before deleting a closed LPN, Web previews its receipt, corrections, and
putaways in reverse order with original addresses and dates, plus forecast
balances. A Manager confirms that exact snapshot; changed history or balance
requires a new preview. A negative forecast needs explicit confirmation.
Deletion posts one linked reversal per own movement, retains independent stock
operations, marks the LPN Deleted, and recalculates the order fact. With no
other closed LPN for that SKU, the fact returns to checked zero only when an
earlier explicit zero confirmation exists; otherwise it is unchecked. Deleted
LPNs and their history remain visible.

A Web Manager may delete a receiving order in any active lifecycle state only
when none of its assigned LPNs has ever had a putaway, including an LPN already
marked Deleted. The order remains with its number, terminal Deleted status,
deletion actor and time. All assigned open, closed, and cancelled LPNs become
Deleted; previously deleted LPNs keep their original deletion actor and time.
Outstanding receipt and correction movements are compensated by linked reversal
movements, preserving the original movements and turnover history. Existing
reversals are not repeated. The command updates balances and turnover, resets
current SKU fact according to remaining closed LPNs and explicit zero
confirmations, clears the current source plan, detaches all active 1C source
links, and records audit and command receipt in one transaction. It does not
write to 1C. Detached documents can be used in a new WMS order.

The Manager previews all LPNs, outstanding reversals, and one combined balance
forecast before confirmation. A negative final balance needs explicit
acknowledgement. A changed order, LPN, link, movement, or affected balance
invalidates the preview; repeating the same request ID returns its original
result. Deleted orders remain readable in Web but accept no new receiving,
source, or putaway work. Mobile excludes them from work lists and direct work
reads.

## LPN issuance

`LicensePlateNumber` is the issued-number entity; `lpn` is an acceptable local
abbreviation. Its stored `Code` is used for display, Code 128 barcode payload,
and printed text: `LPN` followed by exactly twelve digits. It is an internal
WMS code, with no GS1/SSCC claim. SQL Server allocates it from a global,
non-cycling sequence. Codes are unique and gaps are allowed.

The Web `/lpn-labels` page issues 1–500 labels and supports searching and
printing under the [LPN access rules](identity.md#identity-and-access).
The list and code search hide labels with status Closed by default.
«Показывать закрытые LPN» includes them in the results.
Issuance saves the batch, labels, one issuance audit event, and the command
receipt atomically. Replay returns the same batch. Printing reads persisted
codes without allocating more or changing stock.
