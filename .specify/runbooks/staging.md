# WMS standalone staging

English · [Русский](staging.ru.md)

This runbook covers independent `dev` and `test` deployments on `vm-xms-dev`.
They use separate databases, ports, and application containers, and share one
Caddy instance with a persistent internal CA. WebApp and standalone Mobile use
HTTPS through Caddy. Each 1C environment can use its HTTPS API hostname after
the [notification check](#test-1c-over-https).

## Topology

| Environment | Service | HTTP | HTTPS |
| --- | --- | --- | --- |
| dev | WebApi | `8206` | `8216` |
| dev | WebApp | `8207` | `8217` |
| test | WebApi | `8306` | `8316` |
| test | WebApp | `8307` | `8317` |

Mobile Dev and Test use their respective API hostnames over `443`. Warehouse
Wi-Fi must resolve those full names in corporate DNS. The previous port-based
APKs use `https://vm-xms-dev:8316/` and need the `dobroga.local` search domain.

<a name="https-pilot-for-test"></a>
## HTTPS through Caddy

One `Caddyfile` defines the existing port-based addresses and HTTPS hostnames
for both environments. The WebApps use `https://dev.wms.dobroga.ru` and
`https://test.wms.dobroga.ru`. The API hosts
`https://api.dev.wms.dobroga.ru` and `https://api.test.wms.dobroga.ru` serve
Mobile V1 and authenticate 1C notifications with separate accounts. Caddy
uses the internal CA in `wms-caddy-data`.

On the Windows Docker host, keep a copy of the running deployment's proxy
files for rollback. Copy the new `Caddyfile` and
`docker-compose-caddy.yml` to `C:\Deploy\WMS`. Confirm that the Dev and Test
containers use their intended databases and 1C instances. From the deployment
directory, start existing containers if stopped and validate Caddy.

```powershell
docker compose --env-file dev.env -f docker-compose.yml start
docker compose --env-file test.env -f docker-compose.yml start
docker compose -f docker-compose-caddy.yml config --quiet
docker compose -f docker-compose-caddy.yml run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
```

When Caddy reports `Valid configuration`, apply the proxy configuration
on the Docker host.

```powershell
docker compose -f docker-compose-caddy.yml up -d caddy
```

Compose publishes TCP `443` on `192.168.1.55` alongside the existing HTTPS
ports. The first update from the split configuration recreates Caddy and
causes a brief interruption. It reuses the CA and account volumes.

On a workstation that trusts the existing Caddy root, sign in at
`https://test.wms.dobroga.ru`. Probe the API without credentials and expect
`HTTP 401`.

```powershell
$testMeUrl = 'https://api.test.wms.dobroga.ru/api/mobile/v1/me'
curl.exe -sS -o NUL -w 'HTTP %{http_code}\n' $testMeUrl
```

If Windows `curl.exe` reports Schannel error `CRYPT_E_NO_REVOCATION_CHECK`,
retry the probe with the following command. The option tolerates unavailable
revocation information and keeps certificate trust and hostname checks.

```powershell
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' $testMeUrl
```

For device acceptance, [install the Release APK](#5-mobile).

To roll back the proxy, restore the previous deployment's proxy files and run
the Compose command that started that version. Keep the existing named volumes.

<a name="dev-mobile-api-over-https"></a>
### Dev WebApp and Mobile API over HTTPS

After the [proxy deployment](#https-pilot-for-test), update routes by copying
`Caddyfile` to `C:\Deploy\WMS`. Confirm that `wms-webapi-dev` is running and
validate the mounted configuration before reloading the shared proxy.

```powershell
docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }
docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
```

Sign in at `https://dev.wms.dobroga.ru`. Check that
`https://api.dev.wms.dobroga.ru/api/mobile/v1/me` and the corresponding Test
URL both return `401` without a token.

<a name="test-1c-over-https"></a>
### 1C over HTTPS in Dev and Test

After the [proxy deployment](#https-pilot-for-test), set up the account on the
Windows Docker host. Caddy keeps separate accounts for the two environments.

| Environment | Integration node | HTTPS server | Login | HTTP rollback port |
| --- | --- | --- | --- | --- |
| Dev | `wms-dev` | `api.dev.wms.dobroga.ru` | `wms-dev-onec` | `8206` |
| Test | `wms-test` | `api.test.wms.dobroga.ru` | `wms-test-onec` | `8306` |

#### 1. Select the environment

Run the commands on the Windows Docker host in one PowerShell session.
Select `dev` or `test` once. The commands derive the login, Caddy account
directory, and API URL from that value.

```powershell
$wmsOneCEnvironment = ([string](Read-Host 'Environment (dev or test)')).Trim().ToLowerInvariant()
if ($wmsOneCEnvironment -notin @('dev', 'test')) { throw 'Choose dev or test' }

$wmsOneCUser = "wms-$wmsOneCEnvironment-onec"
$wmsOneCAccountDirectory = "/config/$wmsOneCUser"
$wmsOneCApi = "https://api.$wmsOneCEnvironment.wms.dobroga.ru"
```

#### 2. Generate a bcrypt hash of the password

Choose a new password for the 1C integration node in the selected environment.
For a password rotation, keep the previous password until verification is
complete. Run this command by itself and enter the new password at the Caddy
prompt. Input is hidden. If Caddy prompts for confirmation, enter it again.

```powershell
docker exec -it wms-caddy caddy hash-password --algorithm bcrypt
```

The command computes and prints a bcrypt hash beginning with `$2a$`. Copy the
hash and run the next command by itself. Paste the hash when prompted with
**Paste the bcrypt hash from Caddy**.

```powershell
$wmsOneCHash = Read-Host 'Paste the bcrypt hash from Caddy'
```

#### 3. Save the hash and reload Caddy

Save the hash for the selected environment's login in the `wms-caddy-config`
volume. The commands write the account file, validate the configuration,
and reload Caddy.

```powershell
if ($wmsOneCHash -notmatch '^\$2[aby]\$\d{2}\$[./A-Za-z0-9]{53}$') { throw 'Expected a bcrypt hash' }

"$wmsOneCUser $wmsOneCHash" | docker exec -i wms-caddy sh -c "umask 077; mkdir -p $wmsOneCAccountDirectory && cat > $wmsOneCAccountDirectory/account.tmp && mv $wmsOneCAccountDirectory/account.tmp $wmsOneCAccountDirectory/account.caddy"
if ($LASTEXITCODE -ne 0) { throw 'Could not save the Caddy account' }

docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }

docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy reload failed' }
```

Check authentication with HTTPS requests to the probe resource. Expect `401` from the
first request. For the second request, `curl.exe` prompts for the original
password from step 2. With valid credentials, expect `404` from WebApi.
WebApi has no `auth-check` handler, so the probe sends no document notification.

```powershell
$wmsOneCProbe = "$wmsOneCApi/api/1c/auth-check/notify"
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' -X POST $wmsOneCProbe
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' --user $wmsOneCUser -X POST $wmsOneCProbe
```

#### 4. Configure the 1C node and verify delivery

Open the integration node for the selected environment. Use the HTTPS server
and login from the same row, set the port to `443`, and enable HTTPS. In the
**Пароль** field, enter the original password from step 2 and choose
**«Записать и закрыть»**. Send a test notification. Confirm `200 OK` for the
`POST` in the Caddy log and verify that the document updated in the
corresponding WMS environment.

```powershell
docker logs --since 5m wms-caddy 2>&1 | Select-String '/api/1c/'
```

If the initial HTTPS cutover fails, restore `vm-xms-dev` and the HTTP port
from the table in the selected node, disable HTTPS, and clear the login
and password fields. If verification fails after password rotation,
repeat steps 2 and 3 with the previous password and restore it in the
**Пароль** field of the same node.

## First deployment

Run `dotnet`, `adb`, and `publish.ps1` from the repository root on the development
workstation. The publish script also needs Docker there to tag and push images.
Run Compose commands, export the Caddy certificate, and manage environment files
from `scripts/` on the Docker host.

### 1. Environment and network

On the Docker host, create the untracked environment files in `scripts/`:

```sh
cp dev.env.example dev.env
cp test.env.example test.env
```

Set a published `WMS_TAG`, distinct database connection strings, administrator
credentials, and 1C credentials. `dev.env` and `test.env` are secrets and must
not be committed. Compose explicitly maps their values to ASP.NET configuration.

Both Compose projects require the external network:

```powershell
docker network inspect xms-network
docker network create xms-network
```

Run the create command only when inspect reports that the network is absent.

`docker-compose.yml` mounts `openssl-legacy.cnf` because the current SQL Server
requires legacy TLS settings. Keep the file beside the Compose definition until
that server is upgraded; removing it earlier can break database connectivity.

### 2. Databases

The initial migrations are `CreateIdentitySchema` and
`CreateInitialWmsSchema`; the update command applies them and all later
migrations. Run it separately for empty dev and test databases:

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection "<dev connection string>"
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection "<test connection string>"
```

After baseline deployment, migrations are append-only and applied normally.

For a development database that may be discarded, the SQL scripts
`scripts/clear-wms-operational-data.sql` and
`scripts/clear-database-except-identity.sql` remove operational data; the second
also removes catalogs and topology. Stop WebApp, WebApi, and integration workers
first. Both preserve Identity, EF migration history, and the issued-LPN sequence,
but invalidate previously printed pallet labels. Review existing data and
migration compatibility separately before changing a non-disposable database.

### Cutover rehearsal database

Use an isolated disposable database for warehouse-cutover rehearsals. The
opening import confirms topology first, then one stock snapshot per warehouse.
Operational-data cleanup preserves the confirmed topology and resets the stock
stage, allowing a new snapshot against the retained cells. Keep both XLSX
files when they differ, the snapshot time, each source SHA-256 and the saved
import protocol with the rehearsal results. Inspect the protocol on the
Administrator «Переход со старой WMS» page
before accepting the rehearsal.
Before catalog synchronization, check the effective `ONEC_BASEADDRESS` for
that WebApp against the 1C UT database corresponding to the export. The
repository's development defaults use `dobroga2025_dev2`; a production export
may contain SKU GUIDs absent from that copy. A rehearsal that reads a different
1C database needs its own isolated environment so its catalog and other 1C
operations cannot affect shared dev/test work.

For another rehearsal, stop that environment's WebApp, WebApi and integration
workers. To retain topology and catalogs, run
`scripts/clear-wms-operational-data.sql` against the intended disposable database.
It removes operational work, balances, movements, stock-import audit and command
receipts, then returns the opening-import status to topology-only. Local SKU flags,
including expiration tracking enabled by the prior stock import, remain; review
them when the next export differs. To rebuild topology as well, restore a clean
disposable database or run `scripts/clear-database-except-identity.sql`, then
resynchronize the 1C SKU and unit catalogs before loading stock.
The full-clear script also removes opening-import records, audit, movements,
balances, topology and catalogs, while preserving Identity and migration history.
Recreate the target warehouse and its access settings before the next import.
The operational cleanup keeps the topology import record, its audit and command
receipts, and catalog-change history. It clears the former stock summary so the
saved protocol describes the current stage.
Database cleanup is an environment operation, never a cutover-page action.

At the final transition, complete or separately resolve open work in the old
WMS, stop its warehouse operations, and export the complete workbook. Preview
and confirm topology in the new WMS; synchronize SKU and unit catalogs; preview
and confirm stock from the same or a later workbook with its recorded Moscow-time
snapshot. Inspect the saved protocol and balances, then resume warehouse work
only in the new WMS. The export does not migrate unfinished orders, LPNs or
transfers. The [opening stock rules](../memory/current/inventory.md#opening-stock-cutover)
describe the import checks and stored protocol.

### 3. Publish and start applications

Publish both container images with one tag. The script generates a timestamp tag
unless `-Tag` is supplied. Each image uses a fresh temporary publish directory so
dependency files in earlier builds cannot carry over.

```powershell
.\scripts\publish.ps1
```

Set the emitted tag in the target environment file, then on the Docker host run:

```powershell
docker compose --env-file dev.env -f docker-compose.yml up -d --force-recreate
docker compose --env-file test.env -f docker-compose.yml up -d --force-recreate
docker compose --env-file dev.env -f docker-compose.yml ps
docker compose --env-file test.env -f docker-compose.yml ps
```

Expected containers are `wms-webapi-dev`, `wms-webapp-dev`,
`wms-webapi-test`, and `wms-webapp-test`.

### 4. Caddy and client trust

[Deploy Caddy](#https-pilot-for-test), then inspect its startup logs.

```powershell
docker compose -f docker-compose-caddy.yml logs caddy
```

Do not use `docker compose down -v`: deleting `wms-caddy-data` replaces the CA
and invalidates client trust. A `502` normally means an application container
is absent or not attached to `xms-network`.

On the Docker host, export the public root certificate after first deployment
or an intentional CA replacement:

```sh
docker cp wms-caddy:/data/caddy/pki/authorities/local/root.crt ./wms-caddy-root.crt
```

Copy only the public certificate to `scripts/wms-caddy-root.crt` on the
development workstation. Never distribute the CA private key. Install the
root from an elevated terminal:

```powershell
certutil -addstore -f Root .\scripts\wms-caddy-root.crt
```

On Android, copy and install it as a **CA certificate**:

```powershell
adb devices
adb push .\scripts\wms-caddy-root.crt /sdcard/Download/wms-caddy-root.crt
```

The Mobile network policy trusts user-installed roots for the exact Dev and
Test API hostnames. The Prod hostname uses the Android system trust store.
Keep Caddy's `default_sni vm-xms-dev` for older APKs on Urovo Android 9 devices
that omit SNI for the single-label host.

### 5. Mobile

Choose the build profile with `WmsMobileEnvironment`. Debug defaults to
`local` and Release defaults to `test`.

| Profile | Launcher name | Android package | API URL |
| --- | --- | --- | --- |
| `local` | WMS Local | `ru.igmo.wms.mobile.local` | `https://localhost:7249/` |
| `dev` | WMS Dev | `ru.igmo.wms.mobile.dev` | `https://api.dev.wms.dobroga.ru/` |
| `test` | WMS Test | `ru.igmo.wms.mobile.test` | `https://api.test.wms.dobroga.ru/` |
| `prod` | WMS | `ru.igmo.wms.mobile` | `https://api.wms.dobroga.ru/` |

The staging Compose stack serves Dev and Test. Prepare the Prod endpoint,
system-trusted TLS chain, and release signing before distributing the Prod APK.

From the worktree root, publish the Dev and Test ARM64 APKs to separate
artifact directories.

```powershell
dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 -p:WmsMobileEnvironment=dev -p:AndroidPackageFormats=apk --artifacts-path .\artifacts\mobile-dev
dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 -p:WmsMobileEnvironment=test -p:AndroidPackageFormats=apk --artifacts-path .\artifacts\mobile-test
```

After successful publication, install the signed APKs for the profiles to
be tested.

```powershell
adb install -r .\artifacts\mobile-dev\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.dev-Signed.apk
adb install -r .\artifacts\mobile-test\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.test-Signed.apk
```

Each package has its own app data and sign-in session. Sign in again on the
first installation of the new Test APK. After verifying it, remove the old
pilot APK with package `ru.igmo.wms.mobile` from devices that will receive Prod.
Removal clears the old app's local data. An update with `adb install -r`
preserves app data for the same package and signing key.

## Verification

1. Open `https://test.wms.dobroga.ru` without a certificate warning.
2. On warehouse Wi-Fi with USB disconnected, open each installed APK. Verify
   the environment label on the sign-in screen and on an operational page.
   In **Проверить подключение**, check the environment, its API hostname and
   the expected HTTP `401` on the unauthenticated probe.
3. Sign in separately, scan a known SKU in diagnostics and open an operational
   queue or document from the corresponding Dev or Test database.

## Warehouse release rehearsal

Before a warehouse release, record one rehearsal with the application tag,
database migration version, Mobile build, warehouse, actors and results.

1. Restore a backup into an isolated test database, apply the release migrations
   and confirm that the selected application version works with that schema.
2. Check the enabled Web and Mobile workflows on representative dated stock.
   Include receiving, putaway, picking with replenishment, closing with
   shipment, and inventory count. When the release includes intra-warehouse
   transfers, exercise their supported stock scenarios. Verify the explicit
   Operator, Manager and Administrator permissions for the delivered operations.
3. Interrupt a warehouse command and repeat it after reopening its state. Check
   the single warehouse effect, movement history, balances and command receipt.
   Simulate PATCH/POST failures in the test 1C database and verify the retained
   warehouse fact and repeat of only the unconfirmed documents through the same
   closing action.
4. Verify the effective network access to incoming 1C endpoints and the
   environment's logging settings. Keep endpoints without authentication inside
   the trusted network. Review SQL/TLS compatibility and current dependency
   advisories through [issue 41](https://github.com/igmo71/Wms/issues/41).
5. Save the rehearsal results and link unresolved problems to their Issues.

## Routine update

1. Publish and record one tag.
2. Set `WMS_TAG` in the target env file.
3. Apply new migrations to that environment.
4. Recreate its WebApi and WebApp containers.
5. Rebuild and install Mobile only when Mobile changed.
6. Run smoke checks for the changed workflows.

Caddy and its CA remain untouched during an ordinary update.

## Connectivity checklist

When Mobile cannot reach WMS, check in this order:

1. On the Mobile start page, run **Проверить подключение**. The report appears
   on the screen and can be photographed or copied to the device clipboard.
   It records the last sign-in/session transport error, the device's active
   network interface, IP addresses, DNS servers and search domain, DNS lookup
   of the configured host, and an unauthenticated HTTPS request to `/me`.
   `401` means the request reached WebApi; the probe sends no credentials or
   token.
2. The device browser receives `401` from the Mobile `/me` URL without a
   certificate warning.
3. The root appears in Android's user-installed CA list.
4. The selected environment's WebApi and `wms-caddy` are running on
   `xms-network`.
5. Check Caddy logs for proxy or TLS errors, then check the corresponding WebApi
   log for the request.
6. The installed ARM64 package matches the intended Dev or Test profile.
7. For older APKs using `vm-xms-dev`, check Caddy's `default_sni` if its TLS
   logs report an empty `ServerName`.

Clearing application data is not a network diagnostic.

## Rollback

Set `WMS_TAG` to a previously published compatible tag and recreate the affected
application containers. Database rollback is a separate decision and is safe
only when that application version supports the current schema.

Stopping Caddy preserves HTTP access for 1C and retains the CA volumes:

```powershell
docker compose -f docker-compose-caddy.yml down
```
