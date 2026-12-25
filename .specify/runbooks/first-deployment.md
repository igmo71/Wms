# Первое развёртывание WMS

[Развёртывание WMS](staging.md) · [Сопровождение](operations.md) · [Обновление и откат](releases.md)

## 1. Подготовьте инфраструктуру

| Где | Что нужно |
| --- | --- |
| Рабочая станция | Репозиторий нужной версии, PowerShell, .NET SDK для `net10.0`, [EF CLI 10](https://learn.microsoft.com/ef/core/cli/dotnet), Docker для публикации образов. Для Mobile см. [сборку и установку](mobile.md). |
| Docker-хост | Docker Desktop в режиме Linux-контейнеров, Compose и доступ к реестру. Caddy принимает HTTPS на `443` и проксирует запросы к контейнерам по HTTP на `8080`. |
| SQL Server | Отдельная база WMS на каждую среду. Оба приложения одной среды используют её. Доступ нужен из Docker для работы и с рабочей станции для миграций. Для Prod используйте `Wms_prod` и настройте [резервное копирование](operations.md#backups). |
| 1С | OData нужной базы, учётная запись для чтения и предусмотренных записей, расширение для уведомлений. |
| DNS и сеть | [Имена среды](staging.md#addresses) указывают на Docker-хост. Рабочие станции, складской Wi‑Fi и сервер 1С имеют доступ к `443`. |

Если стенд отличается от описанного, согласуйте реестр в `scripts/publish.ps1`
и `scripts/docker-compose.yml`, адрес привязки `443` в `scripts/docker-compose-caddy.yml`,
DNS и маршруты в `scripts/Caddyfile`. При изменении имён API обновите адреса профилей
и правила доверия в `Wms.Mobile`, а также сервер в узле интеграции 1С.

<a name="environment"></a>
## 2. Создайте файл окружения

На Docker-хост скопируйте из `scripts` файл `docker-compose.yml`,
`openssl-legacy.cnf` и шаблон выбранной среды. Для нового прокси также
скопируйте `docker-compose-caddy.yml` и `Caddyfile`. Для действующего прокси
перенесите маршруты на [шаге подключения HTTPS](#caddy).

На Docker-хосте выберите среду один раз для текущего окна PowerShell.
В примере выбрана `prod`. Для Dev или Test укажите `dev` или `test`.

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

Заполните файл и сохраните его вне Git. Значения портов и имена среды уже заданы в шаблоне.

| Параметр | Что указать |
| --- | --- |
| `WMS_TAG` | Общий тег двух образов. Для Prod возьмите тег [принятого комплекта](releases.md#release-package). Для Dev или Test можно опубликовать оба образа из нужного коммита командой `.\scripts\publish.ps1` на рабочей станции. Скрипт выводит тег после публикации. |
| `DEFAULT_CONNECTION` | Строка подключения к отдельной базе WMS. |
| `ADMINISTRATOR_EMAIL`, `ADMINISTRATOR_PASSWORD`, `ADMINISTRATOR_DISPLAYNAME` | Учётная запись, которую WebApp создаёт при первом запуске. |
| `ONEC_USERNAME`, `ONEC_PASSWORD` | Учётные данные, с которыми WMS обращается к OData. |
| `WMS_ENVIRONMENT`, `ASPNETCORE_ENVIRONMENT` | Пары `dev` / `Dev`, `test` / `Test`, `prod` / `Production`. |
| `WEBAPI_PORT`, `WEBAPP_PORT` | Прямые порты API и Web из [таблицы сред](staging.md#addresses). Для Prod шаблон задаёт `127.0.0.1:8406` и `127.0.0.1:8407`. |

Оба приложения читают `OneCClient:BaseAddress` из файла `appsettings`
выбранной среды. Перед публикацией сверяйте адрес в WebApp и WebApi.
Для локального запуска используется `appsettings.Development.json`.
`openssl-legacy.cnf` обеспечивает совместимость со старой конфигурацией TLS SQL Server.

<a name="database-migrations"></a>
## 3. Примените миграции и запустите приложения

На рабочей станции выполните команду из корня репозитория на коммите выпуска.
Укажите строку подключения к той же базе, которая задана на Docker-хосте.

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection '<connection string>'
```

На Docker-хосте, в том же окне PowerShell, где выбран `$wmsEnvFile`, запустите оба приложения.

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'WMS Compose validation failed' }
docker compose --env-file $wmsEnvFile -f docker-compose.yml up -d
if ($LASTEXITCODE -ne 0) { throw 'WMS start failed' }
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps -a
```

Ожидается статус `Up` у `wms-webapp-<среда>` и `wms-webapi-<среда>`.
Если контейнер перезапускается или завершился, проверьте [журнал приложений](operations.md#health).

<a name="caddy"></a>
## 4. Подключите HTTPS

Если на Docker-хосте Caddy уже работает, используйте его для всех сред.
Создайте [учётную запись для уведомлений 1С](operations.md#onec-credentials) целевой среды
и примените маршруты выпуска по процедуре ниже. Новые имена получают
сертификаты от существующего внутреннего CA Caddy.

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

До настройки обмена Caddy может сообщать об отсутствии файлов учётных записей 1С.
Сохраняйте `wms-caddy-data` с CA и `wms-caddy-config` с учётными записями.
`docker compose down -v` удаляет тома. Пересоздание общего контейнера Caddy
даёт короткий перерыв HTTPS во всех средах.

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

Если клиент уже доверяет CA этого хоста, используйте существующую установку.
Следующая команда экспортирует открытый корневой сертификат на Docker-хосте.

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
## 5. Проверьте 1С, справочники и ТСД

1. В WebApp создайте нужные учётные записи. Для ТСД нужен `Operator`,
   для справочников и топологии — `Manager`, для управления пользователями
   и начального импорта — `Administrator`. [Роли](../memory/current/identity.md#identity-and-access)
2. Откройте **Справочники → Склады** и нажмите **«Обновить из 1С»**.
   Назначьте тип и включите выбранный склад. Затем загрузите SKU и штрихкоды.
   Импорт SKU включает единицы измерения. [Назначение складов](../memory/current/inventory.md#warehouse-modes)
3. Проверьте [учётную запись входящих уведомлений](operations.md#onec-probe).
   Подготовьте узел 1С для нужной среды. Для Prod включите отправку в согласованный
   момент [перехода склада](warehouse-cutover.md#production-cutover).
4. Установите [APK нужной среды](mobile.md) и проверьте вход, доступ к выбранному
   складу и сканирование товара по складскому Wi‑Fi. В Test выполните один
   складской сценарий от начала до конца. Для первого запуска Prod используйте
   [полную репетицию](releases.md#warehouse-release-rehearsal).
