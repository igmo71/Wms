<a name="deploy-wms"></a>
# Развёртывание WMS

Начните с Test. По шагам ниже вы запустите WMS в Docker, войдёте в WebApp по
HTTPS, подключите 1С и проверите Android-приложение на терминале сбора данных
(ТСД). Dev разворачивается теми же командами со своей базой, файлами окружения
и учётными записями. Для рабочего склада после проверки Test выполните
[подготовку Prod](#production).

<a name="table-of-contents"></a>
## Оглавление

- [Как устроено развёртывание](#как-устроено-развёртывание)
- [1. Подготовьте инфраструктуру](#1-подготовьте-инфраструктуру)
- [2. Подготовьте окружение и базу](#2-подготовьте-окружение-и-базу)
- [3. Опубликуйте образы и запустите WMS](#3-опубликуйте-образы-и-запустите-wms)
- [4. Подключите HTTPS через Caddy](#4-подключите-https-через-caddy)
- [5. Настройте обмен с 1С](#5-настройте-обмен-с-1с)
  - [1. Выберите среду](#1-выберите-среду)
  - [2. Получите bcrypt-хеш пароля](#2-получите-bcrypt-хеш-пароля)
  - [3. Сохраните хеш и перезагрузите Caddy](#3-сохраните-хеш-и-перезагрузите-caddy)
  - [4. Настройте узел 1С и проверьте отправку](#4-настройте-узел-1с-и-проверьте-отправку)
- [6. Установите Mobile на ТСД](#6-установите-mobile-на-тсд)
- [7. Подготовьте склад и проверьте работу](#7-подготовьте-склад-и-проверьте-работу)
- [Подготовка к рабочему развёртыванию](#подготовка-к-рабочему-развёртыванию)
  - [Репетиция выпуска для склада](#репетиция-выпуска-для-склада)
- [Плановое обновление и откат](#плановое-обновление-и-откат)
- [Диагностика](#диагностика)
- [Переход со старой WMS](#переход-со-старой-wms)
  - [Очистка одноразовой базы](#очистка-одноразовой-базы)

<a name="topology"></a>
## Как устроено развёртывание

[К оглавлению](#оглавление)

Caddy принимает HTTPS на порту `443` и выбирает сервис по имени хоста.
Браузер работает с **WebApp**, а ТСД и входящие уведомления 1С идут в
**WebApi**. Внутри Docker Caddy обращается к контейнерам по HTTP на
`8080`. WebApp и WebApi одной среды работают с одной базой WMS в SQL Server.
За справочниками и исходными документами WMS обращается к штатному REST-интерфейсу
1С по OData. Небольшое расширение 1С отправляет уведомления об изменениях.
[Правила обмена](../memory/current/integration.md) определяют контракт и обработку.

| Среда | Файл окружения | WebApp | WebApi | Прямые HTTP-порты API / Web |
| --- | --- | --- | --- | --- |
| Dev | `dev.env` | `https://dev.wms.dobroga.ru` | `https://api.dev.wms.dobroga.ru` | `8206` / `8207` |
| Test | `test.env` | `https://test.wms.dobroga.ru` | `https://api.test.wms.dobroga.ru` | `8306` / `8307` |

Адреса в примерах относятся к действующему стенду: Docker-хост
`vm-xms-dev` (`192.168.1.55`), каталог на нём `C:\Deploy\WMS`, реестр
образов `192.168.1.55:5000`. Прямые HTTP-порты нужны существующим клиентам
и для отката интеграции. Сохранены также старые HTTPS-адреса
`vm-xms-dev:8216/8217` для Dev и `vm-xms-dev:8316/8317` для Test в порядке
API / Web. Для нового подключения используйте доменные адреса на `443`.

<a name="1-prepare-the-infrastructure"></a>
## 1. Подготовьте инфраструктуру

[К оглавлению](#оглавление)

| Где | Что нужно |
| --- | --- |
| Рабочая станция разработчика | Копия репозитория нужной версии, PowerShell, .NET SDK для `net10.0`, [CLI EF Core 10](https://learn.microsoft.com/ef/core/cli/dotnet) и Docker для публикации образов. Для сборки Mobile нужен workload MAUI Android, для установки на ТСД нужен ADB из Android SDK Platform-Tools. |
| Docker-хост | Docker Desktop в режиме Linux-контейнеров, Docker Compose и доступ к реестру с образами. Порт `443` выделен Caddy. |
| SQL Server | Отдельная база WMS и строка подключения для каждой среды. Сервер доступен с рабочей станции для миграций и из контейнеров для работы. |
| 1С | Доступная публикация OData, учётная запись для WMS и расширение 1С, которое отправляет уведомления по событиям. Подготовьте целевую базу 1С для каждой среды. |
| Корпоративный DNS и сеть | DNS-имена из таблицы указывают на Docker-хост. Браузеры, ТСД на складском Wi‑Fi и сервер 1С могут обращаться к `443`. |

Подготовьте реестр, в который рабочая станция может отправлять образы и из
которого Docker-хост может их получать. Для собственного стенда до запуска
согласуйте три настройки:

- **Реестр.** Укажите его через `-Registry` у `scripts/publish.ps1` и тот же
  адрес в обоих `image:` в `scripts/docker-compose.yml`.
- **Хост и DNS.** Укажите LAN-адрес Docker-хоста в пробросе `443` в
  `scripts/docker-compose-caddy.yml`. Если меняете имена хостов, согласуйте
  корпоративный DNS, `scripts/Caddyfile`, адреса APK в
  `Wms.Mobile/Wms.Mobile.csproj` и имена в Android
  `network_security_config.xml`. Узел 1С должен использовать новое имя API.
- **Внешние зависимости.** Подставьте свою базу SQL Server и свою публикацию
  OData. Конфигурация Compose запускает приложения и Caddy. SQL Server,
  1С и реестр подготавливаются отдельно.

<a name="first-deployment"></a>
<a name="1-environment-and-network"></a>
<a name="2-databases"></a>
<a name="2-configure-the-environment-and-database"></a>
## 2. Подготовьте окружение и базу

[К оглавлению](#оглавление)

Скопируйте из каталога `scripts` в каталог развёртывания на Docker-хосте:

- `docker-compose.yml`
- `docker-compose-caddy.yml`
- `Caddyfile`
- `openssl-legacy.cnf`
- `dev.env.example`
- `test.env.example`

**На Docker-хосте** выберите среду и создайте файл окружения. Далее команды
показывают первый запуск Test. Для Dev задайте `$wmsEnvironment = 'dev'`
и повторите шаги с его базой и файлами. Выбирайте среду заново, если открыли
новое окно PowerShell.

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

Заполните выбранный файл. Примеры задают имена среды и прямые HTTP-порты.
Храните заполненные `dev.env` и `test.env` вне Git.

| Параметр | Значение |
| --- | --- |
| `DEFAULT_CONNECTION` | Строка подключения к базе WMS выбранной среды. Оба приложения используют её. |
| `ADMINISTRATOR_EMAIL`, `ADMINISTRATOR_PASSWORD`, `ADMINISTRATOR_DISPLAYNAME` | Учётная запись администратора, которую WebApp создаёт при первом запуске. |
| `ONEC_USERNAME`, `ONEC_PASSWORD` | Учётная запись, с которой WMS обращается к 1С. |
| `WMS_ENVIRONMENT` | Суффикс проекта и контейнеров Compose. Допустимые значения `dev`, `test` и `prod`. |
| `ASPNETCORE_ENVIRONMENT` | Обязательное значение для обоих контейнеров. Укажите `Dev` в `dev.env`, `Test` в `test.env` или `Production` в `prod.env`. Учитывайте регистр. |
| `WMS_TAG` | Тег двух образов WMS. Заполните его после публикации в шаге 3. |

Оба образа содержат `appsettings.Dev.json`, `appsettings.Test.json` и
`appsettings.Production.json`. Значение `ASPNETCORE_ENVIRONMENT` выбирает
файл, из которого приложения читают `OneCClient:BaseAddress`. Чтобы поменять
адрес OData среды, обновите соответствующий файл в `Wms.WebApp` и `Wms.WebApi`
перед публикацией образов. Профили локального запуска используют
`appsettings.Development.json`.

Файл `openssl-legacy.cnf` нужен для используемого стендом SQL Server со
старыми настройками TLS. Держите его рядом с Compose, пока этому серверу
требуется совместимость.

**На рабочей станции**, из корня репозитория, примените миграции к выбранной
базе. Вместо `<connection string>` укажите строку этой же базы, доступную с
рабочей станции. При первой установке команда применит
`CreateIdentitySchema`, `CreateInitialWmsSchema` и последующие миграции:

```powershell
dotnet ef database update --project Wms.Infrastructure/Wms.Infrastructure.csproj --startup-project Wms.WebApp/Wms.WebApp.csproj --connection "<connection string>"
```

<a name="3-publish-and-start-applications"></a>
<a name="3-publish-images-and-start-wms"></a>
## 3. Опубликуйте образы и запустите WMS

[К оглавлению](#оглавление)

**На рабочей станции**, из корня репозитория, опубликуйте образы WebApi и WebApp:

```powershell
.\scripts\publish.ps1
```

Скрипт публикует оба образа Linux x64 с общим тегом, по умолчанию из даты и
времени. Для явного имени тега используйте `-Tag`. Перенесите выведенное
значение `WMS_TAG` в файл нужной среды **на Docker-хосте**.

**На Docker-хосте**, из того же каталога и сеанса PowerShell, где выбран
`$wmsEnvFile`, запустите приложения:

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'WMS Compose validation failed' }

docker compose --env-file $wmsEnvFile -f docker-compose.yml up -d
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps
```

В выводе `ps` у обоих сервисов должен быть статус `Up`. Для Test ожидаются
`wms-webapp-test` и `wms-webapi-test`, для Dev — `wms-webapp-dev` и
`wms-webapi-dev`. Если контейнер завершился или перезапускается, проверьте
журнал выбранной среды:

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml logs --tail 60 wms-webapp wms-webapi
```

Типичные причины на этом этапе — несоответствие тега, строки подключения
или схемы базы. Вход через браузер проверяется после запуска Caddy.

<a name="https-pilot-for-test"></a>
<a name="https-through-caddy"></a>
<a name="dev-mobile-api-over-https"></a>
<a name="4-caddy-and-client-trust"></a>
<a name="4-set-up-https-through-caddy"></a>
## 4. Подключите HTTPS через Caddy

[К оглавлению](#оглавление)

**На Docker-хосте** из каталога развёртывания проверьте и запустите прокси.
Это общий контейнер для Dev и Test. Если одна из сред пока не запущена,
проверяйте адреса той, которую разворачиваете.

```powershell
docker compose -f docker-compose-caddy.yml config --quiet
if ($LASTEXITCODE -ne 0) { throw 'Caddy Compose validation failed' }

docker compose -f docker-compose-caddy.yml run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }

docker compose -f docker-compose-caddy.yml up -d caddy
docker compose -f docker-compose-caddy.yml ps
```

При первой проверке Caddy может сообщить, что пока нет файлов учётных
записей 1С. Их создают на шаге 5. Caddy хранит свой CA в `wms-caddy-data`,
а учётные записи 1С — в `wms-caddy-config`. Сохраняйте оба тома при
обновлении и остановке. Команда `docker compose down -v` удаляет тома
Compose. При переходе со старых файлов прокси Compose может пересоздать
контейнер, что даст короткий перерыв в HTTPS.

Экспортируйте открытый корневой сертификат **на Docker-хосте**:

```powershell
docker cp wms-caddy:/data/caddy/pki/authorities/local/root.crt ./wms-caddy-root.crt
```

Скопируйте полученный файл на рабочую станцию, например в «Загрузки».
Установите сертификат из PowerShell с правами администратора. Закрытый
ключ CA хранится на сервере.

```powershell
$wmsCaFile = Join-Path $env:USERPROFILE 'Downloads\wms-caddy-root.crt'
certutil -addstore -f Root $wmsCaFile
```

С рабочей станции откройте WebApp выбранной среды и войдите под первым
администратором из файла окружения. Проверьте адрес WebApi запросом без токена.
В примере указан Test. Для Dev используйте его имя API из таблицы.

```powershell
$wmsMobileMe = 'https://api.test.wms.dobroga.ru/api/mobile/v1/me'
curl.exe -sS -o NUL -w 'HTTP %{http_code}\n' $wmsMobileMe
```

Ожидаемый результат — `HTTP 401`. Если Windows `curl.exe` сообщает
`CRYPT_E_NO_REVOCATION_CHECK`, повторите пробу с параметром ниже. Он
сохраняет проверку имени и доверия к сертификату при недоступности
сведений об отзыве.

```powershell
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' $wmsMobileMe
```

При дальнейшем изменении только маршрутов скопируйте новый `Caddyfile`
в каталог развёртывания, затем проверьте загруженный файл и перезагрузите
конфигурацию через контейнер:

```powershell
docker exec wms-caddy caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile
if ($LASTEXITCODE -ne 0) { throw 'Caddy validation failed' }

docker exec wms-caddy caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile
```

<a name="test-1c-over-https"></a>
<a name="5-configure-1c-exchange"></a>
## 5. Настройте обмен с 1С

[К оглавлению](#оглавление)

Для исходящих вызовов WMS использует OData и параметры ONEC_* из файла
окружения. Входящие события отправляет расширение 1С. Оно использует
отдельный логин и пароль, которые Caddy проверяет на маршрутах уведомлений.
Сервер 1С должен доверять корневому сертификату из шага 4 и разрешать имя
WebApi своей среды. Перед настройкой проверьте, что открыта нужная база 1С.

После [развёртывания прокси](#https-pilot-for-test) настройте учётную запись
на Windows-хосте Docker. У каждой среды своя учётная запись в Caddy.

| Среда | Узел интеграции | Сервер HTTPS | Логин | Порт HTTP для отката |
| --- | --- | --- | --- | --- |
| Dev | `wms-dev` | `api.dev.wms.dobroga.ru` | `wms-dev-onec` | `8206` |
| Test | `wms-test` | `api.test.wms.dobroga.ru` | `wms-test-onec` | `8306` |

<a name="1-select-the-environment"></a>
#### 1. Выберите среду

[К оглавлению](#оглавление)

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

<a name="2-generate-a-bcrypt-hash-of-the-password"></a>
#### 2. Получите bcrypt-хеш пароля

[К оглавлению](#оглавление)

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

<a name="3-save-the-hash-and-reload-caddy"></a>
#### 3. Сохраните хеш и перезагрузите Caddy

[К оглавлению](#оглавление)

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

<a name="4-configure-the-1c-node-and-verify-delivery"></a>
#### 4. Настройте узел 1С и проверьте отправку

[К оглавлению](#оглавление)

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

<a name="5-mobile"></a>
<a name="6-install-mobile-on-a-handheld"></a>
## 6. Установите Mobile на ТСД

[К оглавлению](#оглавление)

У каждого профиля отдельный Android-пакет, свой адрес API и своя сессия.
На один ТСД можно установить WMS Dev и WMS Test рядом. Режим Debug по
умолчанию выбирает `local`, Release — `test`. При публикации указывайте
профиль явно через `WmsMobileEnvironment`.

| Профиль | Название под иконкой | Пакет Android | Адрес API |
| --- | --- | --- | --- |
| `local` | WMS Local | `ru.igmo.wms.mobile.local` | `https://localhost:7249/` |
| `dev` | WMS Dev | `ru.igmo.wms.mobile.dev` | `https://api.dev.wms.dobroga.ru/` |
| `test` | WMS Test | `ru.igmo.wms.mobile.test` | `https://api.test.wms.dobroga.ru/` |
| `prod` | WMS | `ru.igmo.wms.mobile` | `https://api.wms.dobroga.ru/` |

**На рабочей станции** подключите ТСД по USB и включите на нём отладку по USB.
Выполняйте команды установки в одном окне PowerShell. Блок ниже ищет
`adb.exe` в `PATH` и использует полный путь, если PowerShell не находит
команду. В примере указан путь на рабочей станции стенда. Если ваш Android
SDK установлен в другом месте, подставьте свой путь к `adb.exe` в
`platform-tools`. При необходимости установите
[Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools).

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

Продолжайте, когда ТСД появится в списке со статусом `device`. При статусе
`unauthorized` подтвердите разрешение на USB-отладку на экране ТСД и
повторите `& $wmsAdb devices`.

Для Dev или Test скопируйте на ТСД открытый корневой сертификат Caddy,
экспортированный на шаге 4, и установите его в настройках Android как
**сертификат CA**. Если ТСД уже доверяет CA этого хоста, используйте
существующую установку.

```powershell
$wmsCaFile = Join-Path $env:USERPROFILE 'Downloads\wms-caddy-root.crt'
& $wmsAdb push $wmsCaFile /sdcard/Download/wms-caddy-root.crt
```

Для проверки на ТСД можно включить диагностические команды: перед сборкой
задайте `"ShowDiagnostics": true` в `Wms.Mobile/Resources/Raw/mobile-api.json`.
В браузере ТСД доступ к `/api/mobile/v1/me` можно проверить с любым APK.

Из корня репозитория соберите ARM64 APK и установите его. Ниже выбран
Test. Для Dev поменяйте значение `$wmsProfile` на `dev` и повторите блок.
Сборки используют отдельные каталоги артефактов.

```powershell
$wmsProfile = 'test'
if ($wmsProfile -notin @('dev', 'test')) { throw 'Choose dev or test' }

dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 "-p:WmsMobileEnvironment=$wmsProfile" -p:AndroidPackageFormats=apk --artifacts-path ".\artifacts\mobile-$wmsProfile"
if ($LASTEXITCODE -ne 0) { throw 'APK publication failed' }

$wmsApk = ".\artifacts\mobile-$wmsProfile\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.$wmsProfile-Signed.apk"
& $wmsAdb install -r $wmsApk
```

`adb install -r` сохраняет данные при обновлении пакета с тем же
идентификатором и ключом подписи. Новый WMS Test с пакетом `ru.igmo.wms.mobile.test`
устанавливается отдельно от первоначального пилотного APK и требует
повторного входа. На ТСД, который получит Prod, после проверки нового Test
удалите старый пилотный пакет `ru.igmo.wms.mobile`. Удаление очистит его
локальные данные.

Отключите USB и подключите ТСД к складскому Wi‑Fi. Сверьте метку среды на
экране входа и в верхней панели рабочей страницы. В отчёте
**«Проверить подключение»**, если диагностика включена, должны быть
правильное имя API и `401` от пробы без токена. Затем войдите, откройте очередь
или документ своей среды и проверьте сканирование известного товара.

<a name="verification"></a>
<a name="7-prepare-and-verify-the-warehouse"></a>
## 7. Подготовьте склад и проверьте работу

[К оглавлению](#оглавление)

1. В WebApp создайте пользователей и назначьте роли. Для работы на ТСД
   нужен `Operator`, для ручной синхронизации справочников — `Manager`,
   для управления доступом и настройки топологии — `Administrator`.
   Назначьте нужные роли явно и проверьте доступ сотрудника к своему складу.
   [Роли и доступ](../memory/current/identity.md#identity-and-access)
2. Подготовьте склад, зоны и ячейки. Синхронизируйте справочники товаров и
   единиц измерения из 1С. При переносе рабочего склада загрузите остатки
   по [процедуре перехода](#cutover-rehearsal-database).
3. Отправьте пробный документ из 1С. Проверьте `200` в журнале Caddy,
   появление исходного документа в нужной WMS и его открытие на ТСД.
4. Выполните один складской сценарий от начала до конца в Test. Например,
   примите товар и подтвердите размещение, затем проверьте остаток в ячейке.

<a name="production"></a>
<a name="prepare-a-production-deployment"></a>
## Подготовка к рабочему развёртыванию

[К оглавлению](#оглавление)

Репозиторий содержит готовую конфигурацию стенда Dev/Test. APK уже имеет
профиль `prod`, а для запуска рабочего склада нужно отдельно подготовить
серверную часть:

1. Создайте `prod.env` с `WMS_ENVIRONMENT=prod`,
   `ASPNETCORE_ENVIRONMENT=Production`, отдельной базой WMS и рабочими
   учётными данными 1С. Сверьте адрес рабочей публикации OData в
   `appsettings.Production.json` обоих приложений выпуска. Задайте
   уникальные `WEBAPI_PORT` и `WEBAPP_PORT` для хоста. Примените миграции
   и запустите образы тега, принятого в Test.
2. Настройте корпоративный DNS и маршруты Caddy.
   `wms.dobroga.ru` должен вести к `wms-webapp-prod:8080`, а
   `api.wms.dobroga.ru` — к `wms-webapi-prod:8080`. Для уведомлений 1С
   настройте отдельную рабочую учётную запись и сохраните ограничения
   маршрутов, проверенные в Test. Прямой доступ к WebApi оставьте в пределах
   доверенной сети.
3. Подготовьте сертификаты рабочих имён. Android в профиле `prod` проверяет
   их через системное хранилище доверия. Опубликуйте APK с
   `-p:WmsMobileEnvironment=prod` и постоянным ключом подписи рабочего
   приложения. [Подпись APK из командной строки](https://learn.microsoft.com/dotnet/maui/android/deployment/publish-cli?view=net-maui-10.0)
4. Перед переключением склада выполните репетицию ниже, проверьте резервное
   копирование и согласуйте время перехода и порядок отката.

<a name="warehouse-release-rehearsal"></a>
### Репетиция выпуска для склада

[К оглавлению](#оглавление)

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

<a name="routine-update"></a>
<a name="update-and-roll-back"></a>
## Плановое обновление и откат

[К оглавлению](#оглавление)

**Обновление.** Опубликуйте два образа с новым тегом, сделайте резервную
копию базы и примените новые миграции к целевой среде. Укажите тег в
`WMS_TAG` её файла окружения. При первой выкладке с адресами OData по средам
обновите `docker-compose.yml` вместе с образами, добавьте в существующий файл
окружения `ASPNETCORE_ENVIRONMENT` со значением из шага 2 и удалите
`ONEC_BASEADDRESS`. На Docker-хосте выполните следующее, заменив
`test.env` на файл нужной среды:

```powershell
Set-Location C:\Deploy\WMS
$wmsEnvFile = 'test.env'
docker compose --env-file $wmsEnvFile -f docker-compose.yml up -d
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps
```

При изменении Mobile пересоберите и обновите нужный APK. Повторите
проверки изменённых сценариев. Для обычного обновления приложений
используется уже настроенный Caddy.

**Откат.** Укажите предыдущий совместимый `WMS_TAG` и повторите команды
выше. Для выпуска, который использовал `ONEC_BASEADDRESS`, также верните его
Compose-файл приложений и прежнее значение переменной. Перед возвратом версии
проверьте её совместимость с текущей схемой базы. Решение об откате базы
принимается отдельно. Для отката прокси верните предыдущие `Caddyfile` и
Compose-файл и примените их с теми же именованными томами. Прямой HTTP-адрес
1С из шага 5 можно временно использовать как отдельный откат интеграции.

<a name="connectivity-checklist"></a>
<a name="troubleshoot-connectivity"></a>
## Диагностика

[К оглавлению](#оглавление)

| Признак | Что проверить |
| --- | --- |
| Браузер или ТСД не открывает HTTPS | Разрешение DNS из той же сети, доступность `443` и доверие к CA этого хоста. Старым APK с коротким именем `vm-xms-dev` нужен поисковый домен `dobroga.local`. Для Urovo Android 9, которые не отправляют SNI при подключении по короткому имени, в Caddy сохранён `default_sni vm-xms-dev`. |
| Caddy возвращает `502` | Контейнер приложения нужной среды запущен, доступен по своему имени и подключён к `xms-network`. |
| Уведомление из 1С получает `401` | Логин и пароль соответствуют узлу Dev или Test. Повторите пробу с `--user` из шага 5. При верном пароле пробный маршрут вернёт `404` из WebApi. |
| 1С получила `200`, а документа нет в WMS | Запрос принят в очередь. Проверьте журнал WebApi и смотрите, из той ли базы 1С WMS читает документ. |
| В Mobile ошибка подключения или входа | Запустите **«Проверить подключение»** и сверьте метку среды, адрес API, DNS и ответ на `/me`. Отчёт можно скопировать из приложения. Очистка данных сбрасывает сохранённую сессию. |

Журнал Caddy на Docker-хосте:

```powershell
docker logs --tail 100 wms-caddy
```

<a name="cutover-rehearsal-database"></a>
<a name="cut-over-from-a-previous-wms"></a>
## Переход со старой WMS

[К оглавлению](#оглавление)

Используйте изолированную одноразовую базу для репетиции перехода склада на
новую WMS. При начальной загрузке сначала подтвердите топологию, затем один
снимок остатков на каждый склад. Очистка операционных данных сохраняет
подтверждённую топологию и сбрасывает этап загрузки остатков. После неё
можно загрузить новый снимок с теми же ячейками. Вместе с результатами
репетиции сохраните оба XLSX-файла, если они различаются, время снимка,
SHA-256 каждого исходного файла и протокол импорта. Перед приёмкой
репетиции проверьте протокол на странице администратора **«Переход со
старой WMS»**.

Перед синхронизацией справочников сверьте `OneCClient:BaseAddress` в активном
файле `appsettings` развёрнутого WebApp с базой 1С УТ, из которой получена
выгрузка. Dev использует `dobroga2025_dev2`. В выгрузке из рабочей базы могут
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

<a name="reset-a-disposable-database"></a>
### Очистка одноразовой базы

[К оглавлению](#оглавление)

Для одноразовой базы разработки используйте
`scripts/clear-wms-operational-data.sql` или
`scripts/clear-database-except-identity.sql`. Оба скрипта удаляют локальные
операционные данные, в том числе переходы складских очередей. Полная очистка
также удаляет справочники, включая причины расхождений, и топологию.
Сначала остановите WebApp, WebApi и обработчики интеграции. Оба скрипта сохраняют
данные Identity, историю миграций EF и последовательность выданных LPN.
Ранее напечатанные этикетки палет становятся недействительными. Перед
изменением базы, которую требуется сохранить, отдельно проверьте её данные
и совместимость с миграциями.
