# Развёртывание WMS в средах dev и test

[English](staging.md) · Русский

Инструкция описывает развёртывание независимых сред `dev` и `test` на
`vm-xms-dev`. У каждой среды свои база данных, порты и контейнеры приложений.
Обе используют общий Caddy с постоянным внутренним центром сертификации (CA).
WebApp и автономные сборки Mobile подключаются по HTTPS через Caddy. 1С
каждой среды можно перевести на её адрес HTTPS после
[проверки уведомлений](#test-1c-over-https).

## Схема развёртывания

| Среда | Сервис | HTTP | HTTPS |
| --- | --- | --- | --- |
| dev | WebApi | `8206` | `8216` |
| dev | WebApp | `8207` | `8217` |
| test | WebApi | `8306` | `8316` |
| test | WebApp | `8307` | `8317` |

Mobile Dev и Test используют свои полные DNS-имена API на порту `443`.
На складском Wi-Fi эти имена должны разрешаться через корпоративный DNS.
Прежние APK подключаются к `https://vm-xms-dev:8316/`. Для разрешения короткого
имени этим устройствам нужен поисковый домен `dobroga.local`.

<a name="https-pilot-for-test"></a>
## HTTPS через Caddy

В одном `Caddyfile` заданы действующие адреса с отдельными портами и новые
HTTPS-адреса для обеих сред. WebApp доступны на
`https://dev.wms.dobroga.ru` и `https://test.wms.dobroga.ru`. API на
`https://api.dev.wms.dobroga.ru` и `https://api.test.wms.dobroga.ru`
обслуживают Mobile V1 и проверяют уведомления 1С по отдельным учётным
записям. Caddy использует внутренний CA из тома `wms-caddy-data`.

На Windows-хосте Docker сохраните копию действующих файлов прокси для
отката. Скопируйте новые `Caddyfile` и `docker-compose-caddy.yml` в
`C:\Deploy\WMS`. Убедитесь, что контейнеры Dev и Test используют нужные базы
данных и экземпляры 1С. Из каталога развёртывания запустите существующие
контейнеры, если они остановлены, и проверьте конфигурацию Caddy.

```powershell
docker compose --env-file dev.env -f docker-compose.yml start
docker compose --env-file test.env -f docker-compose.yml start
docker compose -f docker-compose-caddy.yml config --quiet
docker compose -f docker-compose-caddy.yml run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
```

Когда Caddy выведет `Valid configuration`, примените конфигурацию прокси
на Docker-хосте.

```powershell
docker compose -f docker-compose-caddy.yml up -d caddy
```

Compose публикует TCP-порт `443` на `192.168.1.55` вместе с действующими
портами HTTPS. При первом переходе с раздельной конфигурации Compose
пересоздаст Caddy, поэтому будет короткий перерыв. Тома CA и учётной записи
используются повторно.

На рабочей станции, которая доверяет корневому сертификату Caddy, войдите на
`https://test.wms.dobroga.ru`. Запрос к API без учётных данных должен вернуть
`HTTP 401`.

```powershell
$testMeUrl = 'https://api.test.wms.dobroga.ru/api/mobile/v1/me'
curl.exe -sS -o NUL -w 'HTTP %{http_code}\n' $testMeUrl
```

Если Windows `curl.exe` сообщает об ошибке Schannel
`CRYPT_E_NO_REVOCATION_CHECK`, повторите запрос с параметром ниже. Он позволяет
продолжить при недоступности сведений об отзыве и сохраняет проверку доверия к
сертификату и имени хоста.

```powershell
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' $testMeUrl
```

Для проверки на ТСД [установите Release APK](#5-mobile).

Для отката прокси восстановите файлы предыдущего развёртывания и выполните
команду Compose, которой запускали ту версию. Сохраните именованные тома.

<a name="dev-mobile-api-over-https"></a>
### WebApp и Mobile API среды Dev по HTTPS

После [развёртывания прокси](#https-pilot-for-test) обновляйте маршруты,
копируя `Caddyfile` в `C:\Deploy\WMS`. Убедитесь, что `wms-webapi-dev` запущен.
Перед перезагрузкой прокси проверьте конфигурацию, подключённую к контейнеру.

```powershell
docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }
docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
```

Войдите на `https://dev.wms.dobroga.ru`. Убедитесь, что
`https://api.dev.wms.dobroga.ru/api/mobile/v1/me` и соответствующий адрес Test
возвращают `401` при запросе без токена.

<a name="test-1c-over-https"></a>
### 1С по HTTPS в средах Dev и Test

После [развёртывания прокси](#https-pilot-for-test) настройте учётную запись
на Windows-хосте Docker. У каждой среды своя учётная запись в Caddy.

| Среда | Узел интеграции | Сервер HTTPS | Логин | Порт HTTP для отката |
| --- | --- | --- | --- | --- |
| Dev | `wms-dev` | `api.dev.wms.dobroga.ru` | `wms-dev-onec` | `8206` |
| Test | `wms-test` | `api.test.wms.dobroga.ru` | `wms-test-onec` | `8306` |

#### 1. Выберите среду

Выполняйте команды на Windows-хосте Docker в одном сеансе PowerShell.
Один раз выберите `dev` или `test`. Из этого значения команды получат
логин, каталог учётной записи в Caddy и адрес API.

```powershell
$wmsOneCEnvironment = ([string](Read-Host 'Environment (dev or test)')).Trim().ToLowerInvariant()
if ($wmsOneCEnvironment -notin @('dev', 'test')) { throw 'Choose dev or test' }

$wmsOneCUser = "wms-$wmsOneCEnvironment-onec"
$wmsOneCAccountDirectory = "/config/$wmsOneCUser"
$wmsOneCApi = "https://api.$wmsOneCEnvironment.wms.dobroga.ru"
```

#### 2. Получите bcrypt-хеш пароля

Выберите новый пароль для узла интеграции выбранной среды. Если меняете
действующий пароль, сохраните прежний до завершения проверки. Выполните
эту команду отдельно и введите новый пароль в приглашение Caddy. Символы
ввода скрыты. Если Caddy попросит подтверждение, введите тот же пароль
повторно.

```powershell
docker exec -it wms-caddy caddy hash-password --algorithm bcrypt
```

Команда вычисляет и печатает bcrypt-хеш, который начинается с `$2a$`.
Скопируйте хеш и выполните следующую команду отдельно. Вставьте хеш в
приглашение **Paste the bcrypt hash from Caddy**.

```powershell
$wmsOneCHash = Read-Host 'Paste the bcrypt hash from Caddy'
```

#### 3. Сохраните хеш и перезагрузите Caddy

Сохраните хеш для логина выбранной среды в томе `wms-caddy-config`.
Команды запишут файл учётной записи, проверят конфигурацию и
перезагрузят Caddy.

```powershell
if ($wmsOneCHash -notmatch '^\$2[aby]\$\d{2}\$[./A-Za-z0-9]{53}$') { throw 'Expected a bcrypt hash' }

"$wmsOneCUser $wmsOneCHash" | docker exec -i wms-caddy sh -c "umask 077; mkdir -p $wmsOneCAccountDirectory && cat > $wmsOneCAccountDirectory/account.tmp && mv $wmsOneCAccountDirectory/account.tmp $wmsOneCAccountDirectory/account.caddy"
if ($LASTEXITCODE -ne 0) { throw 'Could not save the Caddy account' }

docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }

docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy reload failed' }
```

Проверьте аутентификацию запросами по HTTPS к пробному ресурсу. Первый запрос должен
вернуть `401`. Для второго `curl.exe` попросит исходный пароль из шага 2.
С верным паролем ожидаем `404` от WebApi: ресурса `auth-check` там нет,
поэтому проба не отправляет уведомление о документе.

```powershell
$wmsOneCProbe = "$wmsOneCApi/api/1c/auth-check/notify"
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' -X POST $wmsOneCProbe
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' --user $wmsOneCUser -X POST $wmsOneCProbe
```

#### 4. Настройте узел 1С и проверьте отправку

Откройте узел интеграции из строки выбранной среды. Укажите сервер HTTPS
и логин из той же строки, задайте порт `443` и включите HTTPS. В поле
**Пароль** введите исходный пароль из шага 2 и нажмите **«Записать и закрыть»**.
Отправьте пробное уведомление. Проверьте в журнале Caddy ответ `200 OK`
на `POST` и убедитесь, что документ обновился в WMS выбранной среды.

```powershell
docker logs --since 5m wms-caddy 2>&1 | Select-String '/api/1c/'
```

Если первый переход на HTTPS не прошёл, верните в выбранном узле сервер
`vm-xms-dev` и HTTP-порт из таблицы, выключите HTTPS и очистите поля
логина и пароля. Если проверка не прошла после смены пароля, повторите
шаги 2 и 3 с прежним паролем и верните его в поле **Пароль** того же узла.

## Первое развёртывание

Команды `dotnet`, `adb` и скрипт `publish.ps1` выполняйте из корня репозитория
на рабочей станции разработчика. Для присвоения тегов и отправки образов
скрипту публикации также нужен Docker на этой станции. Команды Compose,
экспорт сертификата Caddy и настройку файлов окружения выполняйте из
каталога `scripts/` на Docker-хосте.

### 1. Окружение и сеть

На Docker-хосте создайте из образцов файлы окружения в каталоге `scripts/`.

```sh
cp dev.env.example dev.env
cp test.env.example test.env
```

Укажите опубликованный тег `WMS_TAG`, отдельную строку подключения к базе
каждой среды, учётные данные администратора и учётные данные 1С. Файлы
`dev.env` и `test.env` содержат секреты. Храните их вне Git. Compose явно
передаёт их значения в настройки ASP.NET.

Оба проекта Compose используют внешнюю сеть.

```powershell
docker network inspect xms-network
docker network create xms-network
```

Выполняйте `docker network create`, только если `docker network inspect`
сообщит, что сети нет.

`docker-compose.yml` подключает `openssl-legacy.cnf`, потому что используемый
SQL Server требует прежних настроек TLS. Держите файл рядом с конфигурацией
Compose до обновления SQL Server. Если убрать его раньше, приложения могут
потерять подключение к базе.

### 2. Базы данных

Начальные миграции называются `CreateIdentitySchema` и
`CreateInitialWmsSchema`. Команда обновления применяет их и все последующие
миграции. Для пустых баз dev и test выполните её отдельно.

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection "<dev connection string>"
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection "<test connection string>"
```

После первого развёртывания добавляйте новые миграции поверх уже применённых
и запускайте обновление базы обычным способом.

Для одноразовой базы разработки используйте
`scripts/clear-wms-operational-data.sql` или
`scripts/clear-database-except-identity.sql`. Оба скрипта удаляют операционные
данные. Второй дополнительно удаляет справочники и топологию. Сначала
остановите WebApp, WebApi и обработчики интеграции. Оба скрипта сохраняют
данные Identity, историю миграций EF и последовательность выданных LPN.
Ранее напечатанные этикетки палет становятся недействительными. Перед
изменением базы, которую требуется сохранить, отдельно проверьте её данные
и совместимость с миграциями.

### База для репетиции перехода

Используйте изолированную одноразовую базу для репетиции перехода склада на
новую WMS. При начальной загрузке сначала подтвердите топологию, затем один
снимок остатков на каждый склад. Очистка операционных данных сохраняет
подтверждённую топологию и сбрасывает этап загрузки остатков. После неё
можно загрузить новый снимок с теми же ячейками. Вместе с результатами
репетиции сохраните оба XLSX-файла, если они различаются, время снимка,
SHA-256 каждого исходного файла и протокол импорта. Перед приёмкой
репетиции проверьте протокол на странице администратора **«Переход со
старой WMS»**.

Перед синхронизацией справочников сверьте фактический `ONEC_BASEADDRESS` этого
WebApp с базой 1С УТ, из которой получена выгрузка. Настройки разработки в
репозитории используют `dobroga2025_dev2`. В выгрузке из рабочей базы могут
быть GUID товаров, которых нет в этой копии. Для репетиции на другой базе 1С
используйте отдельную изолированную среду, чтобы загрузка справочников и
другие операции 1С не затронули общие dev и test.

Перед следующей репетицией остановите WebApp, WebApi и обработчики интеграции
этой среды. Чтобы сохранить топологию и справочники, запустите
`scripts/clear-wms-operational-data.sql` на нужной одноразовой базе. Он удалит
операционные задания, остатки, движения, аудит загрузки остатков и записи об
исполнении команд. Состояние начального импорта вернётся к этапу, на котором
подтверждена только топология. Локальные признаки товаров сохранятся, в том
числе учёт сроков годности, включённый предшествующим импортом. Проверьте эти
признаки, если данные новой выгрузки отличаются. Чтобы заново загрузить
топологию, восстановите чистую одноразовую базу или запустите
`scripts/clear-database-except-identity.sql`. Перед загрузкой остатков
повторно синхронизируйте товары и единицы измерения из 1С.

Скрипт полной очистки удаляет в том числе записи начального импорта, аудит,
движения, остатки, топологию и справочники. Данные Identity и история
миграций сохраняются. Перед следующим импортом заново создайте склад и
настройте доступ к нему. При очистке только операционных данных сохраняются
запись об импорте топологии, связанный аудит и записи об исполнении команд,
а также история изменений справочников. Очистка убирает прежнюю сводку по
остаткам, чтобы сохранённый протокол описывал текущий этап. Базу очищают на
уровне окружения.

При окончательном переходе завершите открытые операции в старой WMS или
разберите их отдельно. Остановите операции склада в старой WMS и выгрузите
полную книгу. В новой WMS сначала просмотрите и подтвердите топологию, затем
синхронизируйте товары и единицы измерения. Просмотрите и подтвердите
остатки из той же или более поздней книги с зафиксированным московским
временем снимка. Сверьте сохранённый протокол и остатки и возобновите работу
склада только в новой WMS. Незавершённые ордера, LPN и перемещения остаются
в старой системе. Проверки импорта и сохранённый протокол описаны в
[правилах загрузки начальных остатков](../memory/current/inventory.md#opening-stock-cutover).

### 3. Публикация и запуск приложений

Опубликуйте оба образа контейнеров с одним тегом. Если не передать `-Tag`,
скрипт сформирует тег из даты и времени. Для каждого образа скрипт создаёт
новый временный каталог публикации, чтобы файлы зависимостей прошлых сборок
не попали в новый образ.

```powershell
.\scripts\publish.ps1
```

Укажите выведенный тег в файле нужной среды. Затем выполните команды на
Docker-хосте.

```powershell
docker compose --env-file dev.env -f docker-compose.yml up -d --force-recreate
docker compose --env-file test.env -f docker-compose.yml up -d --force-recreate
docker compose --env-file dev.env -f docker-compose.yml ps
docker compose --env-file test.env -f docker-compose.yml ps
```

Ожидаемые контейнеры — `wms-webapi-dev`, `wms-webapp-dev`, `wms-webapi-test`
и `wms-webapp-test`.

### 4. Caddy и доверие к сертификатам

[Разверните Caddy](#https-pilot-for-test) и проверьте журнал запуска.

```powershell
docker compose -f docker-compose-caddy.yml logs caddy
```

Сохраняйте том `wms-caddy-data` при остановке контейнеров. Команда
`docker compose down -v` удаляет том, после чего Caddy создаст новый CA и
ранее настроенные клиенты потеряют доверие к серверу. Ответ `502` обычно
указывает, что контейнер приложения отсутствует или не подключён к
`xms-network`.

После первого развёртывания или запланированной замены CA экспортируйте
на Docker-хосте открытый корневой сертификат.

```sh
docker cp wms-caddy:/data/caddy/pki/authorities/local/root.crt ./wms-caddy-root.crt
```

Скопируйте открытый сертификат на рабочую станцию разработчика в
`scripts/wms-caddy-root.crt`. Закрытый ключ CA остаётся на сервере. Установите
корневой сертификат из терминала с правами администратора.

```powershell
certutil -addstore -f Root .\scripts\wms-caddy-root.crt
```

На Android скопируйте файл и установите его как **сертификат CA**.

```powershell
adb devices
adb push .\scripts\wms-caddy-root.crt /sdcard/Download/wms-caddy-root.crt
```

Mobile доверяет корневым сертификатам, установленным пользователем Android,
для точных имён API сред Dev и Test. Для Prod используется системное
хранилище доверенных сертификатов Android. Сохраняйте
`default_sni vm-xms-dev` в Caddy для старых APK на ТСД Urovo с Android 9,
которые при подключении по короткому имени не отправляют SNI.

<a name="5-mobile"></a>
### 5. Мобильное приложение

Выберите профиль сборки через `WmsMobileEnvironment`. По умолчанию Debug
собирается с профилем `local`, а Release — с профилем `test`.

| Профиль | Название под иконкой | Пакет Android | Адрес API |
| --- | --- | --- | --- |
| `local` | WMS Local | `ru.igmo.wms.mobile.local` | `https://localhost:7249/` |
| `dev` | WMS Dev | `ru.igmo.wms.mobile.dev` | `https://api.dev.wms.dobroga.ru/` |
| `test` | WMS Test | `ru.igmo.wms.mobile.test` | `https://api.test.wms.dobroga.ru/` |
| `prod` | WMS | `ru.igmo.wms.mobile` | `https://api.wms.dobroga.ru/` |

Эта конфигурация Compose обслуживает Dev и Test. Перед распространением
Prod APK подготовьте рабочий API, цепочку TLS с доверенным системным
корневым сертификатом и подпись релиза.

Из корня worktree опубликуйте APK для Dev и Test под ARM64 в отдельные
каталоги артефактов.

```powershell
dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 -p:WmsMobileEnvironment=dev -p:AndroidPackageFormats=apk --artifacts-path .\artifacts\mobile-dev
dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 -p:WmsMobileEnvironment=test -p:AndroidPackageFormats=apk --artifacts-path .\artifacts\mobile-test
```

После успешной публикации установите подписанные APK нужных профилей.

```powershell
adb install -r .\artifacts\mobile-dev\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.dev-Signed.apk
adb install -r .\artifacts\mobile-test\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.test-Signed.apk
```

У каждого пакета свои локальные данные и сессия входа. При первой установке
нового Test APK войдите заново. После проверки удалите старый пилотный APK
с пакетом `ru.igmo.wms.mobile` с ТСД, на которые будет установлен Prod. При
удалении локальные данные старого приложения будут очищены. Команда
`adb install -r` сохраняет данные при обновлении пакета с тем же
идентификатором и ключом подписи.

## Проверка

1. Откройте `https://test.wms.dobroga.ru` и убедитесь, что браузер принимает
   сертификат.
2. Отключите USB и подключите ТСД к складскому Wi-Fi. Откройте каждый
   установленный APK и проверьте метку среды на экране входа и на рабочей
   странице. В отчёте **«Проверить подключение»** сверьте среду и имя API.
   Проверочный запрос без токена должен вернуть `401`.
3. Войдите в каждое приложение отдельно, отсканируйте известный товар
   в диагностике сканера и откройте рабочую очередь или документ из
   соответствующей базы Dev или Test.

## Репетиция выпуска для склада

Перед выпуском для склада проведите репетицию. Зафиксируйте тег образов,
версию миграций базы, сборку Mobile, склад, участников и результаты.

1. Восстановите резервную копию в отдельную тестовую базу, примените миграции
   релиза и убедитесь, что выбранная версия приложения работает с этой схемой.
2. Проверьте доступные сценарии в Web и Mobile на типовых остатках с
   разными сроками годности. Включите приёмку, размещение, отбор с подпиткой,
   закрытие с отгрузкой и инвентаризацию. Если в выпуск входят перемещения
   внутри склада, проверьте поддерживаемые сценарии работы с остатками.
   Сверьте права `Operator`, `Manager` и `Administrator` для проверяемых
   операций.
3. Прервите выполнение складской команды и повторите её после повторного
   открытия операции. Убедитесь, что команда изменила складские данные
   один раз. Сверьте историю движений, остатки и запись об исполнении
   команды. Смоделируйте ошибки PATCH и POST в тестовой 1С. Убедитесь, что
   складской факт сохранился и повторное закрытие отправляет только
   неподтверждённые документы.
4. Проверьте фактический доступ к маршрутам входящих уведомлений 1С и
   настройки журналирования среды. Маршруты без аутентификации оставляйте
   внутри доверенной сети. Сверьте совместимость SQL и TLS и актуальную
   информацию об уязвимостях зависимостей по [задаче 41](https://github.com/igmo71/Wms/issues/41).
5. Сохраните результаты репетиции и добавьте ссылки на задачи по
   нерешённым проблемам.

## Плановое обновление

1. Опубликуйте образы с одним тегом и зафиксируйте его.
2. Укажите тег в `WMS_TAG` файла нужной среды.
3. Примените новые миграции к базе этой среды.
4. Пересоздайте её контейнеры WebApi и WebApp.
5. Пересоберите и установите Mobile, если в нём были изменения.
6. Проверьте основные операции в изменённых сценариях.

Для планового обновления приложений достаточно существующей конфигурации
Caddy и его CA.

## Диагностика подключения

Если Mobile не подключается к WMS, проверяйте по порядку.

1. На стартовой странице Mobile нажмите **«Проверить подключение»**. Отчёт
   можно сфотографировать или скопировать в буфер обмена ТСД. В нём видны
   последняя сетевая ошибка входа или восстановления сессии, активный
   интерфейс, IP-адреса, DNS-серверы и поисковый домен, результат разрешения
   имени API и ответ на пробный HTTPS-запрос к `/me` без учётных данных.
   Ответ `401` означает, что запрос без токена дошёл до WebApi.
2. В браузере ТСД откройте адрес Mobile API с путём `/me`. Браузер должен
   принять сертификат, а API — вернуть `401`.
3. Убедитесь, что корневой сертификат есть в списке CA, установленных
   пользователем Android.
4. Проверьте, что WebApi нужной среды и `wms-caddy` запущены и подключены к
   `xms-network`.
5. Проверьте в журнале Caddy ошибки TLS или проксирования, затем найдите
   запрос в журнале WebApi нужной среды.
6. Сверьте, что установлен ARM64 APK нужного профиля Dev или Test.
7. Для старых APK, которые используют `vm-xms-dev`, проверьте
   `default_sni` в Caddy, если в журнале TLS указано пустое поле `ServerName`.

Для диагностики сети достаточно отчёта, браузера и журналов. Очистка данных
приложения сбрасывает сохранённую сессию.

## Откат

Укажите в `WMS_TAG` ранее опубликованный совместимый тег и пересоздайте
контейнеры приложений нужной среды. Решение об откате базы принимайте
отдельно. Проверьте, что выбранная версия приложения поддерживает текущую
схему базы.

Остановка Caddy сохраняет прямой HTTP-доступ для 1С и тома CA.

```powershell
docker compose -f docker-compose-caddy.yml down
```
