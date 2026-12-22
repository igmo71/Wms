# Current client behavior

This page describes the implemented Web and Mobile interfaces.

## Shared behavior

Web and Mobile use `SKU` and `LPN` in user-facing labels and messages. LPN
status wording treats the number as masculine (for example, «Открыт» and
«Закрыт»). Integration identifiers and 1C field names retain their source names.
SKU lists and SKU search results in Web and Mobile default to ascending displayed
SKU name. Server-paged views apply that order before paging. Web grids honor an
explicit sort chosen by the user. Lists of inventory movements and other event
history retain their event order.
Search fields provide a clear button. Clearing removes the current search
filter or resets the search results when a query is required.
SKU quantity editors accept manual decimal entry and provide controls that add
or subtract one unit. Web uses numeric spin buttons and the warehouse queue fact
editor offers adjacent increment and decrement buttons. TSD places a minus and
plus button around the quantity field. Increasing an empty field enters one,
and decreasing is bounded at zero. TSD prevents an increment past the known
quantity limit for putaway, transfers, replenishment, whole-pallet picking and
a return from picking. The controls follow the editor's availability and
pending-command state. In putaway, a button adjustment confirms the edited
quantity and enables the destination scan when the quantity is valid.
The Web SKU catalog and document views preserve spaces in displayed SKU names
so operators can copy a name into the catalog search. The catalog matches a
substring of the stored name, including its spaces, before server paging.

Administrators open «Переход со старой WMS» from «Конфигурация». They review
and confirm topology first, then select an XLSX file to preview and confirm
opening stock after SKU synchronization. The page lists blocking issues by
reason and shows warnings for mixed cells that need manual correction.
The Administrator acknowledges the warnings before confirming. The saved
protocol includes each stage's source hash, actor, time, accepted and excluded
counts, approved exceptions, and each imported mixed cell's current violation
status. It is available after selecting the warehouse again. A new stock preview
requires selecting the file again. See the
[opening stock rules](inventory.md#opening-stock-cutover).

Operator SKU cards and lists in receiving, putaway, picking and mobile stock
information provide an «i» action for
[availability for new work](inventory.md#stock-availability) by cell
and expiration group in the selected warehouse. The report shows the accounting
balance separately when it differs from «Доступно». The unit appears once or is
marked unknown. The Web receiving plan and LPN rows use the same view. In Web
shipping, «План - Факт»
and the selected 1C shipping document's SKU table open it from their first column.
Mobile reads it through an Operator-only endpoint; Web uses the shared
application availability query with the same role check.

Mobile is online-only. Urovo ScanWedge intent input and the ML Kit camera
fallback implement one scanner boundary; operational screens prefer the
embedded scanner when available. Manual SKU search, where present, uses name,
code, or barcode and rejoins the same operation as scanning. Decimal 1C GUID
barcodes accept and normalize leading zeroes.

The receiving putaway destination scan accepts Комплектация and Хранение cells.

The Urovo ScanWedge profile must emit barcode data through its broadcast Intent
only. Simultaneous keyboard-wedge output is disabled because its trailing Enter
can activate a focused UI action after the Intent scan has already navigated.
Scanner-driven pages ignore queued scan callbacks from a previous period of
page activity, including after leaving and returning to the same live page.

### Document status and quantity comparisons

Operational document lists and details in Web and Mobile use status symbols
alongside the workflow's status text when space allows. Compact lists can place
the symbol next to the number with a screen-reader description. The blue «◇»
means waiting, amber «○» means in progress, and green «✓» means completed.
Red «⚠» signals a failed check or exchange that needs attention, «⊘» a
cancellation, and «×» a deletion. Outlined symbols use bold weight for legibility.
Shipping keeps the assembly status and its 1C exchange status distinct.

A green «✓» beside a recorded fact marks a match with the workflow's target.
Receiving uses the active plan, picking the assembly plan, and inventory
counting the expected physical shelf quantity. A recorded zero can match, and
an empty fact is distinct from a recorded zero. Receiving also shows «≠» for
a checked difference and «?» for an unchecked fact.

### Mobile document screens

The navigation title next to Back shows the workflow name on the main screen,
usually its document list. The document and its working pages add the document
number to that title. A short heading inside the page can identify a step when
the content alone does not make it clear. Document navigation titles are
left-aligned. Where the screen shows both status and
operator, the first row places status on the left and the operator's name on
the right. The name uses the space that remains after the status.
Receiving and picking use the SKU list's text size for the status row.

Work lists scroll above the fixed action area. Document sections occupy fixed
positions in the lower navigation bar. The current section is visible and
disabled, and the document number and status identify the open document.
Section buttons in receiving and picking share the same type and dimensions.
Available section buttons use the same theme colors as primary actions.
Disabled buttons use the app's shared gray palette. Section icons are
contrasted with their current background in both themes. Pending or
unavailable work can disable other sections too. When an action
takes time, a native activity spinner appears by the actions with any operation
error. Swipe refresh uses its own native spinner. Camera
actions use a barcode icon with a text label. SKU availability actions use the
same information icon in receiving, putaway and picking.

When the server confirms the final action and the operator has no next step
in the document, Mobile goes straight back to the refreshed work list.
The workflow can still ask for confirmation before submitting the action.

Receiving shows progress by the number of current SKU lines with recorded fact.
Inventory counting shows counted lines out of the total. Replenishment shows
the order, actual transferred quantity and remaining contributions. Task detail
includes a progress bar when the ordered quantity is positive.

## Web topology

Managers open «Топология» from «Справочники». The tree renders visible rows
in a scrollable viewport. «Только мульти-SKU» displays cells permitting several
SKUs with their expanded parent paths and follows the deactivated-cell filter.
For an active Комплектация or Хранение cell, the card displays and edits the
[mixing permission](inventory.md#cell-holds-and-sku-mixing) through the
«Разрешить несколько SKU» switch. A rejected change restores its saved value.
A confirmed change refreshes the tree, removing a cell from the
filtered view when its permission is disabled. Locked cells show their status
in the tree.
The selected cell's card shows the lock reason and time, and resolves the
employee name on selection. A lookup failure leaves the recorded account
identifier visible.

## Web LPN list

The «LPN» page at `/lpn-labels` lists all label statuses by default and is
paginated by issuance batch. Each row shows the code, status, linked WMS receiving
order and warehouse, active SKU, quantity in its base unit, expiration date,
placement state, responsible employee, closing employee and local closing time,
and issuance employee and local issuance time. The order number links to its
card. Missing values use a dash. A selected SKU without a date shows «Не указан».
A previously closed LPN shows its historical placement state with «Не размещён»
when no putaway exists, «Частично размещён» when some quantity was placed, or
«Полностью размещён» when all was placed. The state survives deletion. Labels
without a posted receipt show a dash.

Combined filters cover code, LPN status, WMS order number, warehouse, responsible
employee, SKU name or code, placement state and inclusive local closing dates.
Selection is applied to matching rows across all batches before pagination.
Code search updates after a short pause in typing. Entering a complete LPN code
clears the other filters. A user can clear all filters together. Changing filters
returns to the first page, as does a successful label issuance with filters reset.

A Manager can delete a closed LPN in a non-deleted receiving order directly from
the list, using the same [deletion rules](receiving.md#putaway-and-corrections)
and preview dialog as on the order card. The list reloads with its active filters
when deletion succeeds. Uncertain confirmation retains the request ID for retry.
Each label row has A4 and 100 × 50 mm roll print actions, and one shared cell
offers both formats for the entire batch, even when filters hide some labels.

## Web label printing

LPN and storage location labels open in a separate preview tab. The tab closes
when the browser's print dialog finishes, including when printing is cancelled.
The roll layout prints one label per page with the Code 128 barcode
and LPN number centered on the label. The printer handles the gap between
labels through its media settings.

## Inventory count

Web and TSD «Инвентаризация» show signed accounting stock, confirmed picks
awaiting shipment, expected shelf quantity and counted fact by SKU and
expiration group. Open drafts also show current route reservations and cell
hold information. The displayed expected shelf quantity has a minimum of zero.

Web provides a history of count documents with a calendar period, warehouse,
zone, address area, employee, SKU, status and discrepancy filters. A fresh
open uses the available default warehouse from the user's profile and the
current calendar month. The all-warehouses selection and applied filters
survive navigation to the document and back. The open-drafts filter includes
older unfinished counts. History totals count posted documents, distinct cells,
and posted documents with and without discrepancies within the selection.
When filtering by SKU, discrepancy indicators and totals refer to that SKU.
The read-only document card shows all item groups, opening and posting actors,
available audit events and posted correcting movements. A Manager can delete
an open draft after confirmation and retry an uncertain deletion with its
original request. The card warns of held-cell shipment restrictions when there
are confirmed picks.

The coverage view uses the active count-eligible cells in the selected
warehouse, zone and address area, including empty cells. It counts distinct
cells with a posted count during the selected period, shows the number of
counts in each cell and the last posted count across the available history.
The coverage total is independent of the displayed All, Counted or Missed
mode and of employee or SKU selection. Current open drafts show their latest
recorded action and link to the document. Other holds and unresolved shortages
are displayed together with their reasons. These cells remain in the coverage
denominator. Print lists all missed cells in address order with their current
state and formation time, regardless of the visible table page.

The discrepancies view groups nonzero posted count corrections by SKU for the
calendar period. Shortages sum the absolute negative corrections and surpluses
sum positive corrections. The net is surplus minus shortage, so a SKU with
offsetting corrections remains visible even when the net is zero. The affected
cell count is distinct by cell. Each original count line contributes once,
including corrections split into several movements. Employee and SKU filters
are shared with history. Detail shows the underlying cell, warehouse, expiration
group, signed correction, posting time and employee with a link to the count
document. Returning restores the selected SKU, filters and detail page.

Each Web count report exports an Excel workbook with the applied filters, all
matching rows and the relevant totals, independent of screen pagination.
Coverage respects the selected mode and includes the current cell state.
Discrepancies exports the full filtered SKU summary and corresponding
individual count lines in the same workbook and read snapshot, including when
a SKU's detail is open. Dates and ordinary warehouse quantities are Excel
values; exceptionally large aggregates that exceed Excel's numeric precision
retain their exact value as text. Tables exceeding the worksheet row limit
continue on additional numbered sheets. An exceptionally long list of cell
shortages continues on a separate shortage-detail sheet.

TSD performs the count. A scan adds one to the confirmed group. When a date is
required, the operator can choose an existing date, enter the label date or
select «Срок неизвестен». Manual search opens from the toolbar and can add a
discovered group and set its quantity. The SKU cards show each quantity on its
own row and the unit beside the SKU name. Posting, draft deletion and quantity
confirmation stay below the scrolling content. The loading indicator has a
fixed space above those actions. Posting opens a read-only, compact preview of
the same SKU cards. On success, TSD returns to the inventory count list.
See the [count rules](other-workflows.md#inventory-count).

## Inventory transfer

TSD opens the transfer screen for the selected warehouse. The first cell scan
shows SKU cards with accounting and available quantities by expiration group.
The quantity starts with the available balance, and zero excludes that group.
The second cell scan sets the destination. The route uses the replenishment
direction icons and large addresses, with a change action beside each cell.
One confirmation posts the selected
groups. During an uncertain result, TSD retains the exact request for retry.
A stale source requires a fresh snapshot and confirmation.

Web «Перемещения» lists posted manual transfers and replenishment steps with
type, operator, dates, locations, SKU, expiration, quantity and origin.
Warehouse, period, location, SKU and type filters apply before pagination.
A manual origin opens all rows of the transfer. A replenishment origin opens
the posted step, its per-assembly allocation and corrections, with links to the
contributing assemblies and other steps of the same task.
## Mobile stock information

The TSD home screen opens «Информация» with the shared warehouse selection.
The screen accepts a scan from the embedded scanner or camera. A cell barcode
shows its SKUs with quantities and base units. An SKU barcode shows its cell
addresses and transit with quantities and one base unit for the SKU. Both lists show
[accounting balances](inventory.md#stock-information) in the selected warehouse.
Each SKU row in a cell result offers the shared «i» action to open its
availability by cell and expiration group in that warehouse. Returning restores
the cell result and resumes scanning.
When the same value identifies a cell and one SKU, the operator chooses which
result to view. A value assigned to multiple SKUs reports ambiguity. A matching
cell remains readable with that warning. A recognized cell or SKU without
balances shows «Учётных остатков нет».

## Stock correction

Manual stock correction («Корректировка») is temporarily hidden from the Web
navigation and the TSD session menu. The Web page remains available at
`/stock-corrections` under its existing authorization. The TSD page and the
Mobile API retain their implementation.

The retained TSD screen opens the cell scanner; the Web screen offers warehouse
and cell selectors. Both screens show each SKU and expiration
group with accounting stock, confirmed picks, route reservations, shortage blocks
and free stock. A held cell shows the reason. The user selects a row or finds a
SKU and chooses its expiration group. TSD accepts barcode scans, and Web searches
by name, code or barcode. The user enters the quantity and confirms «+ Добавить»
or «− Списать». After posting, the screen reloads the cell. If the posting
response is uncertain, the retry sends the same request. See the
[posting rules](inventory.md#manual-cell-stock-correction).

## Putaway history

Independent putaway starts from its own LPN screen. Scanning opens the quantity
screen directly with the LPN's SKU, received, placed and remaining quantities,
expiration date and placement history with cell addresses. The full-remainder
button shows the remaining quantity. Recommendations show formatted cell
addresses and current stock of the LPN's SKU. A single destination scan hint
appears after quantity confirmation. Successful partial placement refreshes the
remainder, recommendations and history on the same screen and clears the
quantity input. Full placement returns to the LPN scanner. Scanning an LPN with
no remaining quantity or an ineligible status opens the same screen read-only.
If placement succeeds but the refresh fails, the screen offers an explicit
reload and blocks new placement until the current LPN state is loaded.

Web has a read-only placement history page under «Размещение» for Operator and
Manager. Its LPN number links to the associated WMS receiving order. It lists
the actor, LPN, SKU, quantity, destination address, warehouse and local time,
newest first, with server paging. The page filters
by inclusive local date range, LPN number, SKU name substring, user name or
login, and destination cell address; filters can be combined.

## Cell stock statement

«Ведомость» is the first link under «Остатки и Обороты». The form accepts
a warehouse, both dates, one address or a folder, location types and optional
SKU selections. The location-type selector supports multiple values, with
«Хранение» and «Комплектация» selected initially. The address and SKU pickers
open in dialogs. «Применить» updates the filters on the page. Inline clear
buttons reset individual filters. The SKU picker searches substrings of the
name, code, article number and linked barcodes. It shows the total number of
matching SKUs and lists each match once. The picker preloads the next batch
as the list approaches it and reuses recent batches within the same search.
Changing the search starts the list at the top and preserves selected SKUs.

«Сформировать» applies the filters. A filter change clears the previous result.
The table sorts by column and offers page sizes of 10, 25 and 50. Cell
addresses stay on one line. For a selected folder, a SKU with one address
after filtering appears as an address row. A SKU with several addresses
appears as a collapsed total with address rows available on expansion.
See the [calculation rules](inventory.md#cell-stock-statement) and
[access rules](identity.md#identity-and-access).

## Empty cells report

«Отчеты» → «Пустые ячейки» accepts a warehouse, «На дату», an address or folder,
and one or more location types. The date defaults to today. The initial
location types are «Хранение» and «Комплектация». Both inventory reports use
the same virtualized «Адресная область» dialog. «Сформировать» applies the
filters, and a filter change clears the result. The table shows the address and
location type, sorts by column and offers page sizes of 10, 25 and 50.
See the [calculation rules](inventory.md#empty-cells-report) and
[access rules](identity.md#identity-and-access).

## Mixed stock report

«Отчеты» → «Смешение SKU» shows the address and number of distinct SKUs for each
cell with a [mixing violation](inventory.md#cell-holds-and-sku-mixing) on the
selected warehouse. The report can be refreshed and the table supports sorting
and paging. See [access rules](identity.md#identity-and-access).

## Stock reconciliation report

Web opens «Сверка остатков» from «Отчеты». «Сформировать» and «Обновить» read
both sources and show their separate read times. The page holds the result in
server memory. A failed refresh clears the previous result and displays the
error. The optional warehouse filter lists the imported warehouse catalog and
defaults to «Все склады». The grid shows only discrepancies by default and
highlights them in light red. «Показать все строки» also shows matching pairs.
The grid searches SKU name or code, sorts all displayed columns, defaults to
ascending SKU name with warehouse as the next key, and pages the filtered rows.
An SKU missing from the WMS catalog appears by GUID with an explicit label.
Filters and paging use the loaded result. See the
[comparison rules](inventory.md#stock-reconciliation) and
[access rules](identity.md#identity-and-access).

## Web 1C document lists

The receiving and shipping 1C lists use «1С - Приходный ордер на товары» and
«1С - Расходный ордер на товары» as their page titles. The selected document's
composition shows its number as the heading and places the SKU availability
action in the first column where a SKU and warehouse are known.
The source lists show the sender or recipient above the warehouse, with
matching two-line column headings.
Both lists filter by warehouse and displayed queue type using options from
loaded documents. An unresolved warehouse name uses its ID; receiving can
also select «Склад не указан» for documents without a warehouse ID. Documents
without a queue can be found with «Очередность не указана» when present.
Both lists show the queue icon and name above the saved 1C status and its
symbol in «Очередь / Статус». That column also carries posting and deletion
warnings. «Сверка» uses a green check for success, a red error icon for a
failed attempt, and a neutral question mark before the first check. The
timestamp appears under the icon. The tooltip describes the result, and the
selected document shows the error above its saved lines when a check fails.

## Web WMS order details

Receiving and shipping orders use the same style for their collapsible
sections. «План - Факт» is the first section and opens by default when the
operator enters an order. Other sections start collapsed and can open
independently. Section headers show the number of entries in their lists.
Reloading the same order retains which sections are open. Main actions,
closure blockers and actions to retry 1C exchange stay above the sections.
A link to a specific replenishment task also opens «Подпитки» and brings the
linked row into view.

## Web warehouse queues

«Складские очереди» opens the receiving and shipping boards within the
account's [warehouse access](identity.md#identity-and-access). The overview
shows a warehouse filter with «Все склады» selected by default and labels
each card with its warehouse. Store receiving has «К поступлению», «В работе»
and «Принят». Store shipping has «Подготовлен», «К отбору» and «Отгружен».
The monitor displays the initial status of the selected order kind. Both boards
show four columns in a fixed order on every tab. Receiving uses «Под клиента»,
«Срочно в продажу», «Просрочено» and «Очередность не указана». Shipping uses
«Живая очередь», «Собрать к дате», «Собственная доставка» and «Очередность не указана».
The fourth column also includes unrecognized 1C queue types. Each column has
an icon, a count and independent vertical scrolling. Empty columns keep their
width. Narrow screens scroll the board horizontally. Search matches order number.
The open board reloads its saved projection about every five seconds, preserving the
selected kind, tab, search and warehouse filter.
Outlined board cards show the line count, weight and any 1C comment.
A board comment occupies one line with an ellipsis when needed. Its tooltip and
the opened order show the full text. Weight uses the stored plan in active
source statuses and the stored fact in the final status.

Selecting a card opens a separate page with the saved order header and product
rows, including the SKU article number, quantities, unit and weight. The header
pairs the number and date with the status symbol and text and displays the total weight
after the queue type.
«К очередям» returns to the same selection and
search. See [source reads](integration.md#warehouse-queue-source-reads).

«Печать» opens a separate A4 sheet and starts the browser print dialog. When
the dialog closes, the print tab closes and the originating order page returns
to the same board selection and filters. The sheet contains the order header,
a Code 128 document barcode and item rows.
The A4 header places date, warehouse and counterparty on the left, and status,
queue type and weight on the right. The comment spans the full sheet width.
It prints plan quantities, or fact for a completed order whose original plan
is unavailable. The card remains printable after the order leaves the monitor.

The board and order page accept a keyboard scanner. The scanner profile uses
`F8` as the prefix and `Enter` as the suffix. The browser consumes the framed
keys before they reach the focused field or its handlers. An unprefixed burst
ending with `Enter` is recognized outside editable controls. Badge scans accept
English and Russian keyboard layouts. A complete badge
GUID also works when a button or link has focus and consumes the final `Enter`.
Unprefixed document scans leave the focused button or link's Enter action available.
A scanned order opens in its own kind and current status. The return link keeps
the originating board, status tab and filters.

On an eligible store card, a badge scan starts the order. The card shows an
unconfirmed posting and its error after an interrupted exchange. A new badge
scan can continue when the server allows recovery. On first confirmation the
browser opens the print dialog and the card returns to the originating board.
Manual printing remains available from the working card.

The working store card refreshes the order from 1C on open and on «Обновить».
It polls the saved WMS projection every five seconds. Fact defaults to plan.
An operator enters actual quantities and selects a reason for each discrepancy.
The card retains input by 1C line number, SKU and package during refresh.
Edits for removed or replaced lines remain visible for reconciliation. When
the plan changes, the operator checks the changes against the printed plan
and confirms the displayed version before scanning a badge. Leaving the
card discards the unsent draft.

A completion interrupted after submission displays the saved line facts
and reasons. Its card stays on the working tab until confirmation. A badge
continues the saved exchange when recovery is allowed. On confirmation the
card returns to the originating board. The completed card shows the accepted
plan, fact and historical reason for each original line, plus the badge
holders and times for the confirmed start and completion.

«Справочники → Причины расхождений СО» manages a single catalog for receiving
and shipping. An entry has a name and an applicability of receiving, shipping,
or both. Marking an entry deleted retains it in the catalog and hides it from
the default list. The «Показать помеченные удалёнными» switch shows those entries.

## Web picking assemblies

The Web «Отгрузка» group contains «Документы 1С» and «Ордера WMS»
for Operator and Manager. «Расходные ордера WMS» searches by the WMS
number or a linked 1C shipping order number. Its filter bar combines the number
search with creation date (inclusive local calendar dates with optional bounds),
warehouse, WMS status, responsible employee name substring, and the presence
or absence of warnings. It can also show closed orders awaiting confirmation
of 1C exchange. Completed rows are green
when the 1C exchange is confirmed. Active work and rows requiring attention
are amber. Cancelled rows and drafts without warnings use the default
background. The 1C document page supports combined filters for number or
document ID, recipient name substring, document date (inclusive optional
bounds), saved 1C status, including unknown status, and
[warehouse and queue type](#web-1c-document-lists). Name searches in both
lists ignore case. Both filter bars appear below the page heading, operate on
the loaded lists, and support clearing all filters together. Changing a filter
returns its list to the first page. Status and warehouse options are drawn
from loaded rows. A direct link to a different 1C document clears the source
filters and selects that document. The source page shows stored document
lines, warehouse, receiver, latest check and
active WMS assembly link when that assembly is accessible to the user. The
«Ордер WMS» column shows a dash when the document has no active assembly link.
The assembly detail links back to each source document. The source page reads the
last saved WMS projection, not live 1C;
an unsuccessful check leaves the saved lines visible with its error. The second
page is the existing picking assembly list and detail, without a Web creation
action. Its aggregate SKU plan/fact rows are neutral before picking starts,
green when equal after it starts, and yellow when different. A linked 1C
document's plan versus allocated fact is colored only after assembly closure.

The Manager «Расходные ордера WMS» page lists picking assemblies across warehouses;
Operator sees all closed assemblies awaiting 1C exchange and can retry that
exchange regardless of who closed them. The detail header shows the WMS order
number, creation date, status, responsible user, warehouse and closing time when
available. During «Подготовка 1С», the detail shows failed start attempts next to
the header with the affected 1C order number and the recorded reason.
«План - Факт» expands each
picked SKU to show the cell, expiration date, quantity, picker name and
confirmation time for each entry. One «Документы 1С» panel lists linked documents
with their status, receiver, queue icon and name, planned shipping date and latest check. Each
document expands to its SKU comparison, which shows «План WMS», «План 1С»
from the latest saved source and either the proposed or posted allocation. A SKU row can expand
when it combines multiple imported 1C lines from that document. A pending
manual allocation is identified in the comparison.

For a Manager, the header offers «Сверить с 1С» and «Закрыть и отгрузить».
The close action posts the shipment as part of assembly closure in Web and on the TSD,
using the same [outbound exchange](integration.md#outbound-source-and-exchange).
«Обновить» reloads saved WMS data and resets the current closure review. It
also clears the unsubmitted allocation when there is no close request to retry.
A fresh check retrieves each document, shows blockers and review issues near
the actions and offers «Распределить недобор» when a shared SKU needs a split.
The card prompts for the next step, and closing becomes available after the
check allows it and the Manager enters a reason. During picking, the Manager
sees «Изменить план» in each expanded document row. The action refreshes 1C
before opening the editor. Saving requires a reason and the reviewed source
snapshot. The close action checks 1C again and retains the same request ID
if its response is uncertain.
After warehouse closure, the same action retries exchange for unconfirmed
1C documents and shows their individual stages and errors. For a new source
discrepancy, the Manager reads and reviews the fresh 1C document, records a
reason, and then retries the exchange without changing the warehouse fact.
Physical picking quantities remain editable only through the TSD workflow.
«Подпитки» lists the assembly's ordered, in-progress, completed and cancelled
tasks with their ordered and transferred quantities. Each task with posted steps
expands to their original and current effective quantities, the replenisher who
confirmed each step and its confirmation time. A Manager can enter
the actual transferred quantity and reason. The dialog keeps its command ID for
an uncertain response. The separate
correction movement and task progress are described in [inventory](inventory.md).
The same Manager detail page lists picking shortage reports with separate SKU
and cell columns, expiration group, expected and found quantities, current held fact, blocked
quantity and resolution. Its decision dialog explains the stock effect:
confirming a shortage posts a correction for the blocked quantity; rejecting
the report releases the block without a stock movement. Both require a reason
and preserve the command ID for an uncertain reply. Resolving the cell shortage
does not change the assembly plan or approve shipping fewer units. When fact
is below plan, the Web card directs the Manager to recheck 1C, allocate a shared
SKU if needed, and close with a reason or wait for further picking. The cancellation action
requires a reason and zero remaining picked fact. The server also checks
reservations and returned pallets. «Отменить сборку» starts the return of
linked documents through the [1C exchange](integration.md#outbound-source-and-exchange).
The Web card shows the source pallets still awaiting return for this assembly
and lists each linked document with any return error and an action to retry the
return. The TSD displays «Отменяется» while cancellation is pending and
«Отменена» once it finishes. The TSD 1C section directs the operator to the
Web card while cancellation is pending.

## Mobile picking

The Mobile home «Отбор и Отгрузка» button opens the assembly queue.
Its cards show the assembly number and status on one line and list the linked
1C shipping document numbers below, each with its own queue icon, and exchange
warnings when applicable. The mobile «Документы 1С» section shows the icon and
queue name for each document. Mobile V1 includes the current queue type per
source in both the assembly list and details.

### Loading and diagnostics

Mobile assembly details contain the header, WMS plan and active source-document
statuses and exchange errors. Source JSON snapshots and detailed imported 1C
lines are read only by the Web detail query, not by this Mobile response.

SKU and shortages get plan, fact, route availability and replenishment data from
one response for the responsible operator's active assembly. If that request fails, SKU loads
plan and fact separately and shows availability as unknown. For a closed assembly
the same endpoint returns the view saved at warehouse closure. The route response
includes the work rows used to calculate its steps. When navigation supplies a
just-read assembly for the same ID and warehouse, SKU reuses it once and still
refreshes work and availability. A newly opened SKU or shortages page displays
its header while loading and publishes the cards once the work response arrives.
If the initial work load for an active assembly fails, its plan is available on SKU with
unknown availability. Ordinary returns and swipe refresh load
current assembly details. After a pick or shortage from the route, the fact
page refreshes plan and fact from the recalculated route.

The picking performance strip is off by default. Set
`EnablePerformanceDiagnostics` in `Resources/Raw/mobile-api.json` before
building Mobile to show the latest load and action on picking screens. Each
result shows elapsed time, API call count, total HTTP time and failures, build
configuration and debugger status. Section-switch timings include page creation
and navigation. «Показать HTTP-запросы» expands the result into calls
in start order with their start offset from the beginning of the operation,
method, path, duration, status, «Сессия ТСД» and «API».
The «До заголовков» and «После» timings divide the logical HTTP duration at
the point where the client receives response headers.
Missing timings appear as a dash. The expanded state persists between picking
screens. See [measurement boundaries](../architecture.md#client-organization).

### Assembly work and closure

The Mobile V1 picking API exposes the assembly work list with
per-SKU plan and confirmed fact, original-cell fact entries, a recalculated
route, SKU availability, scanned-cell inspection, pallet hold/return, pick
confirmation, scanned return and shortage reporting. It also exposes a fresh
closure check and operator-only warehouse close. Every mutating request carries
a client request ID and the expected assembly revision. A closed assembly
accepts a replay of its original close request without posting stock again;
the same close action with a new request ID retries unconfirmed 1C documents.
After the initial WMS close is confirmed from SKU or Route, Mobile returns to
the assembly queue, including when 1C exchange is still pending.
The close response includes the result for each document. On the Mobile 1C
page, each closed assembly's document card shows its exchange stage and any
exchange error. Closed
assemblies awaiting exchange remain in every Operator's work list for their
selected warehouse until all documents are confirmed. Picking uses the SKU base unit
`Description`, falling back to `Name`; the Mobile API exposes Russian display
names for 1C shipping document statuses. SKU, route, shortages and 1C documents
share a single bottom navigation row. SKU and 1C use short text labels.
Route and shortages use icons with accessible names. The shortages button
shows the number of SKUs with a current shortage when the count is positive.
Section changes replace the current section in the stack, while pending commands block navigation;
unavailable work sections remain disabled. The first route card has a stronger
border and gray background. The SKU and route cards show the assembly's plan,
confirmed fact and «Резерв», the quantity in the [reserved route](inventory.md#picking)
per SKU. The SKU card breaks that quantity down into «Комплектация» and eligible
whole «Хранение» pallets, while each route card shows the SKU's total across
its steps. The unit appears next to plan. SKU cards use green when fact equals
plan, yellow for a positive fact that differs from plan and white for zero
fact against an outstanding plan. An expired reservation can add a warning
alongside the quantity. Unknown availability is shown as a dash.
Route cards appear in route order without step numbers. Each card shows its
address prominently with «Взять» and the step quantity on the same line, the
SKU name on the left, and plan, reserved route quantity and fact on the right.
When the reserve falls short of the remaining plan, both screens show available
nonexpired Комплектация stock as «Свободный остаток». «Не хватает» shows the
remaining quantity after counting the reserve and that free stock. The route
shows these quantities on the first card for the SKU. «Недостачи» is available
to the responsible operator in an active assembly. It shows the same SKU
cards and actions, including replenishment, for current shortages and retained
successful replenishment results, with one card per SKU. A covered card stays
visible during assembly work until closure or cancellation even after full picking. A SKU
removed from the work plan and fact can appear as an informational result card.
The count includes only current shortages. After a successful start, Mobile
opens this section if there are current shortages. The list and count refresh
on entry, swipe refresh and after returning from work on a SKU. The section
shows «Недостач нет» when the read succeeds and there are no cards to display.
An authorized Operator can reopen a closed assembly by scanning one of its
linked 1C shipping documents in the picking workplace. SKU and «Недостачи» show
the saved closing-state data with its timestamp, including the green results,
unresolved shortage states, their original numbers, quantities and count.
The replenishment dialog also shows closing data. Pick, return, live stock by
cell and route actions are unavailable in this state. 1C document status and
permitted exchange retry continue to use the current assembly overview. A
failed snapshot read leaves an error and the option to refresh.
An outstanding SKU with no step
gets a card that opens cell selection for that SKU. When the fact covers the plan, the empty route shows
«Отбор по маршруту завершён». The scan instruction and scanner are available
while there are route steps. The Route page refreshes the assembly status and
owner before requesting working steps and offers closing to the active owner.
Date and pallet details take a line only when present.
Scanning a cell on the current route
opens the first matching step's fact page with the cell automatically checked;
quantity and any whole-pallet action still require confirmation. An unmatched
scan stays on the route with an explanation. The route supports the device
scanner and camera. SKU, route and 1C documents use «Отбор · номер»
in the [shared layout](#mobile-document-screens). The shortages title is
«Недостачи · номер». The active bottom button identifies the section.
Picking pages label an active assembly
«В работе» and one awaiting the 1C transition «Запрос в 1С КОтбору».
The SKU section omits its redundant heading.
The SKU card opens stock by cell through its info button. Its compact action row
places information and replenishment on the left and confirmed facts on the right.
Each fact retains its original cell address, quantity, expiration date when known,
and a return icon for the current owner of an active assembly. Facts from different
cells or expiration groups stay separate without repeating the SKU name in a
second list. Tapping the name/quantity block opens picking; action buttons and fact
rows do not open it. The card uses 36-by-36 action buttons with 24-by-24 symbols.

The SKU list and picking fact card show «Ожидает размещения» for positive
accounting stock with a valid or unknown expiration date in Receiving. The
quantity is informational and separate from picking and replenishment coverage.

The replenishment icons on the SKU, shortages and first route card show ordered
in blue, in progress in yellow, covered by replenishment in green, and a
current shortage with no open task in gray. The gray icon has no diagonal
strike. A still-short SKU shows the current task's number beside its icon,
including assemblies waiting without an explicit contribution. A covered SKU
shows the last covering task's number, even when a successor works for other
assemblies. The number beside the icon uses the 12-unit caption size, with
its last four digits 30 percent larger. The information dialog shows available,
ordered, in-progress and uncovered quantities for the assembly's SKU and identifies shared work when
it awaits the task's result.
The assembly replenishment read includes its explicit contributions, including
those created by the dispatcher during the assembly start. Its response also
contains separate per-SKU references to the current open warehouse task and
the task that most recently covered the assembly's shortage, with task numbers
and status. Retained results include catalog display fields for SKUs no longer
in the plan. Assembly quantities remain specific to explicit contributions.

### Cell selection, confirmation and return

Unavailable demand may require a Manager decision, and a wrong-cell message
identifies stocked SKU by name rather than a GUID. Visible cell addresses use
`StorageLocation.Name`, falling back to `Code`; scanning and validation continue
to use `Code`. Addresses are larger on picking and replenishment work screens,
including the shared stock-by-cell view. From SKU, the fact screen lists
positive accounting balances in active «Комплектация» cells and the free
expiration groups of eligible whole pallets in «Хранение». Each row shows
«Остаток» and «Доступно» for one cell and expiration group and flags included
expired stock. Shelf and pallet icons distinguish the two zones in the SKU
totals, route cards and cell list. The cell list sorts by
expiration ascending with unknown dates last, then by available quantity
descending and the [picking route's physical address order](inventory.md#picking).
The info button opens the full
stock-by-cell report. «Доступно» is red when the row can be
picked now and its available quantity is below the remaining SKU demand.
Tapping a row uses the same source check as scanning its cell. The fact input
starts empty after checking a cell or holding a pallet. The operator enters the
physical quantity manually. In Комплектация it can include additional free stock
under the [picking rules](inventory.md#picking).
The fact and return pages show plan,
confirmed fact and remaining or return quantity beside the SKU, with the unit
beside plan. They show the recommended or original address separately from the
scanned cell's stock and expiry. The device scanner and camera are available
from both SKU and the route, with list selection also available from SKU.
An animated MAUI ActivityIndicator shows loading and command execution.
Confirmation and pallet actions stay below the scrolling content. The shortage
hint appears only for a scanned pick, not a return. Inputs and actions are
disabled while a command is running or awaiting an explicit retry.
Opened from the route, the fact card refreshes the next route step in place.
When no route steps remain after a pick or shortage confirmation, the app
returns to the route if there are outstanding SKU cards, and to the SKU list
if the route has no gaps.
Opened from SKU, it returns to that SKU list after each successful pick or
shortage confirmation, even if the SKU is not complete. An uncertain response
keeps the page open; a successful explicit retry follows the same navigation.
Holding a pallet keeps the page open. Entering less than the offered quantity,
including zero, opens the [shortage](inventory.md#picking) confirmation with
the offered pick, expected physical quantity for the whole group, found amount
and amount to block.
When closure needs a Manager, the TSD shows the reasons in a visible dialog.
Returning a confirmed fact requires scanning its original cell and confirming
the physical return. Other SKU remain selectable when one is unavailable.
A fresh closure check prevents the TSD Operator from overriding
plan or source discrepancies.

## Mobile replenishment

Mobile V1 exposes assembly coverage, the replenisher's ordered and active queue,
and task detail with source cycles, dated transfers and stock available on the
held source. The queue and task detail responses include each task's own number.
The queue opens in picking priority order for the selected warehouse.
Each queue card shows its replenishment number in the header and the linked
assembly numbers on a separate line below. The full replenishment number is
shown at 13 units with its last four digits 30 percent larger. The card shows the
SKU, source and destination, order, actual transfer, remaining demand, status and assigned
operator. The shipping queue type uses the caption style alongside its
20-unit icon.

Task detail displays the same highlighted replenishment number on a separate
line in its navigation title.
It shows the actual address for returning a held pallet and the
available quantity by expiration group. The replenisher can enter a quantity
above the order within the available stock of the selected group. A scan or a
tap on the suggested address opens confirmation for the step. Rescanning the
held source prompts for return. The page then shows the [next recommended source](inventory.md#replenishment)
when live demand and a suitable source remain, and prompts for the next scan.
When a successful command or task refresh confirms completion, Mobile returns
to the replenishment queue and reloads it. A failed operation stays on task
detail with its error. Each mutation retains the exact request and client
request ID for retry after an uncertain response or failure to reload the
confirmed command's task detail.

## Mobile receiving


The Mobile receiving queue lists unfinished WMS orders for the selected
warehouse; received orders are hidden from the queue. A linked received order
can still be opened by scanning its 1C document.
«Создать ордер» opens an empty document screen; the first successful scan creates
the order, and later scans attach documents. Scanning on the queue opens a
linked order or creates one from a free document. A scan of an already linked
document on the empty creation screen offers to open its order. Back before the
first scan creates nothing; afterward the order remains in the queue. The queue
accepts the device scanner or camera fallback without loading free documents.
Each card shows the WMS number with its status symbol and text and the linked
1C document numbers from the latest saved versions.
The queue reads full details when the operator opens an order.
The SKU, LPN and 1C document screens of an existing order show its number and
status. All three screens place the selected receiving cell address to the right
of the status and leave that space empty until a location is selected.
The SKU screen labels the progress count «Принято» on the next row.
The lower bar shows SKU, LPN
and 1C in that order. Section switches replace the current page in the stack.
Back returns to the queue, while a detail page returns to its originating
section. A shared join screen is reachable from all three sections and returns
to the origin. Its entry reads «Начать» for a ready order or «Присоединиться»
for one in progress. Location selection appears only when starting a cycle and
lists each location by address. Pending commands block navigation until
explicit retry.

The SKU and LPN lists accept LPN and SKU scans through the device scanner or
camera. A closed LPN in the order opens read-only without joining the cycle;
a scanned SKU opens its distribution card. An SKU outside the order requires
confirmation before adding it with plan zero. Quantity entry stays in an open
LPN. The SKU list sorts by displayed name without row numbers,
using code and ID when a name is unavailable. Each SKU card keeps its name left
and semibold plan and fact on two right-aligned lines without labels (plan above
fact), with the unit shown once. The compact zero-confirmation button sits below
the fact in the quantity block.
A barcode action follows the zero-confirmation button when it is present and
occupies the same action area otherwise. Its icon is prominent when the SKU has
at least one barcode and pale when it has none; either state opens the add panel
for a current-cycle participant. The panel captures device or camera scans
without triggering the SKU list's usual scan action, shows the selected SKU and
captured value, and requires an explicit save. A confirmed save closes the panel
and refreshes the order; an uncertain response keeps the same request for an
explicit retry.
If a scanned value belongs to another SKU, the conflict shows its name, or its
code when the name is missing, without a technical identifier.
Closing the add panel or starting a new scan clears its previous error.
An unchecked fact is a blue question mark on a neutral card. Equal known plan
and fact show a green «✓» beside the fact and a soft green background; a checked
difference shows a red «≠» beside the fact and a soft yellow background.
An unknown plan leaves the card neutral and its known fact has no comparison
symbol.
The order SKU screen hides green cards by default and reapplies the filter when
the order refreshes, including after LPN closure. An eye button sits to the right
of the progress count. On both this screen and the LPN editor, the plain eye
shows matched cards and the crossed-out eye hides them.
Order progress uses the full list, and scanning can open a hidden SKU.
In the SKU detail, a current-cycle participant can scan an issued available or
empty open LPN even when the SKU already has other LPN rows. The resulting LPN editor has that SKU selected
for quantity entry; an LPN already containing another SKU or in a final status
does not open for editing. Existing open and closed LPNs shown for that SKU open
from the detail list by tap or scan; a closed LPN opens for reading even outside
an active receiving cycle. Each LPN row shows the responsible employee's display
name instead of an internal user ID. A delayed response uses the same explicit
retry flow.
Each receiving LPN card shows its number and status, its one SKU or «SKU не выбран»,
and the order plan, fact, and LPN quantity in a right-aligned block. The unit
appears only with the plan. A saved expiration date remains visible even if
the SKU no longer requires one; otherwise the expiration line appears only
when the SKU requires a date. The Mobile LPN list follows SKU name order, with
empty LPNs last and code breaking ties. The card omits putaway quantities.
The empty receiving LPN editor uses the order's current SKU, sorted by displayed
name. It hides matched SKU by default:
a match has a known plan and a checked equal fact, including a confirmed zero.
The bottom action row has the same eye button as the order SKU screen. SKU
selection by scan or catalog search includes hidden matches. The adjacent search
button opens manual search across the entire synchronized catalog and closes it
back to the order list. The eye button is absent while catalog search is open.
With no selected SKU, these buttons share the bottom row with «Отменить».
Both the order list and catalog results sort by
displayed name and show right-aligned plan and fact. Known matches use a soft
green card background, checked differences a soft yellow one, and unchecked or
unknown-plan candidates a neutral background.
On Mobile lists the order and LPN symbols sit beside their numbers, and a
document check warning sits beside the 1C number. See the
[shared status rules](#document-status-and-quantity-comparisons).
An open LPN opens one editor from its list or a SKU distribution. An empty LPN
starts with the current order SKU list; a populated one shows its saved quantity.
A closed LPN opens read-only, without edit actions or a SKU scanning hint.
After SKU selection, the bottom row shows «Закрыть» and «Отменить».
Search becomes «✕ Поиск» while catalog search is open.
«Закрыть» confirms receipt posting, saves changed SKU, quantity and date, then
closes the LPN and opens the order SKU list, whether the LPN was entered from
the SKU detail or LPN list. A failed close leaves the saved LPN open. Uncertain
save and close responses retain separate command IDs for explicit retry. «Отменить»
requires confirmation. Action descriptions remain available to a screen reader.
Receiving screens have no putaway actions; putaway starts from its own LPN screen.

The document screen shows «Новый ордер» before creation and the WMS number
after the first scan. Documents within an order sort by 1C number ascending,
with missing numbers last. Each document row
shows number and date, then sender name and warehouse operation, with no field
labels. A tap reveals the source details, the line count from the last saved
1C document, and any latest check error. An unavailable line count appears as
a dash. A failed check marks its row with a warning symbol. The newest attached document is
highlighted gray. A sender mismatch shows an error without leaving the screen.
A cross detaches a document before the first posted LPN. Before the first scan,
section navigation is hidden; afterward it appears without a «Готово» action.
Back from an existing order returns to the queue. An uncertain response retains
the barcode or source ID and command ID for explicit retry, including creation.
The LPN editor shows an empty date field when a selected SKU tracks expiration.
A saved date remains visible after the flag turns off. See the
[receiving expiry checks](receiving.md#cycle-and-receiving-work) for saving and closing.
A rejected close after a changed input refreshes the LPN and shows the specific
server error.
When an open LPN has no selected SKU, the editor shows the current order SKU
list and accepts SKU scans. A selected SKU replaces the list and has a cross
beside its name.
The cross discards an unsaved selection locally or, after confirmation, clears
the saved SKU, quantity and expiration date on the server. The LPN remains open
and the filtered order SKU list appears again. A closed LPN has no cross.

A current-cycle Operator can use «Завершить приемку» from the SKU or LPN list
when no LPN remains open. Mobile confirms the decision and retains the
command ID for uncertain retry. A confirmed completion, including after a
retry, returns to the refreshed active receiving queue for the same warehouse.

## Web receiving

The Web menu group «Приёмка» opens separate 1C documents and WMS orders pages.
`/receiving-orders` lists WMS orders with their own numbers and actual
creation times, including deleted orders. Search matches the WMS number
or a linked 1C receiving order number from the latest saved version.
The WMS order list has a filter bar below the heading with combined filters
for number, creation date (inclusive local calendar dates with optional
bounds), warehouse, WMS status, and presence or absence of discrepancies and
unchecked SKU, including new discrepancies after completion. Filtering uses
the loaded orders and returns to the first page when a filter changes.
All filters can be reset together.
`/receiving-sources` lists both free
and linked 1C documents by 1C number ascending, with missing numbers last,
and shows their WMS order link. The list supports combined filters by number
or document ID, displayed sender substring (case-insensitive), document date
with inclusive optional bounds, saved 1C status, including unknown status, and
[warehouse and queue type](#web-1c-document-lists).
The filters apply to the loaded list, and a document without a readable date
is excluded while a date filter is active. The status options come from the
loaded documents. Filters can be cleared together and changing a filter
returns the list to its first page. The filter bar spans both tables below the
page heading and fits in one row on wide screens. A direct link to a document
brings it to the top of the filtered list and clears the previous filters.
Managers may select free documents of one warehouse,
inspect their summed plan and create an order. Clicking a source shows its last
saved 1C lines, including when linked; selecting free sources shows their
combined plan. The source and SKU tables sit side by side on wide screens and
stack on narrow ones; the active or selected source has a subtle gray background.
Both SKU tables sort by displayed name. A document number on the order card
links to its highlighted row and lines on the source page.
Receiving lists and cards show synchronized warehouse, SKU and partner names,
local receiving and putaway addresses, and IDs for unresolved references. The
order card omits the sender-type suffix and heads with its WMS number and actual
creation time; its route uses the internal ID. It shows current plan and fact,
source versions and errors, LPN quantities, dates and putaway history.
Each receiving LPN shows its own status; its active SKU row shows the expiration
date or "Не указан" without a separate item-state label.
Unchecked fact is textual; different SKU quantities are not totaled together.
A Web order card has no controls to select an SKU or enter a quantity into an
open LPN; physical counting stays in Mobile. A Manager may close a saved,
positive LPN after reviewing its SKU, quantity, plan and date. Closing rejects
a changed LPN revision or an expired date; expired stock cannot be confirmed.
Only a Manager may complete or reopen an order in Web. The lifecycle and order
deletion buttons share one aligned row with spacing. When open LPNs block
completion, its disabled button explains that they must be closed or cancelled
in its title. The reopen button's title explains that reopening starts a new
cycle without a location or participants and retains prior data. An uncertain
completion retains its command ID for explicit retry; success reloads status
and cycle snapshots.
The order card separates current plan/fact discrepancies from immutable cycle
completion snapshots and shows source check failures and unknown-plan reasons.
Below the heading, the order shows warehouse, status, receiving location and
cycle number. Plan/fact, LPNs, documents, link history and cycles use expandable
panels, following the [shared order layout](#web-wms-order-details).
Cycle cards head with location
and completing user and expand directly to a SKU plan/fact table. The current
plan/fact table sorts by SKU name and shades known matches and differences;
unchecked facts or unknown plans remain unshaded.
The LPN table sorts by SKU name, with empty LPNs last and code breaking ties.
It shows status, the user who closed the LPN and the local closing time when
recorded, a placement checkmark when any putaway exists for that LPN,
SKU, date, order plan and fact, and LPN quantity. Manager correction and
deletion use compact icon buttons with title text and dialogs; deletion
previews reverse movements and forecast balances. An LPN with putaway or
deletion history expands to placed and remaining quantity, putaway quantity,
cell, date and user, and the deletion actor. Missing addresses use a dash.
A Manager sees the order deletion button
until the order is deleted. Once any LPN has putaway history, the button is
disabled and its title explains why. The dialog shows all LPNs, compensating
movements, and one combined balance forecast; a negative final balance needs
explicit acknowledgement. An uncertain response retains the request ID for
retry. Deleted orders remain in the Web list and open read-only, with the
deletion actor and time, LPN deletion details, movement history, and detached
source history. Mobile hides deleted orders from active work and direct reads.
User-facing screens call linked sources "Документы 1С" and receiving cycles
"Приёмки". Cycle history shows the completing user's name and a plan/fact
snapshot; link history shows the actor's name. In the order list, ready orders
are uncolored; active and completed orders show subtle warning or success color
for current discrepancies. Completed orders also mark a change since their
latest cycle snapshot.
The order card lists linked documents by 1C number ascending, with missing
numbers last, and shows number, date, sender, warehouse and operations. Its
recheck button shows the latest attempt time and checks all
linked sources. A Manager changes composition in a separate dialog with live
number filters. Before confirmation it shows the document, warehouse, changed
SKU plans and fact-preservation warning; a stale preview needs a new selection.
An uncertain response retains its request ID for retry; success reloads plan,
fact and links. Operators view composition without change controls.

## Web catalog imports

On each Web catalog page that supports a manual 1C import, «Обновить из 1С»
becomes disabled and displays «Загрузка из 1С…» with an indeterminate progress
bar from the start of the request through the refresh of the list. When the
request finishes, the page displays the result and releases the import button.

## Web barcode catalog

The barcode list searches values and SKU names or codes, sorts and pages on the
server, and can include inactive SKUs. A «Только дубли» switch shows values
linked to more than one distinct SKU among the visible catalog rows. Each row
shows its source and duplicate status. A Manager can confirm removal of a
WMS-owned association; 1C-owned rows have no removal control. A stale
confirmation for a removed or promoted row produces a refreshed list and an
error message. An uncertain
removal retains its request ID for explicit retry. The full import reports
whether the source reconciliation changed any associations. When there are
changes, it displays counts of added, removed and promoted associations.

## Mobile home screen

The Mobile navigation bar shows the build environment on the sign-in screen
and work pages. The home title retains WMS and the signed-in user's display
name. Long names are truncated to one line. If the server is unreachable
while restoring a saved session, the right side shows «Сессия сохранена».

The session menu shows one full-width button per row. The warehouse actions
and sign-out have a pictogram on the left and a centered text label.

«Приёмка», «Отбор и Отгрузка» and «Подпитка» show the number of entries
in their Mobile queues on the right, using the current warehouse and the same
scope as the screens they open. Counts refresh after sign-in, session restoration
and returning to the menu. A count is hidden when the queue is empty, the
current warehouse is unknown or the queue cannot be loaded.

See [stock correction](#stock-correction) for the availability of «Корректировка».

The home screen hides «Диагностика сканера» and «Проверить подключение» by
default. Set `ShowDiagnostics` to `true` in `Resources/Raw/mobile-api.json`
before building the APK to show both controls. Connection diagnostics are
available on the sign-in screen and in the session menu. Scanner diagnostics
are available in the session menu. Standard connection error messages are
shown independently of this setting.

## Mobile input

The packaged Mobile profile selects the environment label, API address and
Android package. Separate packages keep app data and sign-in sessions
independent. Android accepts user-installed CA certificates for the exact Dev
and Test API hosts. See the [staging runbook](../../runbooks/staging.md#5-mobile)
for profile selection and device setup.

An editable Android `Entry` opens the keyboard on the first tap or when
activated through accessibility. Automatic focus changes, including focus
restoration, leave the keyboard closed if it was closed. Completing input or
tapping outside dismisses the keyboard.

Client organization, receipt compatibility, error codes and retry rules belong
in [architecture](../architecture.md#client-organization).
