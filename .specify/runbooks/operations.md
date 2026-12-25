# Повседневное сопровождение WMS

[Развёртывание WMS](staging.md) · [Первое развёртывание](first-deployment.md) · [Обновление и откат](releases.md)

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
## Проверить резервные копии SQL Server

Для `Wms_prod` используйте отдельные задания SQL Server Agent. В режиме `FULL`
нужны полные копии и регулярные копии журнала. Рабочий график задаётся с учётом
допустимой потери данных и времени восстановления. Для конфигурации стенда
полная копия запускается в `03:10` по времени SQL Server, журнал — каждые
`15` минут. Локальная папка WMS — `B:\Backup\Wms_prod`.

При первичной настройке создайте эту папку на SQL-сервере. В SQL Server Agent
создайте два задания с шагом Transact-SQL по образцу разовой копии ниже.
Задайте каждому заданию своё расписание и запустите оба вручную для проверки.

1. В журнале заданий проверьте успешное выполнение `Wms_prod.FullBackup` и `Wms_prod.LogBackup`.
2. Убедитесь, что завершённые `.bak` и `.trn` копируются в выделенное защищённое хранилище вне SQL-сервера. Согласуйте срок хранения и сохраняйте каждую полную копию вместе с необходимой для неё цепочкой журнала.
3. До первого допуска склада к работе проверьте пробное восстановление полной копии и журнала в отдельную базу. Сверьте её статус `ONLINE` и чтение справочников. Для восстановления на том же сервере задайте новое имя базы и отдельные пути файлов через `MOVE`.

Следующий запрос показывает историю завершённых копий в SSMS.

```sql
SELECT TOP (10) type, backup_finish_date, has_backup_checksums
FROM msdb.dbo.backupset
WHERE database_name = N'Wms_prod' AND type IN ('D', 'L')
ORDER BY backup_finish_date DESC;
```

Этот блок создаёт и проверяет разовую полную копию перед переключением или обновлением.

```sql
DECLARE @BackupFile nvarchar(260) =
    N'B:\Backup\Wms_prod\Wms_prod_full_' + CONVERT(nvarchar(8), GETDATE(), 112)
    + N'_' + CONVERT(nvarchar(36), NEWID()) + N'.bak';

BACKUP DATABASE [Wms_prod] TO DISK = @BackupFile WITH CHECKSUM, STATS = 10;
RESTORE VERIFYONLY FROM DISK = @BackupFile WITH CHECKSUM;
SELECT @BackupFile AS BackupFile;
```

Путь относится к серверу SQL. Учётной записи службы SQL нужен доступ на запись
в папку. Для разовой копии журнала используйте `BACKUP LOG` и расширение `.trn`.
`RESTORE VERIFYONLY` проверяет читаемость файла. Пробное восстановление проверяет
цепочку и доступность базы после восстановления.
[Восстановление SQL Server в отдельную базу](https://learn.microsoft.com/en-us/sql/relational-databases/backup-restore/restore-a-database-to-a-new-location-sql-server)
