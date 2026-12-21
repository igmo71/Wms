# Current identity and access

## Identity and access

WebApp uses ASP.NET Core Identity with three independent roles. `Operator`
performs ordinary warehouse operations; `Manager` makes receiving control
decisions and handles exceptions; `Administrator` grants access to the
«Конфигурация» group (user administration, badge printing and cutover from the
legacy WMS). Combined duties require explicit membership in each relevant role.
`Operator` and `Manager` may intentionally share permissions for operations or
information required by both warehouse roles. Review and change individual
grants in response to a concrete business or access-control need.
The home page, Web sign-in and personal account management are shared account
features.
Receiving manager actions require explicit `Manager` membership, including
for an administrator. Mobile
receiving and putaway require `Operator`; approving a Mobile manager exception
also requires `Manager`. Adding a SKU barcode through Mobile also requires
participation in the current receiving cycle. Web receiving is readable to
either role. A Web `Manager` can change order sources, complete a cycle, close an already filled
LPN, correct or delete a closed LPN, delete an unplaced receiving order,
and reopen an order without `Operator`.
An `Operator` with `Manager` may edit, clear, or cancel another user's open LPN
in Mobile.
Imported catalog lists are visible to `Manager`; manual
synchronization from WebApp or the catalog import API requires `Manager` at
execution. Removing a local barcode association on the Web barcode page also
requires `Manager` at execution; imported associations cannot be removed there.
Changing the SKU expiration-tracking flag also requires `Manager` at execution;
the one-time opening-stock command may enable it from accepted source rows
marked `Да` under explicit `Administrator` membership. This command never
disables an already enabled flag. TSD inventory count commands require `Operator`,
including posting with differences. Manual cell stock correction requires
`Operator` on TSD and either `Operator` or `Manager` in Web. Web inventory count
history, coverage, discrepancies, their lookups, document cards, missed-cell
printing and Excel export are available to `Operator` and `Manager`. Web draft deletion checks the explicit `Manager` role at
execution. The [cell mixing permission](inventory.md) requires
`Manager` at execution. Zone and cell topology, manual cell holds and address
label printing require `Manager`.
Inventory transfer commands require `Operator`. For a complex transfer only
its assigned operator can post movements, complete the document or delete its
draft. Mobile limits complex transfer lists, detail and group lookup to that
operator. Web Managers can review another operator's complex transfers.
The Web [stock reconciliation report](clients.md#stock-reconciliation-report)
requires explicit `Manager` membership at the page and when reading balances.
The Web [cell stock statement](clients.md#cell-stock-statement) and
[empty cells report](clients.md#empty-cells-report) require explicit
`Manager` membership for the pages, report reads, and filter lookups.
The Web [mixed stock report](clients.md#mixed-stock-report) requires
`Manager` membership for the page and report reads. The cutover protocol shows
its own mixed-stock information as part of configuration.
Web balances, movements, turnovers, undated-expiration stock, employee performance
and employee motivation (including breakdowns) require `Operator` or `Manager`.
The Web LPN list and batch issuance require `Operator` or `Manager`; the label
printing endpoint requires `Operator`.
The cutover topology confirmation command
and the opening-stock confirmation command require explicit `Administrator`
membership.

The Web home page presents the product and a sign-in link before authentication.
Shortcuts to operational pages appear according to the signed-in user's roles.
Public self-registration is not offered. Administrator-created accounts are
confirmed local accounts with one or more WMS roles whose rights combine. An
administrator may change their other roles but cannot block themselves or remove
their own `Administrator` membership.
The last active administrator cannot be blocked or lose that membership, including
through concurrent user-management requests.

Web and Mobile sign-in show a dropdown of confirmed accounts with an email,
excluding accounts blocked by an administrator. The list sorts by display name
and then by email. Matching names appear as separate options with the same
label. The selected email identifies the account in the sign-in request.
Mobile reads the names and emails before sign-in using
`GET /api/mobile/v1/auth/accounts`. The list contains accounts with `Operator`
or `Manager` membership, which also authorizes Mobile login, session refresh
and common warehouse lookups. Individual warehouse workflows have their own
role checks.

Web and Mobile use the same Identity password. Setting or changing a password
requires only a length of 3 to 100 characters. Existing passwords are verified
as stored.

User creation and updates save memberships and account state atomically. A changed
WMS role set or block state also updates the security stamp in that transaction;
reordering the same roles does not invalidate sessions. Web cookies and connected
circuits retain their existing 30-minute stamp-validation interval. Mobile rejects
an old stamp on refresh; an issued access token remains valid until expiration.
Signing in again loads all current role claims. Instant session revocation is not
provided.

An `ApplicationUser` may have an optional default warehouse. Administrators
assign only a non-deleted warehouse. The Web user list displays the assigned
warehouse name and leaves the column empty for accounts without an assignment.
Mobile reads it from `/me` on sign-in or
session restoration and selects it across receiving, shipping, inventory count
and transfer workflows. A manual warehouse change carries to later workflows
only while that app process runs; logout, a new sign-in, or app restart resets
selection to the account default. Without a default, Mobile automatically
selects a sole available warehouse. If the assigned warehouse is unavailable,
Mobile requires an explicit choice. LPN putaway continues to use the LPN's
warehouse.

On Web pages with a warehouse selector, the initial selection comes from the
user's active default warehouse when it is available in that page's options.
A warehouse supplied by a link or by an opened record takes precedence. Manual
selection, including clearing to all warehouses where supported, belongs to
the page. Without an available default, the page uses its usual initial state.

Web warehouse queues require `Operator`. An assigned default warehouse scopes
access to that warehouse and requires an active warehouse with a configured
queue mode. An account without an assignment can use the read-only overview
of active warehouses. Its warehouse filter narrows the board within that scope.
Store start and completion require a default warehouse in `Store` mode. The
server resolves that assignment for each command and checks the badge owner's
current `Operator` membership, account access and active default warehouse.
The session, order and badge warehouse must match.
Access to the warehouse queue discrepancy reason catalog and its maintenance
commands requires `Manager`. The working store card offers active reasons by
order kind to the operator.

`ApplicationUser.DisplayName` is used for audit and reports, falling back to
`UserName`. Operational records retain the Identity user id, so renamed users
change historical display and deleted users display the stored id.

«Печать бейджа» in a saved user card opens the browser print dialog. The
print endpoint checks current `Administrator` membership. The badge shows the
saved display name and a QR code with the account GUID in the standard
hyphenated format.

Startup initializes roles idempotently, assigns `Operator` to existing users
without a role, and creates a missing bootstrap administrator from
`IdentityBootstrap` configuration. Startup preserves additional roles explicitly
assigned to the bootstrap administrator; it does not automatically grant `Manager`.

Mobile uses the same confirmed accounts. A transient refresh failure
(transport, `408`, `5xx`, or an unreadable successful response) retains the
session and does not replay the request with a stale token. A definitive refresh
rejection (`400` or `401`), or an authenticated API `401`, clears the session.

Mobile restores its session for the configured API origin from protected device
storage once per app process and then shares one in-memory snapshot between
sign-in and authenticated HTTP calls. An unscoped session from an older APK is
ignored. Expiration is checked on every request; refreshing a token persists it
before replacing the cached snapshot. Logout and definitive rejection clear
both memory and protected storage. A pending restore or a save already queued
before that clear cannot restore the old credentials; a write finishing after
clear is removed from protected storage before subsequent storage operations.
The refresh response can replace only the session that initiated the refresh.
A delayed rejection clears only the session used by that request. An explicit
later sign-in can save a new session normally.
