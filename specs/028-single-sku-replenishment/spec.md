# Feature Specification: Single open replenishment per warehouse and SKU

**Feature Branch**: `028-single-sku-replenishment`
**Created**: 2026-12-22
**Status**: Implemented and accepted on 2026-12-22
**Input**: Consolidate replenishment work for a SKU in a warehouse and show its
current order number and status to the pickers waiting for stock. Preserve
the final shortages view for subsequent review of a closed assembly.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Consolidate replenishment work (Priority: P1)

As a replenisher, I receive one open task per SKU in my warehouse, so that
another replenisher is not sent to perform a parallel replenishment for the
same SKU and the operators can avoid interfering with each other in the aisle.

**Why this priority**: It prevents overlapping replenishment work for the same
SKU and consolidates demand before work begins.

**Independent Test**: Start several assemblies in one warehouse that need the
same SKU, both before and after the replenisher starts the first task. Check the
number of open tasks and their ordered quantities.

**Acceptance Scenarios**:

1. **Given** a SKU with no open replenishment and a shortage of 10 units that
   eligible Reserve stock can cover, **When** the assembly starts, **Then** one
   ordered replenishment for 10 units is created.
2. **Given** that task is still ordered, **When** another assembly develops a
   coverable shortage of 4 units of the same SKU in the same warehouse,
   **Then** the existing task retains its identity and its order increases to
   14 units, with the respective assembly contributions.
3. **Given** a task ordered for 10 units has been started, **When** another
   assembly develops a shortage of 4 units, **Then** the started task retains
   its ordered quantity and membership, and no second task is created.
4. **Given** the started task has posted a transfer or has returned one pallet
   but remains in progress, **When** a new demand or stock change triggers a
   recalculation, **Then** the same task remains the only open replenishment
   for that SKU in the warehouse.
5. **Given** an open replenishment for a SKU, **When** a different SKU in the
   same warehouse or the same SKU in another warehouse has coverable demand,
   **Then** it can receive its own replenishment independently.
6. **Given** several SKUs need replenishment at the same time, **When** their
   tasks are created, **Then** each receives a distinct number in the
   `yyMMdd-HHmmss` format. Increasing an order or starting work does not change
   its number.

---

### User Story 2 - Use transferred surplus before ordering again (Priority: P1)

As a picker whose shortage arose during an existing replenishment, I can use
the additional stock transferred by the replenisher. After the existing task
finishes, any new order reflects the actual shortage that remains.

**Why this priority**: Avoids unnecessary repeat work and requests only the
quantity still required after the first replenisher's physical work.

**Independent Test**: Order replenishment for 10 units, start the task, add a
late shortage of 4 units and complete the task with different actual transfer
quantities.

**Acceptance Scenarios**:

1. **Given** an active task for the initial 10 units and a late shortage of 4
   units, **When** the replenisher transfers 14 units and finishes the task,
   **Then** the late need is covered and no second replenishment is created.
2. **Given** the same initial conditions, **When** the replenisher transfers
   12 units and finishes the task, **Then** the next replenishment orders 2
   units if eligible Reserve stock can cover them.
3. **Given** an active replenishment whose original demand is already covered
   by a posted transfer, **When** the source pallet is still held and another
   assembly remains short, **Then** no replacement task can be issued before
   the active task finishes.
4. **Given** waiting demand after the active task, **When** the final
   recalculation finds no eligible Reserve stock, **Then** the shortage
   remains visible and no unfulfillable replenishment is ordered.

---

### User Story 3 - See the shared replenishment in picking (Priority: P2)

As a picker, I see the number of the current replenishment next to its icon on
the Mobile picking shortages (`Недостачи`) page. Pickers with a shortage of
the same SKU in the same warehouse can refer to the same replenishment while
waiting for available stock. A green result remains visible until I close my
assembly, so I can see which replenishments have already made stock available
during picking.

**Why this priority**: The picker can identify shared work and its state even
when their own assembly joined after the replenisher began working.

**Independent Test**: Open the shortages page of two assemblies with the same
SKU shortage before and after a replenishment starts, then after it finishes
with an insufficient transfer and a new order is created.

**Acceptance Scenarios**:

1. **Given** an ordered replenishment for the shortage SKU, **When** a picker
   views that SKU on the shortages page, **Then** the shared task's number is
   shown beside a blue replenishment icon.
2. **Given** that task is in progress and a different assembly has a shortage
   for that SKU without an explicit contribution to the task, **When** that
   assembly loads its shortages page, **Then** it shows the same number and
   a yellow icon, including when its own ordered quantity is zero.
3. **Given** the current task finishes and a new task is ordered for residual
   demand, **When** affected pickers refresh their shortages pages, **Then**
   those rows show the new number and the blue ordered icon.
4. **Given** the current task's result covers an assembly's shortage,
   **When** its current stock information is refreshed, **Then** the SKU is
   retained on the shortages page with the green replenishment icon and the
   number of the task that covered it. The actual shortage count decreases.
5. **Given** a shortage for which no task is open and replenishment cannot
   presently be ordered, **When** the picker views the SKU, **Then** the icon
   is gray without a diagonal strike and no current task number is shown.
6. **Given** a picker has been waiting for a replenishment, **When** the
   confirmed transfer makes enough eligible stock available for that SKU but
   the replenisher is still returning the source pallet, **Then** the SKU and
   applicable route indicator is green, and the SKU remains visible in
   shortages as covered. If the quantity is still insufficient, it remains
   yellow with the current task's number until the task finishes.
7. **Given** a picker sees a replenishment number, **When** the replenisher
   opens their queue or that task's details, **Then** both views show the same
   number as the picker sees. The queue card shows it in the header, with the
   linked assembly numbers on a separate line.
8. **Given** an assembly with a shortage and no explicit contribution to an
   in-progress replenishment, **When** its picker opens the replenishment
   information dialog, **Then** the current shared task is identified as in
   progress and the assembly's own quantities still reflect its actual
   coverage and shortage.
9. **Given** a late assembly's shortage is covered by the surplus of a shared
   task, **When** the picker next opens the shortages page after that task
   has already completed, **Then** the green card and that task's number are
   visible even if the picker never opened the page during the task.
10. **Given** a green replenishment card in an active assembly, **When** the
    picker confirms the full planned quantity of that SKU, navigates away or
    refreshes the assembly, **Then** the green card and its number remain until
    the assembly closes, including when the actual shortage count is zero.
11. **Given** a previously covered SKU shown in green, **When** further demand
    or loss of eligible stock creates another shortage in the same assembly,
    **Then** its card reflects the new current shortage and open replenishment
    state and number, if present, and the actual shortage count increases.
12. **Given** one replenishment covered the shortage in an assembly and a
    successor is ordered for shortages in other assemblies, **When** the first
    assembly's picker refreshes the page, **Then** its green card still shows
    the number of the replenishment that covered its shortage.
13. **Given** a card or task detail displays a replenishment number, **When**
    a picker or replenisher views it, **Then** the full number remains visible
    and its last four digits are 30 percent larger than the preceding digits.
14. **Given** a replenisher completes the last source cycle, **When** the
    operation returns a completed task, **Then** Mobile automatically returns
    to the refreshed replenishment queue. An unfinished task stays open for
    the next source. An unsuccessful command or result read stays on task
    detail with its explanation and normal retry or refresh action.

---

### User Story 4 - Recommend sources with smaller balances (Priority: P2)

As a replenisher, I want the recommended Reserve cell to have the smallest
available balance of the replenishment SKU among the cells with the same
earliest eligible expiration date, so my work helps consolidate stock and free
underused warehouse cells.

**Why this priority**: FEFO continues to protect product expiration order while
replenishments help clear the smallest remaining SKU balances first.

**Independent Test**: Provide eligible Reserve cells with the same SKU and
different quantities and expiration groups. Check the first and subsequent
source recommendations and the ability to scan a different FEFO-eligible cell.

**Acceptance Scenarios**:

1. **Given** three equally eligible Reserve cells contain 5, 12 and 20 units
   of the SKU with the same expiration date, **When** a task is ordered,
   **Then** the recommended source is the cell with 5 units.
2. **Given** a cell with 2 units has a later expiration and another eligible
   cell with 12 units has an earlier expiration, **When** sources are ranked,
   **Then** the cell with the earlier expiration is recommended.
3. **Given** two cells have the same earliest eligible expiration group and
   respective total available quantities of 8 and 15 units across all their
   eligible expiration groups of the SKU, **When** sources are ranked,
   **Then** the cell with 8 units is recommended.
4. **Given** the task still has live demand after its current source pallet
   is returned, **When** the replenisher sees the next source recommendation,
   **Then** it reflects the current eligible balances and the existing rules
   for previously completed sources. The same task and number continue.
5. **Given** the recommended cell has 5 units and another cell has 12 units
   with the same eligible FEFO date, **When** the replenisher scans the other
   cell, **Then** the command accepts it if the existing source eligibility,
   stock protection and expiration checks pass.

---

### User Story 5 - Review replenishment results after assembly closure (Priority: P2)

As a picker, I can scan a linked 1C shipping document again after shipment,
open the closed assembly and review its shortages as they were when the
assembly closed, including successful replenishments and unmet needs.

**Why this priority**: The assembly remains a record of picking work and its
replenishment outcome even after the warehouse moves on to other orders.

**Independent Test**: Close an assembly containing covered and unresolved
shortage cards, then change stock and finish or cancel its previously open
replenishments. Scan a linked shipping document, open `Недостачи` and compare
its cards, quantities, numbers and shortage count with the closing state.

**Acceptance Scenarios**:

1. **Given** a green replenishment result for a fully picked SKU, **When**
   the assembly closes and an authorized operator scans a linked 1C document,
   **Then** the closed assembly opens and its shortages section shows that
   green card with the covering task number and closing quantities.
2. **Given** a Manager closes an assembly with approved unmet demand,
   **When** it is reopened, **Then** its shortages show each unresolved SKU
   with the blue, yellow or gray state that applied at closure, the selected
   number where applicable, the actual shortage and the original quantities
   in the replenishment dialog. This includes a late assembly waiting for a
   shared task without an explicit contribution.
3. **Given** a task shown in the closing snapshot subsequently completes,
   is cancelled or is followed by another order, **When** the closed assembly
   is reopened or refreshed, **Then** its saved cards, task numbers, colors,
   quantities and shortage count remain identical to the closing snapshot.
4. **Given** an assembly closes with no visible shortage or covered card,
   **When** its shortages section is reopened, **Then** it shows the empty
   state. If there are only green cards, it shows those cards with a zero
   shortage count.
5. **Given** the original closure attempt fails or is retried, **When** the
   operation is resolved, **Then** a failed attempt leaves no final snapshot,
   a successful closure retains exactly one snapshot, and subsequent retries
   of closure or 1C exchange preserve it without posting stock again.
6. **Given** an authorized operator opens a closed assembly, **When** they
   view SKU and shortages, **Then** saved data is marked as the state at
   closure and the replenishment information dialog can be opened in read-only
   mode. The normal 1C exchange status and permitted retry remain available.

### Edge Cases

- Simultaneous assembly starts, stock changes, replenishment start/completion
  and repeated calculation requests cannot create overlapping open tasks.
- An ordered task can decrease or be cancelled when demand decreases. An
  in-progress task remains the only open task until it is completed, including
  between source cycles and while an empty or partially used pallet is held.
- Existing active contributions can decrease as stock or assembly demand
  changes; late shortages cannot increase or join the started order.
- A shortage awaiting the current task can disappear through an unrelated
  stock increase, picking plan change or assembly closure. Only current
  demand participates in the next calculation. A cancelled order with no
  actual replenishment result does not create a completed replenishment card.
- A retained green card can refer to a completed task while a successor is
  already working for other assemblies. Only a genuinely new shortage in
  that assembly changes the card to the current shortage state.
- If a task completes with no outstanding original contribution and no held
  source, the next task can be ordered even when completion was caused by
  recalculation instead of a final pallet return.
- Source recommendations exclude unavailable cells. Expired, blocked or
  otherwise unavailable quantities do not contribute to the balance used for
  ranking. Known eligible expiration dates precede unknown dates. Equal
  dates and available balances receive a stable address tie-breaker.
- Closing an assembly and a replenishment transfer for its SKU can occur
  concurrently. The saved view reflects the consistent state at the closing
  operation, before its route reservations and live needs are released.
- A covered result may refer to a task still in progress at closure. Its
  card remains green in the snapshot. A gray card has no task number. The
  snapshot retains one final card per applicable SKU, including result-only
  SKUs removed from the current plan and fact.
- A closed assembly with a failed historical read displays an error and
  allows refreshing the saved state. An empty successful snapshot is a known
  empty list.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: The system MUST allow at most one open replenishment task in the
  combined `Ordered` and `InProgress` states for a warehouse and SKU at any
  time. Completed and cancelled tasks remain in history.
- **FR-002**: When no open task exists, the system MUST order replenishment for
  genuine unmet active assembly demand, within the quantity coverable by
  eligible Reserve stock, using the existing demand and priority rules.
- **FR-003**: While a task is ordered and has not started, the system MUST
  maintain one shared order by recalculating its quantities and contributions
  against current demand, cancelling it if no quantity remains to order. Its
  number MUST remain the same for the lifetime of that task.
- **FR-004**: While a task is in progress, the system MUST suppress the creation
  of new replenishment tasks for the same warehouse and SKU across all
  causes of recalculation. The first accepted source scan fixes its ordered
  quantity and contribution membership. Existing live contributions may
  decrease under the existing rules. Any additional demand remains a current
  shortage until covered by available stock or a subsequent replenishment.
- **FR-005**: Actual transfers MUST continue to post when confirmed; the
  additional transferred quantity beyond original live contributions MUST
  remain available for picking under existing stock eligibility and allocation
  rules. An expected excess transfer MUST NOT be counted as available stock
  or a confirmed contribution for a waiting assembly.
- **FR-006**: Once the current task completes, the system MUST automatically
  recalculate current demand using actual posted stock, the existing fact and
  route reservations, eligible free stock, and existing picking priorities.
  It MUST issue one new order only for the coverable residual shortage (if
  any) after accounting for the transferred surplus and other stock changes.
- **FR-007**: Concurrent work and repeated requests MUST preserve the single
  open task invariant and the existing protection of stock movements and
  reservations against duplicate posting.
- **FR-008**: Each replenishment task MUST receive a stable number in the
  existing picking assembly format `yyMMdd-HHmmss`, based on the time the
  task was ordered and unique among replenishment tasks across warehouses,
  including tasks ordered at the same time and completed or cancelled tasks.
  It MUST retain its number across its lifetime. Both the Mobile replenisher's queue
  and task detail MUST show it. The queue card MUST identify the replenishment
  by its own number in the header and show the linked assembly numbers
  separately below. Picking cards MUST use the ordinary caption size for the
  number. Picking cards, replenishment queue cards and task detail MUST display
  the last four digits 30 percent larger than the preceding digits.
- **FR-009**: The Mobile picking shortages page MUST display the number of the
  warehouse and SKU's current open replenishment next to the icon for each
  SKU with a current shortage, irrespective of whether its assembly has a
  contribution to that task. Displaying a shared task MUST NOT change that
  assembly's ordered or allocated quantities or its actual shortage. The
  information MUST update on the page's normal reload and refresh actions.
- **FR-010**: A SKU with an outstanding shortage MUST show the current open
  task status: ordered in the standard interface blue, in progress in yellow,
  and unavailable in gray when there is no open replenishment and the shortage
  cannot presently be replenished. The gray icon MUST have no diagonal strike.
  The same colors MUST be used by the picking SKU, route and shortages views.
- **FR-011**: The picking replenishment indicator MUST use green for a SKU
  whose shortage is covered by actual replenishment as soon as sufficient
  eligible stock is available to complete its remaining pick, even if the
  replenisher is still returning the source pallet. A SKU that is still short
  uses the current open task's state.
- **FR-012**: The replenishment information dialog MUST distinguish the
  assembly's own ordered and in-progress quantities from its expectation of
  another task's transferred surplus when it has no explicit contribution.
  It MUST show accurate available and uncovered quantities.
- **FR-013**: In an active assembly, the shortages page MUST display both
  current shortages and the green results of replenishments that covered its
  shortages, using one card per SKU. A green result MUST display the number of
  the replenishment that covered that assembly's SKU and remain visible until
  the assembly closes or is cancelled, including after the full planned
  quantity is picked.
  The result MUST remain available after refresh and reopening the application.
  The actual shortage count MUST include only SKUs with current shortages.
  An empty-list message MUST appear only when there are no displayed cards.
- **FR-014**: The system MUST identify the replenishment that covered the
  assembly's shortage even if the assembly had no explicit contribution and
  its picker did not view the task while it was active. This result identifies
  the relevant replenishment without creating an ordered contribution or a
  reservation for any expected surplus. A successor ordered for other
  assemblies MUST NOT replace this result. If the assembly's SKU develops a
  new shortage, its card MUST display the current shortage and the current
  open replenishment if any; after the new shortage is covered by
  replenishment, the green card shows that replenishment's number. If instead
  other stock changes resolve the new shortage, the last successful
  replenishment result for the SKU remains visible.
- **FR-015**: The system MUST recommend eligible Reserve sources for a
  replenishment in FEFO order. Among candidates with the same earliest
  eligible expiration, it MUST prioritize ascending total available quantity
  of the requested SKU across the cell's eligible expiration groups. Other
  SKUs in the cell do not affect that quantity. Existing source eligibility
  and previously completed source rules apply. When there is an exact tie,
  use the existing stable address and identity order.
- **FR-016**: The recommended source MUST be calculated from current stock
  when the task is ordered or its unstarted recommendation is recalculated,
  and after source return if live demand remains. During an open source cycle,
  the held source remains the reference for that cycle. Quantity-based priority
  is advisory: another scanned source that passes the existing source
  eligibility and FEFO checks is accepted.
- **FR-017**: Every successful assembly closure, including a Manager-approved
  closure with a plan/fact discrepancy and a zero fact closure, MUST save the
  shortages view as it exists immediately before the assembly's status, route
  reservations and stock change through closure. It MUST preserve the visible
  SKU rows (FR-009–014), closing plan and fact, quantities of availability,
  actual shortage, ordered/in-progress/uncovered quantities and shared-task
  indication, and the task number and state used for each indicator. An empty
  snapshot is valid. The snapshot MUST commit atomically with warehouse closure.
- **FR-018**: The closing snapshot MUST remain immutable after successful
  closure, irrespective of later stock, source, task, contribution or catalog
  changes and replays of the close or exchange operation. A failed or rolled
  back closure MUST leave no snapshot for that attempt.
- **FR-019**: Scanning a linked 1C shipping document from the existing picking
  workplace MUST allow an authorized operator to reopen the closed assembly
  and access its saved shortages and information dialogs, with the same card,
  icon, number, quantity and shortage-count semantics as at closure. SKU and
  shortages MUST clearly identify closing-state data, including after refresh.
  Historical review MUST permit informational actions on the saved cards;
  picking, returning, live stock lookup and the working route are unavailable.
  Existing warehouse/access checks and 1C
  document status and permitted exchange retries MUST continue to apply.
- **FR-020**: Upon receiving a completed replenishment task from a successful
  command, retry or refresh, the Mobile work page MUST automatically return to
  the replenishment queue when no command outcome is pending. A task with
  remaining work MUST stay open. Failed commands and failed task reads MUST
  keep the page open with an explanation and the appropriate retry or refresh.

### Key Entities

- **Replenishment task**: Numbered work for a single SKU in one warehouse;
  carries an order, transferred quantities, lifecycle state, assigned operator
  and source cycles. Its first source scan marks the start of active work.
- **Replenishment contribution**: An assembly's explicit share of the order,
  with ordered and remaining quantities. Waiting for the outcome of an active
  task does not itself constitute a contribution.
- **Current picking shortage**: The assembly SKU's unmet need after confirmed
  picks, usable route reservations and eligible free Storage stock; it can
  change while a replenishment is in progress.
- **Replenishment result for an assembly**: The numbered replenishment that
  resolved a shortage for one of the assembly's SKUs and remains visible on
  the shortages page until the assembly closes, independently of whether
  its formal contribution was part of the task.
- **Closing shortages snapshot**: The assembly's immutable view of remaining
  shortages and successful replenishment results at the moment of warehouse
  closure, including the quantities and indicators used to present those rows.
  Lives with the closure result and is available for historical review.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: In all scenarios including concurrent requests, the number of
  ordered or in-progress tasks combined never exceeds one per warehouse/SKU.
- **SC-002**: A started order retains its original ordered quantity and
  contributor membership in every late-demand scenario, and no parallel
  task becomes available to a second replenisher for that same warehouse/SKU.
- **SC-003**: Full, partial and zero surplus scenarios yield respectively no
  successor when covered, a correctly reduced successor when still partially
  short, and the unchanged remaining demand subject to current Reserve
  availability when no surplus is transferred.
- **SC-004**: All refreshed cards with a current shortage for the same
  warehouse/SKU show the identical number and state of the current open task,
  including assemblies without explicit contributions, and switch to its
  successor's number when a successor is ordered.
- **SC-005**: All four picking indicator states use the specified colors and
  no unavailable indicator displays a diagonal strike.
- **SC-006**: Each replenishment has one unique number in the standard
  date-time format; simultaneous orders are distinguishable, and its number
  agrees in every picker shortage card and replenisher queue or task detail
  that displays that task. The complete number is visible with its last four
  digits emphasized on those views.
- **SC-007**: Every SKU whose shortage was covered by replenishment retains
  its card until assembly closure, with a green icon and corresponding task
  number whenever its current needs are covered,
  including surplus-only coverage and fully picked SKUs. The shortage count
  remains equal to the number of SKUs that are actually short, including
  when the retained green cards are the only cards displayed.
- **SC-008**: First and subsequent source recommendations follow FEFO and
  ascending available SKU balance for equal earliest expiration in all
  validation scenarios. Existing checks still allow a different eligible
  source at the same FEFO priority.
- **SC-009**: In all closed-assembly review scenarios, each displayed shortage
  or retained result matches its closing card and count, including after later
  completion/cancellation of a shared task, new orders and stock changes.
- **SC-010**: A successful closure has one immutable historical snapshot, and
  failed closure, repeated close requests and exchange retries leave the
  closure and stock history consistent. An authorized operator can review
  that snapshot through a repeat scan of a linked shipping document.

- **SC-011**: On Mobile, confirmed replenishment completion returns to the
  refreshed queue. Incomplete source work and failures retain the task page,
  with actionable feedback in each error scenario.

## Assumptions

- The developer will clear the development database's operational data before
  applying this feature's migrations. Existing replenishment work and closed
  assemblies require no data conversion.
- The existing priority, expiry eligibility, warehouse stock protections,
  source-pallet workflow, actual movement posting, and surplus allocation
  rules described in [inventory](../../.specify/memory/current/inventory.md#replenishment)
  continue to apply with the refined source recommendation rule in FR-015–016.
- Waiting for a replenishment does not reserve its expected surplus, change
  a historical distribution, or alter the cancellation/physical-return rules
  for its original contributors.
- Open tasks are `Ordered` or `InProgress`; the latter continues across all
  necessary source cycles until original live demand is satisfied and no
  pallet remains held. A different warehouse or SKU has independent work.
- The shortages page retains the existing reload and refresh behavior and
  shared replenishment indicator across Mobile picking views. Retention of
  green results after the SKU is fully picked applies to the shortages page.
- The reference to a replenishment result for a late assembly serves as its
  coverage notification. The formal contribution and allocation history still
  represent the actual order and distribution.
- The number currently shown on the replenishment queue card is the number
  of a linked picking assembly (or a list of assembly numbers). The header
  will use the new replenishment number while retaining the assembly numbers
  as separate information.
- Closing snapshots apply to warehouse closure (`Закрыть и отгрузить`),
  including closure with pending 1C exchange. Cancelled assemblies follow
  their existing cancellation workflow. One final view per assembly captures
  the last state of each displayed SKU; individual task and transfer history
  continues to live in the existing replenishment records.
