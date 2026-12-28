# Первое развёртывание WMS

[Карта развёртывания](staging.md) · [Обновление действующей среды](releases.md#routine-update)

Этот порядок подходит для новой среды Dev, Test или Prod. В командах выбрана
Prod. Для Dev или Test подставьте имя среды, её файл окружения, базу и адреса
из [карты развёртывания](staging.md#addresses).

## 1. Подготовьте инфраструктуру

| Где | Что проверить |
| --- | --- |
| Рабочая станция | Репозиторий, PowerShell, .NET SDK 10 и [EF CLI 10](https://learn.microsoft.com/ef/core/cli/dotnet). Для публикации образов нужны Docker и доступ на запись в реестр. |
| Docker-хост | Docker Desktop в режиме Linux-контейнеров, Compose, доступ на чтение из реестра `192.168.1.55:5000`. Caddy доступен на `443`, приложения слушают `8080` внутри Docker. |
| SQL Server | Подготовьте отдельную базу среды и учётные данные. Для Prod используйте `Wms_prod`. Проверьте, что база доступна контейнерам приложений и рабочей станции с EF CLI. Настройте [резервное копирование Prod](database.md#schedule). |
| 1С | Доступ к OData базы среды, учётная запись для чтения и предусмотренных записей, расширение для уведомлений. |
| DNS и сеть | [Имена среды](staging.md#addresses) указывают на `192.168.1.55`. Рабочие станции, складской Wi‑Fi и сервер 1С достигают Docker-хоста по порту `443`. |

Если стенд отличается от описанного, согласуйте реестр в `scripts/publish.ps1`
и `scripts/docker-compose.yml`, адрес привязки `443` в `scripts/docker-compose-caddy.yml`,
DNS и маршруты в `scripts/Caddyfile`. При изменении имён API обновите адреса профилей
и правила доверия в `Wms.Mobile`, а также сервер в узле интеграции 1С.

<a name="environment"></a>
## 2. Подготовьте файлы на Docker-хосте

Создайте `C:\Deploy\WMS`. Из каталога `scripts` репозитория перенесите в него
`docker-compose.yml`, `openssl-legacy.cnf` и шаблон `prod.env.example`
или шаблон своей среды. При первом запуске Caddy перенесите также
`docker-compose-caddy.yml` и `Caddyfile`. Для действующего Caddy примените
маршруты на [шаге подключения HTTPS](#caddy).

На Docker-хосте откройте PowerShell. Дальнейшие команды Compose используют
`$wmsEnvFile` из этого окна.

```powershell
Set-Location C:\Deploy\WMS
$wmsEnvironment = 'prod'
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

Заполните файл на Docker-хосте и храните его вне Git. Порты и имена среды
уже заданы в шаблоне.

| Параметр | Что указать |
| --- | --- |
| `WMS_TAG` | Общий тег двух образов. Опубликуйте их по [инструкции выпуска](releases.md#release-package), если нужного тега ещё нет в реестре. Для Prod возьмите тег образов, принятых в Test. |
| `DEFAULT_CONNECTION` | Строка подключения к отдельной базе WMS. |
| `ADMINISTRATOR_EMAIL`, `ADMINISTRATOR_PASSWORD`, `ADMINISTRATOR_DISPLAYNAME` | Учётная запись, которую WebApp создаёт при первом запуске. |
| `ONEC_USERNAME`, `ONEC_PASSWORD` | Учётные данные, с которыми WMS обращается к OData. |
| `WMS_ENVIRONMENT`, `ASPNETCORE_ENVIRONMENT` | Пары `dev` / `Dev`, `test` / `Test`, `prod` / `Production`. |
| `WEBAPI_PORT`, `WEBAPP_PORT` | Прямые порты API и Web из [таблицы сред](staging.md#addresses). Для Prod шаблон задаёт `127.0.0.1:8406` и `127.0.0.1:8407`. |

Перед публикацией сверьте `OneCClient:BaseAddress` в проектах WebApp и WebApi.
Файл выбирается по `ASPNETCORE_ENVIRONMENT`.

| Среда | Файл в обоих проектах | База 1С в адресе OData |
| --- | --- | --- |
| Dev | `appsettings.Dev.json` | `dobroga2025_dev2` |
| Test | `appsettings.Test.json` | `dobroga2025_w` |
| Prod | `appsettings.Production.json` | `dobroga2025` |

`openssl-legacy.cnf` подключается к обоим контейнерам для совместимости
со старой конфигурацией TLS SQL Server.

<a name="deploy-images"></a>
## 3. Получите образы и разверните приложения

На Docker-хосте проверьте Compose и скачайте оба образа с тегом из файла среды.

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'WMS Compose validation failed' }
docker compose --env-file $wmsEnvFile -f docker-compose.yml pull
if ($LASTEXITCODE -ne 0) { throw 'WMS image pull failed' }
```

<a name="database-migrations"></a>
### Примените миграции

На рабочей станции откройте корень репозитория на коммите выпуска.
Подставьте строку подключения к той же базе, что указана в файле среды
на Docker-хосте.

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection '<connection string>'
if ($LASTEXITCODE -ne 0) { throw 'WMS database migration failed' }
```

### Запустите приложения

После успешной миграции вернитесь к PowerShell на Docker-хосте и запустите оба приложения.

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml up -d
if ($LASTEXITCODE -ne 0) { throw 'WMS start failed' }
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps -a
```

Ожидается статус `Up` у `wms-webapp-<среда>` и `wms-webapi-<среда>`.
Если контейнер перезапускается или завершился, проверьте [журнал приложений](operations.md#health).

<a name="caddy"></a>
## 4. Подключите HTTPS

Если Caddy уже работает, используйте действующий контейнер. Создайте
[учётную запись для уведомлений 1С](operations.md#onec-credentials) целевой
среды и [примените маршруты выпуска](#reload-caddy). Новые имена получат
сертификаты от действующего внутреннего CA.

При первом запуске Caddy выполните следующий блок из `C:\Deploy\WMS`.

```powershell
docker compose -f docker-compose-caddy.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'Caddy Compose validation failed' }
docker compose -f docker-compose-caddy.yml run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }
docker compose -f docker-compose-caddy.yml up -d caddy
if ($LASTEXITCODE -ne 0) { throw 'Caddy start failed' }
docker compose -f docker-compose-caddy.yml ps
```

Ожидается статус `Up` у `wms-caddy`. Затем создайте
[учётную запись для уведомлений 1С](operations.md#onec-credentials) и
перезагрузите конфигурацию. При обслуживании Caddy сохраняйте том
`wms-caddy-data` с CA и том `wms-caddy-config` с учётными записями и
опубликованными APK. Пересоздание контейнера прерывает HTTPS во всех средах.

<a name="reload-caddy"></a>
### Обновление маршрутов Caddy

Сохраните копию `Caddyfile` на Docker-хосте и перенесите конфигурацию выпуска в
`C:\Deploy\WMS`. Проверьте конфигурацию внутри действующего контейнера и перезагрузите её.

```powershell
docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }
docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy reload failed' }
```

<a name="caddy-ca"></a>
### Доверие на клиентах

На новых клиентских устройствах установите корневой сертификат действующего
Caddy. На Docker-хосте экспортируйте его из контейнера.

```powershell
docker cp wms-caddy:/data/caddy/pki/authorities/local/root.crt ./wms-caddy-root.crt
```

На рабочей станции и сервере 1С импортируйте этот файл в доверенные корневые
сертификаты. Команду выполните из PowerShell с правами администратора.

```powershell
$wmsCaFile = Join-Path $env:USERPROFILE 'Downloads\wms-caddy-root.crt'
certutil -addstore -f Root $wmsCaFile
```

Для ТСД см. [установку CA на Android](mobile.md#device-trust).
С рабочей станции проверьте вход в WebApp и [ответ API по HTTPS](operations.md#health).

<a name="warehouse-setup"></a>
## 5. Проверьте среду и подготовьте её к работе

1. В WebApp создайте нужные учётные записи. Для ТСД нужен `Operator`,
   для справочников и топологии — `Manager`, для управления пользователями
   и начального импорта — `Administrator`. [Роли](../memory/current/identity.md#identity-and-access)
2. Откройте **Справочники → Склады** и нажмите **«Обновить из 1С»**.
   Назначьте тип и включите выбранный склад. Затем загрузите SKU и штрихкоды.
   Импорт SKU включает единицы измерения. [Назначение складов](../memory/current/inventory.md#warehouse-modes)
3. Проверьте [пароль уведомлений](operations.md#onec-probe) и подготовьте узел
   1С для нужной среды. В Dev и Test отправьте пробное уведомление и проверьте
   импорт. Для Prod согласуйте момент включения отправки.
4. Установите [APK нужной среды](mobile.md) на один ТСД. Проверьте по
   складскому Wi‑Fi вход, доступ к складу и сканирование. Для первого
   запуска Prod предварительно пройдите [репетицию в Test](releases.md#warehouse-release-rehearsal)
   и [пробное восстановление копии Prod](database.md#restore-drill).

Если склад работает в старой WMS, назначьте отдельное окно для
[переключения склада](warehouse-cutover.md). Там описаны загрузка ячеек и
остатков, включение рабочего обмена и допуск операций.
