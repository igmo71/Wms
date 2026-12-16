# Deploy WMS

English · [Русский](staging.ru.md)

Start with Test. This guide takes you from a new WMS database to a running
Docker deployment, a browser sign-in over HTTPS, a verified 1C exchange,
and an Android handheld (TSD) connected to WMS. Use the same steps with
separate settings and accounts for Dev. For a live warehouse, validate Test
first and then complete the [production setup](#production).

## Table of contents

- [Topology](#topology)
- [1. Prepare the infrastructure](#1-prepare-the-infrastructure)
- [2. Configure the environment and database](#2-configure-the-environment-and-database)
- [3. Publish images and start WMS](#3-publish-images-and-start-wms)
- [4. Set up HTTPS through Caddy](#4-set-up-https-through-caddy)
- [5. Configure 1C exchange](#5-configure-1c-exchange)
  - [1. Select the environment](#1-select-the-environment)
  - [2. Generate a bcrypt hash of the password](#2-generate-a-bcrypt-hash-of-the-password)
  - [3. Save the hash and reload Caddy](#3-save-the-hash-and-reload-caddy)
  - [4. Configure the 1C node and verify delivery](#4-configure-the-1c-node-and-verify-delivery)
- [6. Install Mobile on a handheld](#6-install-mobile-on-a-handheld)
- [7. Prepare and verify the warehouse](#7-prepare-and-verify-the-warehouse)
- [Prepare a production deployment](#prepare-a-production-deployment)
  - [Warehouse release rehearsal](#warehouse-release-rehearsal)
- [Update and roll back](#update-and-roll-back)
- [Troubleshoot connectivity](#troubleshoot-connectivity)
- [Cut over from a previous WMS](#cut-over-from-a-previous-wms)
  - [Reset a disposable database](#reset-a-disposable-database)

## Topology

[Back to contents](#table-of-contents)

Caddy accepts HTTPS on port `443` and routes by hostname. Browsers use
**WebApp**. Handhelds and incoming 1C notifications use **WebApi**. Inside
Docker, Caddy reaches the application containers over HTTP on `8080`.
WebApp and WebApi in the same environment share a WMS database in SQL Server.
WMS reads catalogs and source documents from 1C over OData.

| Environment | Environment file | WebApp | WebApi | Direct HTTP API / Web ports |
| --- | --- | --- | --- | --- |
| Dev | `dev.env` | `https://dev.wms.dobroga.ru` | `https://api.dev.wms.dobroga.ru` | `8206` / `8207` |
| Test | `test.env` | `https://test.wms.dobroga.ru` | `https://api.test.wms.dobroga.ru` | `8306` / `8307` |

The commands use the current staging host `vm-xms-dev` (`192.168.1.55`),
its deployment directory `C:\Deploy\WMS`, and the image registry at
`192.168.1.55:5000`. The direct HTTP ports serve existing clients and
integration rollback. The original Caddy HTTPS ports also remain available:
`vm-xms-dev:8216/8217` for Dev and `vm-xms-dev:8316/8317` for Test in
API / Web order. Use the hostnames on `443` for new deployments.

## 1. Prepare the infrastructure

[Back to contents](#table-of-contents)

| Where | Requirements |
| --- | --- |
| Development workstation | A checkout of the version to deploy, PowerShell, a .NET SDK for `net10.0`, [EF Core 10 CLI tools](https://learn.microsoft.com/ef/core/cli/dotnet), and Docker for container publishing. APK builds require the MAUI Android workload. Device installation requires ADB from Android SDK Platform-Tools. |
| Docker host | Docker Desktop in Linux container mode, Docker Compose, and access to the image registry. Reserve port `443` for Caddy. |
| SQL Server | A separate WMS database and connection string for each environment. The server must be reachable from the workstation for migrations and from the application containers. |
| 1C | A reachable OData publication, a WMS integration account, and the 1C extension that sends event notifications. Prepare the intended 1C database for each environment. |
| Corporate DNS and network | The hostnames in the table resolve to the Docker host. Browsers, warehouse Wi-Fi clients, and the 1C server can reach `443`. |

Provide a registry the workstation can push to and the Docker host can pull
from. For a separate installation, align these settings before starting:

- **Registry.** Pass its address using `-Registry` to `scripts/publish.ps1`
  and use the same address for both `image:` entries in `scripts/docker-compose.yml`.
- **Host and DNS.** Set the Docker host LAN address on the `443` mapping in
  `scripts/docker-compose-caddy.yml`. If hostnames change, align corporate DNS,
  `scripts/Caddyfile`, APK URLs in `Wms.Mobile/Wms.Mobile.csproj`, and the Android
  `network_security_config.xml` hostnames. Use the new API hostname in the 1C node.
- **External services.** Provide your own SQL Server database and OData
  publication. Compose starts the WMS applications and Caddy. SQL Server,
  1C, and the registry are provisioned separately.

<a name="first-deployment"></a>
<a name="1-environment-and-network"></a>
<a name="2-databases"></a>
## 2. Configure the environment and database

[Back to contents](#table-of-contents)

Copy these files from `scripts` to the deployment directory on the Docker host:

- `docker-compose.yml`
- `docker-compose-caddy.yml`
- `Caddyfile`
- `openssl-legacy.cnf`
- `dev.env.example`
- `test.env.example`

**On the Docker host**, select the environment and create its environment
file. This example starts Test. For Dev, set `$wmsEnvironment = 'dev'` and
repeat the steps with its database and configuration. Select the environment
again if you open a new PowerShell session.

```powershell
Set-Location C:\Deploy\WMS
$wmsEnvironment = 'test'
$wmsEnvFile = "$wmsEnvironment.env"

if (-not (Test-Path -LiteralPath $wmsEnvFile)) {
    Copy-Item -LiteralPath "$wmsEnvFile.example" -Destination $wmsEnvFile
}

docker network inspect xms-network *> $null
if ($LASTEXITCODE -ne 0) {
    docker network create xms-network
    if ($LASTEXITCODE -ne 0) { throw 'Could not create xms-network' }
}
```

Fill in the selected file. The examples already supply environment names and
direct HTTP ports. Keep completed `dev.env` and `test.env` files outside Git.

| Setting | Value |
| --- | --- |
| `DEFAULT_CONNECTION` | The selected environment's WMS database connection string. Both applications use it. |
| `ADMINISTRATOR_EMAIL`, `ADMINISTRATOR_PASSWORD`, `ADMINISTRATOR_DISPLAYNAME` | The initial administrator account WebApp creates on startup. |
| `ONEC_USERNAME`, `ONEC_PASSWORD` | The account WMS uses to call 1C. |
| `WMS_ENVIRONMENT` | Compose project and container suffix. Use `dev`, `test`, or `prod`. |
| `ASPNETCORE_ENVIRONMENT` | Required for both containers. Set `Dev` in `dev.env`, `Test` in `test.env`, or `Production` in `prod.env`. Match the case shown. |
| `WMS_TAG` | Tag for both WMS images. Set it after publishing in step 3. |

Both images include `appsettings.Dev.json`, `appsettings.Test.json`, and
`appsettings.Production.json`. `ASPNETCORE_ENVIRONMENT` selects the file
that provides `OneCClient:BaseAddress`. To change a deployment's OData URL,
update the corresponding file in both `Wms.WebApp` and `Wms.WebApi` before
publishing the images. Local launch profiles use `appsettings.Development.json`.

The staging SQL Server needs the compatibility settings in
`openssl-legacy.cnf`. Keep that file beside the Compose file while the
server requires them.

**On the workstation**, run the migration from the repository root.
Replace `<connection string>` with a workstation-accessible connection
string for the same selected database. On a new installation this applies
`CreateIdentitySchema`, `CreateInitialWmsSchema`, and subsequent migrations.

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection "<connection string>"
```

<a name="3-publish-and-start-applications"></a>
## 3. Publish images and start WMS

[Back to contents](#table-of-contents)

**On the workstation**, publish the WebApi and WebApp images from the
repository root:

```powershell
.\scripts\publish.ps1
```

The script pushes both Linux x64 images with the same tag. It defaults to a
timestamp. Pass `-Tag` to choose a tag explicitly. Set the printed
`WMS_TAG` in the selected environment file **on the Docker host**.

**On the Docker host**, start the applications from the same directory and
PowerShell session where you set `$wmsEnvFile`:

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'WMS Compose validation failed' }

docker compose --env-file $wmsEnvFile -f docker-compose.yml up -d
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps
```

Both services should be `Up` in the `ps` output. Test creates
`wms-webapp-test` and `wms-webapi-test`. Dev creates `wms-webapp-dev` and
`wms-webapi-dev`. If a container exits or restarts, inspect the logs for
that environment:

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml logs --tail 60 wms-webapp wms-webapi
```

At this point, check the tag, database connection, and migration state if
startup fails. Browser sign-in comes after starting Caddy.

<a name="https-pilot-for-test"></a>
<a name="https-through-caddy"></a>
<a name="dev-mobile-api-over-https"></a>
<a name="4-caddy-and-client-trust"></a>
## 4. Set up HTTPS through Caddy

[Back to contents](#table-of-contents)

**On the Docker host**, validate and start the proxy from the deployment
directory. One Caddy instance serves Dev and Test. If only one environment
has started, verify that environment's addresses.

```powershell
docker compose -f docker-compose-caddy.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'Caddy Compose validation failed' }

docker compose -f docker-compose-caddy.yml run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }

docker compose -f docker-compose-caddy.yml up -d caddy
docker compose -f docker-compose-caddy.yml ps
```

On first validation, Caddy may report that the 1C account files are missing.
Step 5 creates them. Caddy stores its CA in `wms-caddy-data` and 1C accounts
in `wms-caddy-config`. Keep both volumes through updates and shutdowns.
`docker compose down -v` removes Compose volumes. Moving from the old
split proxy files may recreate Caddy and briefly interrupt HTTPS.

Export the public root certificate **on the Docker host**:

```powershell
docker cp wms-caddy:/data/caddy/pki/authorities/local/root.crt ./wms-caddy-root.crt
```

Copy the result to the workstation, for example to Downloads. Install it
from an elevated PowerShell session. The CA private key stays on the server.

```powershell
$wmsCaFile = Join-Path $env:USERPROFILE 'Downloads\wms-caddy-root.crt'
certutil -addstore -f Root $wmsCaFile
```

From the workstation, open the selected WebApp and sign in with the initial
administrator from the environment file. Probe WebApi with a request that carries no token.
The example uses Test. For Dev, use the API hostname from the table.

```powershell
$wmsMobileMe = 'https://api.test.wms.dobroga.ru/api/mobile/v1/me'
curl.exe -sS -o NUL -w 'HTTP %{http_code}\n' $wmsMobileMe
```

Expect `HTTP 401`. If Windows `curl.exe` reports
`CRYPT_E_NO_REVOCATION_CHECK`, retry with the option below. Hostname and
certificate trust checks remain active when revocation information is
unavailable.

```powershell
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' $wmsMobileMe
```

For subsequent route-only changes, copy the updated `Caddyfile` into the
deployment directory, validate the mounted file, and reload Caddy:

```powershell
docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }

docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
```

<a name="test-1c-over-https"></a>
## 5. Configure 1C exchange

[Back to contents](#table-of-contents)

For outbound calls, WMS uses OData and the ONEC_* environment variables.
The 1C extension sends incoming event notifications using a separate login
and password, which Caddy checks on the notification routes. The 1C server
must trust the root certificate from step 4 and resolve the intended WebApi
hostname. Confirm that you are configuring the correct 1C database.

After the [proxy deployment](#https-pilot-for-test), set up the account on the
Windows Docker host. Caddy keeps separate accounts for the two environments.

| Environment | Integration node | HTTPS server | Login | HTTP rollback port |
| --- | --- | --- | --- | --- |
| Dev | `wms-dev` | `api.dev.wms.dobroga.ru` | `wms-dev-onec` | `8206` |
| Test | `wms-test` | `api.test.wms.dobroga.ru` | `wms-test-onec` | `8306` |

#### 1. Select the environment

[Back to contents](#table-of-contents)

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

[Back to contents](#table-of-contents)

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

[Back to contents](#table-of-contents)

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

[Back to contents](#table-of-contents)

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

<a name="5-mobile"></a>
## 6. Install Mobile on a handheld

[Back to contents](#table-of-contents)

Each profile has its own Android package, API URL, and sign-in session.
WMS Dev and WMS Test can run side by side. Debug defaults to `local` and
Release to `test`. Set `WmsMobileEnvironment` explicitly when publishing.

| Profile | Launcher name | Android package | API URL |
| --- | --- | --- | --- |
| `local` | WMS Local | `ru.igmo.wms.mobile.local` | `https://localhost:7249/` |
| `dev` | WMS Dev | `ru.igmo.wms.mobile.dev` | `https://api.dev.wms.dobroga.ru/` |
| `test` | WMS Test | `ru.igmo.wms.mobile.test` | `https://api.test.wms.dobroga.ru/` |
| `prod` | WMS | `ru.igmo.wms.mobile` | `https://api.wms.dobroga.ru/` |

**On the workstation**, connect the handheld over USB and enable USB debugging
on the device. Run the installation commands in the same PowerShell window.
The block below looks up `adb.exe` in `PATH` and uses a full path if PowerShell
cannot find the command. The example uses the staging workstation's path.
If your Android SDK is installed elsewhere, enter your own path to `adb.exe`
under `platform-tools`. Install
[Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools)
if needed.

```powershell
$wmsAdbCommand = Get-Command adb.exe -CommandType Application -ErrorAction SilentlyContinue
if ($wmsAdbCommand) {
    $wmsAdb = $wmsAdbCommand.Source
} else {
    $wmsAdb = 'C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe'
}
if (-not (Test-Path -LiteralPath $wmsAdb -PathType Leaf)) {
    throw 'Set $wmsAdb to the full path to adb.exe in Android SDK Platform-Tools'
}
& $wmsAdb devices
```

Continue when the handheld appears with status `device`. If it shows
`unauthorized`, approve USB debugging on the device and rerun
`& $wmsAdb devices`.

For Dev or Test, copy the public Caddy root certificate exported in step 4
and install it in Android settings as a **CA certificate**. A handheld that
already trusts this host's CA can use its existing installation.

```powershell
$wmsCaFile = Join-Path $env:USERPROFILE 'Downloads\wms-caddy-root.crt'
& $wmsAdb push $wmsCaFile /sdcard/Download/wms-caddy-root.crt
```

For device acceptance, enable diagnostics by setting `"ShowDiagnostics": true`
in `Wms.Mobile/Resources/Raw/mobile-api.json` before publishing. The device
browser can probe `/api/mobile/v1/me` with any APK installed.

From the repository root, publish the ARM64 APK and install it. This example
selects Test. To install Dev, set `$wmsProfile` to `dev` and repeat the block.
The profiles use separate artifact directories.

```powershell
$wmsProfile = 'test'
if ($wmsProfile -notin @('dev', 'test')) { throw 'Choose dev or test' }

dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 "-p:WmsMobileEnvironment=$wmsProfile" -p:AndroidPackageFormats=apk --artifacts-path ".\artifacts\mobile-$wmsProfile"
if ($LASTEXITCODE -ne 0) { throw 'APK publication failed' }

$wmsApk = ".\artifacts\mobile-$wmsProfile\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.$wmsProfile-Signed.apk"
& $wmsAdb install -r $wmsApk
```

`adb install -r` preserves data on updates with the same package and signing
key. The new WMS Test package `ru.igmo.wms.mobile.test` installs alongside the
initial pilot APK and requires a new sign-in. On devices that will receive
Prod, verify the new Test APK and then remove the old pilot package
`ru.igmo.wms.mobile`. Removal clears that app's local data.

Disconnect USB and join the warehouse Wi-Fi. Check the environment label
on the sign-in screen and an operational page. In **«Проверить подключение»**,
when diagnostics are enabled, check the API hostname and the `401` response
to the unauthenticated probe. Sign in, open a queue or document from the
correct environment, and verify that a known SKU scans correctly.

<a name="verification"></a>
## 7. Prepare and verify the warehouse

[Back to contents](#table-of-contents)

1. Create users in WebApp and assign roles. Handheld tasks require
   `Operator`, manual catalog synchronization requires `Manager`, and
   access and topology administration require `Administrator`. Assign the
   required roles explicitly and confirm each user's warehouse access.
   [Roles and access](../memory/current/identity.md#identity-and-access)
2. Prepare the warehouse, zones, and cells. Synchronize SKU and unit catalogs
   from 1C. When moving a live warehouse, import opening stock using the
   [cutover procedure](#cutover-rehearsal-database).
3. Send a trial document from 1C. Confirm `200` in the Caddy log, the source
   document in the correct WMS, and that it opens on the handheld.
4. Complete one warehouse workflow in Test. For example, receive and put
   away an item, then check the resulting cell balance.

<a name="production"></a>
## Prepare a production deployment

[Back to contents](#table-of-contents)

The repository includes a ready-to-configure Dev/Test stack and a `prod`
APK profile. Prepare the production server configuration separately:

1. Create `prod.env` with `WMS_ENVIRONMENT=prod`,
   `ASPNETCORE_ENVIRONMENT=Production`, a separate WMS database, and
   production 1C credentials. Verify the production OData URL in
   `appsettings.Production.json` for both applications in the release.
   Give `WEBAPI_PORT` and `WEBAPP_PORT` unique host ports. Apply migrations
   and start images with the tag accepted in Test.
2. Configure corporate DNS and Caddy routes. Point `wms.dobroga.ru` at
   `wms-webapp-prod:8080` and `api.wms.dobroga.ru` at `wms-webapi-prod:8080`.
   Use a dedicated production 1C account and the route restrictions tested
   in Test. Keep direct access to WebApi within the trusted network.
3. Provision TLS for the production names. The Android `prod` profile checks
   the chain against the system trust store. Publish using
   `-p:WmsMobileEnvironment=prod` and the permanent production signing key.
   [Sign an APK from the command line](https://learn.microsoft.com/dotnet/maui/android/deployment/publish-cli?view=net-maui-10.0)
4. Run the rehearsal below, verify backups, and agree on the cutover window
   and rollback procedure before switching the warehouse.

<a name="warehouse-release-rehearsal"></a>
### Warehouse release rehearsal

[Back to contents](#table-of-contents)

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

<a name="routine-update"></a>
## Update and roll back

[Back to contents](#table-of-contents)

**Update.** Publish both images under a new tag, back up the target database,
and apply the new migrations. Set `WMS_TAG` in the environment file. On the
first release with environment-specific OData URLs, deploy the new
`docker-compose.yml` with the new images, add `ASPNETCORE_ENVIRONMENT` to the
existing environment file using the value in step 2, and remove `ONEC_BASEADDRESS`.
On the Docker host, run the following, substituting the intended environment
file for `test.env`:

```powershell
Set-Location C:\Deploy\WMS
$wmsEnvFile = 'test.env'
docker compose --env-file $wmsEnvFile -f docker-compose.yml up -d
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps
```

When Mobile changes, rebuild and update its APK. Recheck the affected
workflows. Ordinary application updates use the existing Caddy configuration.

**Rollback.** Set the previous compatible `WMS_TAG` and repeat the commands
above. For a release that used `ONEC_BASEADDRESS`, also restore its application
Compose file and the matching environment setting. Verify that the previous
version supports the current schema before restarting it. Database rollback
is a separate decision. To roll back the proxy, restore the previous
`Caddyfile` and Compose file and reuse the named volumes. Use the direct 1C
HTTP address from step 5 as a separate integration fallback if needed.

<a name="connectivity-checklist"></a>
## Troubleshoot connectivity

[Back to contents](#table-of-contents)

| Symptom | What to check |
| --- | --- |
| A browser or handheld cannot open HTTPS | DNS resolution on the same network, access to `443`, and trust in this host's CA. Older APKs using the short `vm-xms-dev` name require the `dobroga.local` DNS search domain. Caddy retains `default_sni vm-xms-dev` for Urovo Android 9 clients that omit SNI for that short name. |
| Caddy returns `502` | The application container for that environment is running, resolves by its Docker name, and shares `xms-network` with Caddy. |
| A 1C notification gets `401` | Check the account and password for the correct environment. Repeat the `--user` probe from step 5. Valid credentials produce `404` from WebApi on the probe URL. |
| 1C received `200`, but the document is missing | The request was queued. Check the WebApi log and verify that WMS is reading from the intended 1C database. |
| Mobile cannot connect or sign in | Use **«Проверить подключение»** to check the environment, API hostname, DNS, and the `/me` response. The report can be copied from the device. Clearing app data resets the saved session. |

Caddy log on the Docker host:

```powershell
docker logs --tail 100 wms-caddy
```

<a name="cutover-rehearsal-database"></a>
## Cut over from a previous WMS

[Back to contents](#table-of-contents)

Use an isolated disposable database for warehouse-cutover rehearsals. The
opening import confirms topology first, then one stock snapshot per warehouse.
Operational-data cleanup preserves the confirmed topology and resets the stock
stage, allowing a new snapshot against the retained cells. Keep both XLSX
files when they differ, the snapshot time, each source SHA-256 and the saved
import protocol with the rehearsal results. Inspect the protocol on the
Administrator «Переход со старой WMS» page
before accepting the rehearsal.
Before catalog synchronization, check `OneCClient:BaseAddress` in the deployed
WebApp's active `appsettings` file against the 1C UT database corresponding to
the export. Dev uses `dobroga2025_dev2`. A production export may contain SKU
GUIDs absent from that copy. A rehearsal that reads a different 1C database
needs its own isolated environment so its catalog and other 1C operations
cannot affect shared dev/test work.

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

### Reset a disposable database

[Back to contents](#table-of-contents)

For a development database that may be discarded, the SQL scripts
`scripts/clear-wms-operational-data.sql` and
`scripts/clear-database-except-identity.sql` remove local operational data,
including store queue transitions. The full reset also removes catalogs,
including queue discrepancy reasons, and topology, including personal transit
cell assignments. Stop WebApp, WebApi, and integration workers first. Both
scripts preserve Identity, EF migration history, and the issued-LPN sequence.
Previously printed pallet labels become invalid. Review existing data and
migration compatibility separately before changing a non-disposable database.
