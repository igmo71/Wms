<a name="deploy-wms"></a>
# Развёртывание WMS

## Найдите нужную процедуру

| Задача | Инструкция |
| --- | --- |
| <a name="production"></a><a name="prepare-a-production-deployment"></a><a name="2-подготовьте-окружение-и-базу"></a> Развернуть Dev, Test или Prod с нуля | [Первое развёртывание](first-deployment.md) |
| Проверить контейнеры, HTTPS и журналы | [Диагностика](operations.md#health) |
| <a name="test-1c-over-https"></a> Настроить пароль и проверить уведомления 1С | [Настройка обмена](operations.md#onec-credentials) · [Проверка пароля](operations.md#onec-probe) |
| <a name="one-c-queue"></a> Проверить очередь или восстановить обмен после простоя | [Состояние очереди](operations.md#one-c-queue) · [Сохранение и повтор уведомлений](releases.md#onec-queue-recovery) |
| Сделать или проверить резервную копию | [Копирование и восстановление SQL Server](operations.md#backups) |
| <a name="5-mobile"></a><a name="6-установите-mobile-на-тсд"></a><a name="production-apk"></a> Собрать APK, установить CA или подключить ТСД | [APK и ТСД](mobile.md) · [Обновление по Wi‑Fi](mobile.md#wifi-update) |
| <a name="production-cutover"></a><a name="cutover-rehearsal-database"></a> Перенести ячейки и начальные остатки | [Переход склада](warehouse-cutover.md) · [Репетиция импорта](warehouse-cutover.md#cutover-rehearsal-database) |
| <a name="release-package"></a><a name="репетиция-выпуска-для-склада"></a> Подготовить или принять релиз | [Комплект релиза](releases.md#release-package) · [Репетиция](releases.md#warehouse-release-rehearsal) |
| <a name="routine-update"></a><a name="production-rollback"></a> Обновить Prod или вернуть предыдущий выпуск | [Обновление](releases.md#routine-update) · [Откат](releases.md#production-rollback) |

<a name="addresses"></a>
## Адреса и файлы сред

| Среда | Файл окружения | WebApp | WebApi | Прямые порты API / Web |
| --- | --- | --- | --- | --- |
| Dev | `dev.env` | `https://dev.wms.dobroga.ru` | `https://api.dev.wms.dobroga.ru` | `8206` / `8207` |
| Test | `test.env` | `https://test.wms.dobroga.ru` | `https://api.test.wms.dobroga.ru` | `8306` / `8307` |
| Prod | `prod.env` | `https://wms.dobroga.ru` | `https://api.wms.dobroga.ru` | `8406` / `8407`, только на Docker-хосте |

Docker-хост — `vm-xms-dev` (`192.168.1.55`), каталог — `C:\Deploy\WMS`,
реестр образов — `192.168.1.55:5000`. Браузер работает с WebApp, ТСД и
уведомления 1С идут в WebApi. Caddy обслуживает доменные имена на `443`.
Прямые HTTP-порты Dev и Test и прежние HTTPS-адреса `vm-xms-dev:8216/8217`
и `vm-xms-dev:8316/8317` нужны существующим клиентам и для отката обмена.
Для нового подключения используйте доменные адреса.

## Первый запуск Prod вкратце

1. Примите [комплект релиза](releases.md#release-package) и проведите [репетицию в Test](releases.md#warehouse-release-rehearsal).
2. Подготовьте [базу и `prod.env`](first-deployment.md#environment), примените [миграции и запустите оба контейнера](first-deployment.md#database-migrations).
3. Создайте [учётную запись 1С](operations.md#onec-credentials), примените [маршруты Caddy](first-deployment.md#caddy) и проверьте HTTPS и [пароль уведомлений](operations.md#onec-probe).
4. Настройте [пользователей, склад и справочники](first-deployment.md#warehouse-setup). Соберите и проверьте [рабочий APK](mobile.md#production-apk) на одном ТСД.
5. Проверьте [расписание копий, внешнее хранение и пробное восстановление](operations.md#backups).
6. В окно [перехода склада](warehouse-cutover.md#production-cutover) остановите старую WMS, сделайте финальную выгрузку, загрузите топологию и остатки, сверьте результат и включите рабочий обмен и операции.

## Обновление Prod вкратце

Примите выпуск в Test → получите оба образа → остановите операции и обмен →
сделайте копию БД → примените нужные миграции → запустите и проверьте выпуск →
возобновите работу. [Пошаговое обновление](releases.md#routine-update) · [Откат](releases.md#production-rollback)
