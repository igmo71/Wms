# Повседневное сопровождение WMS

[Карта развёртывания](staging.md) · [Обновление и откат](releases.md) · [Памятка по базе](database.md)

<a name="health"></a>
## Проверить состояние и журналы

На Docker-хосте выберите файл нужной среды из [таблицы адресов](staging.md#addresses).
В примере проверяется Prod. Первый запрос с `--max-time` читает страницу входа,
второй проверяет, что API отвечает через Caddy и запрашивает токен.

```powershell
Set-Location C:\Deploy\WMS
$wmsEnvFile = 'prod.env'
docker compose --env-file $wmsEnvFile -f docker-compose.yml ps -a
curl.exe --ssl-revoke-best-effort -sS --max-time 10 -o NUL -w 'Web: HTTP %{http_code}\n' https://wms.dobroga.ru/Account/Login
curl.exe --ssl-revoke-best-effort -sS --max-time 10 -o NUL -w 'API: HTTP %{http_code}\n' https://api.wms.dobroga.ru/api/mobile/v1/me
```

Ожидается `Up` у обоих сервисов, `200` от Web и `401` от API.
`--ssl-revoke-best-effort` помогает Windows `curl` при `CRYPT_E_NO_REVOCATION_CHECK`,
сохраняя проверку имени и доверия к CA. Для HTTPS-проверки используйте
машину, на которой установлен [корневой сертификат Caddy](first-deployment.md#caddy-ca).

Если ошибка проявляется по HTTPS, проверьте приложения напрямую на Docker-хосте.
Ниже приведены порты Prod. Для других сред возьмите порты из [таблицы адресов](staging.md#addresses).

```powershell
curl.exe --noproxy '*' -sS --max-time 10 -o NUL -w 'Web: HTTP %{http_code}\n' http://127.0.0.1:8407/Account/Login
curl.exe --noproxy '*' -sS --max-time 10 -o NUL -w 'API: HTTP %{http_code}\n' http://127.0.0.1:8406/api/mobile/v1/auth/accounts
```

Оба локальных запроса должны вернуть `200`. Следующие команды покажут журналы приложений и прокси.

```powershell
docker compose --env-file $wmsEnvFile -f docker-compose.yml logs --tail 60 wms-webapp wms-webapi
docker logs --tail 100 wms-caddy
```

| Симптом | Куда смотреть |
| --- | --- |
| Контейнер останавливается или перезапускается | Журнал нужного приложения, тег образа, строка подключения, схема базы. |
| По HTTPS не открываются Web или API, а локальные пробы проходят | DNS из той же сети, порт `443`, маршруты действующего Caddy и доверие к его CA. Для старых ТСД, подключающихся к короткому имени `vm-xms-dev`, нужен поисковый домен `dobroga.local`. Для Urovo Android 9 в Caddy сохранён `default_sni vm-xms-dev`. |
| Caddy возвращает `502` | Контейнер нужной среды, его DNS-имя в Docker и подключение к `xms-network`. |
| ТСД не входит или не загружает данные | Имя API профиля, роль `Operator`, доступ к складу и доверие к CA на ТСД. При включённой диагностике откройте **«Проверить подключение»**. [Порядок проверки ТСД](mobile.md#device-trust) |

## Настроить и проверить уведомления 1С

Для уведомлений 1С использует отдельный логин и пароль Caddy. Учётные данные
`ONEC_USERNAME` и `ONEC_PASSWORD` в файле среды относятся к вызовам OData из WMS.
Перед настройкой откройте нужную базу 1С. Сервер 1С должен разрешать имя API
этой среды и доверять [CA Caddy](first-deployment.md#caddy-ca).

| Среда | Узел 1С | Сервер HTTPS | Логин Caddy | Старый прямой HTTP для отката |
| --- | --- | --- | --- | --- |
| Dev | `wms-dev` | `api.dev.wms.dobroga.ru` | `wms-dev-onec` | `8206` |
| Test | `wms-test` | `api.test.wms.dobroga.ru` | `wms-test-onec` | `8306` |
| Prod | `wms-prod` | `api.wms.dobroga.ru` | `wms-prod-onec` | `8406` доступен только на Docker-хосте |

<a name="onec-credentials"></a>
### Сохранить учётную запись в Caddy

На Docker-хосте в одном окне PowerShell задайте среду. Для действующего узла
сохраните прежний пароль до завершения проверки. `caddy hash-password`
запросит исходный пароль и выведет bcrypt-хеш.

```powershell
$wmsOneCEnvironment = 'prod'
if ($wmsOneCEnvironment -notin @('dev', 'test', 'prod')) { throw 'Choose dev, test or prod' }
$wmsOneCUser = "wms-$wmsOneCEnvironment-onec"
$wmsOneCAccountDirectory = "/config/$wmsOneCUser"
$wmsOneCApi = if ($wmsOneCEnvironment -eq 'prod') {
    'https://api.wms.dobroga.ru'
} else {
    "https://api.$wmsOneCEnvironment.wms.dobroga.ru"
}
docker exec -it wms-caddy caddy hash-password --algorithm bcrypt
```

В том же окне выполните следующий блок. Вставьте хеш в приглашение.

```powershell
$wmsOneCHash = Read-Host 'Paste the bcrypt hash from Caddy'
if ($wmsOneCHash -notmatch '^\$2[aby]\$\d{2}\$[./A-Za-z0-9]{53}$') { throw 'Expected a bcrypt hash' }
"$wmsOneCUser $wmsOneCHash" | docker exec -i wms-caddy sh -c "umask 077; mkdir -p $wmsOneCAccountDirectory && cat > $wmsOneCAccountDirectory/account.tmp && mv $wmsOneCAccountDirectory/account.tmp $wmsOneCAccountDirectory/account.caddy"
if ($LASTEXITCODE -ne 0) { throw 'Could not save the Caddy account' }
```

Примените [конфигурацию Caddy](first-deployment.md#reload-caddy). При добавлении
среды загрузите файл с её маршрутами, при смене пароля перезагрузите действующий файл.

<a name="onec-probe"></a>
### Проверить пароль и отправку из 1С

На машине с доверенным CA задайте адрес и логин из таблицы. Ниже пример для Prod.
Первый запрос вернёт `401`. Второй запрос с верным паролем вернёт `404`, потому
что Caddy передаст его в WebApi, где отсутствует пробный ресурс `auth-check`.

```powershell
$wmsOneCProbe = 'https://api.wms.dobroga.ru/api/1c/auth-check/notify'
$wmsOneCUser = 'wms-prod-onec'
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' -X POST $wmsOneCProbe
curl.exe --ssl-revoke-best-effort -sS -o NUL -w 'HTTP %{http_code}\n' -X POST --user $wmsOneCUser $wmsOneCProbe
```

В узле 1С укажите сервер и логин из таблицы, порт `443` и включите HTTPS.
Перед **«Записать и закрыть»** заново введите исходный пароль, в том числе
при сохранении с вкладки параметров. После включения узла отправьте пробное
уведомление. В журнале Caddy на Docker-хосте должен быть `200`, а объект должен
обновиться в WMS выбранной среды.

```powershell
docker logs --since 5m wms-caddy 2>&1 | Select-String '/api/1c/'
```

Если проверка перехода действующего узла не прошла, восстановите прежний адрес,
порт, режим HTTPS и пароль. При откате смены пароля восстановите также прежний хеш в Caddy.

<a name="one-c-queue"></a>
### Проверить очередь 1С

Откройте **Конфигурация → Уведомления 1С**. Проверьте число ошибок, возраст
старейшей записи и последнюю ошибку. После устранения причины выполните
**«Повторить все с ошибкой»** и обновите страницу. При плановой остановке
используйте [порядок сохранения очереди и повтора](releases.md#onec-queue-recovery).

| Ответ или симптом | Что означает |
| --- | --- |
| `401` от Caddy | Сверьте логин и пароль именно этого узла 1С с [пробой](#onec-probe). |
| `400` от WebApi | Проверьте тело ответа и отправленный JSON. Для склада ожидается объект со строковым непустым GUID `Ref_Key`. [Контракт уведомлений](../memory/current/integration.md#уведомления-об-изменениях) |
| `200`, сведения ещё не появились в WMS | WebApi сохранил уведомление в очередь. Проверьте результат обработки, журнал и адрес базы 1С из активной конфигурации WMS. |
| Справочник обновился, очередь пуста | Успешные записи удалены после обработки. |

<a name="backups"></a>
## Резервные копии и проверка базы

Расписание, команды и пробное восстановление собраны в
[памятке по базе WMS](database.md).
