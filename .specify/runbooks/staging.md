<a name="deploy-wms"></a>
# Развёртывание WMS

| Что нужно сделать | Порядок работы |
| --- | --- |
| <a name="production"></a><a name="prepare-a-production-deployment"></a><a name="2-подготовьте-окружение-и-базу"></a> Развернуть WMS впервые | [Подготовить инфраструктуру → получить образы → развернуть и проверить среду](first-deployment.md) |
| <a name="release-package"></a><a name="репетиция-выпуска-для-склада"></a><a name="routine-update"></a><a name="production-rollback"></a> Выпустить новую версию WMS | [Опубликовать образы → принять их в Test → обновить Prod](releases.md) · [Откат](releases.md#production-rollback) |
| <a name="5-mobile"></a><a name="6-установите-mobile-на-тсд"></a><a name="production-apk"></a> Раздать WMS на ТСД впервые | [Собрать и проверить APK → опубликовать → установить по QR](mobile.md#first-mobile-deployment) |
| Обновить WMS на ТСД | [Опубликовать новый APK → обновить один ТСД → обновить остальные](mobile.md#wifi-update) |
| <a name="production-cutover"></a><a name="cutover-rehearsal-database"></a> Перевести склад со старой WMS | [Репетиция и переход склада](warehouse-cutover.md) |
| Сделать копию БД, восстановить её или проверить состояние SQL Server | [Памятка по базе WMS](database.md) |
| <a name="test-1c-over-https"></a><a name="one-c-queue"></a> Проверить контейнеры, HTTPS и обмен с 1С | [Сопровождение](operations.md) · [Повтор уведомлений после простоя](releases.md#onec-queue-recovery) |

<a name="addresses"></a>
## Где что работает

| Где | Что находится |
| --- | --- |
| Рабочая станция разработчика | Репозиторий WMS. Здесь собираются образы и APK, образы публикуются в реестр, миграции EF применяются к целевой базе. |
| Реестр `192.168.1.55:5000` | Образы `wms-webapp` и `wms-webapi`. У каждого выпуска общий тег для пары образов. |
| Docker-хост `vm-xms-dev` (`192.168.1.55`) | `C:\Deploy\WMS`. Здесь работают WebApp и WebApi каждой среды и общий HTTPS-прокси `wms-caddy` на порту `443`. Рабочий APK публикуется из `C:\Deploy\WMS\mobile-release`. |
| SQL Server | Отдельная база на среду. Оба приложения среды используют одну базу, в Prod это `Wms_prod`. |
| 1С | WMS обращается к OData базы своей среды. Расширение 1С отправляет уведомления в WebApi через Caddy. |
| ТСД | Профиль APK определяет адрес WebApi. Рабочий APK скачивается с [wms.dobroga.ru/mobile/](https://wms.dobroga.ru/mobile/). |

## Адреса и файлы сред

| Среда | Файл на Docker-хосте | WebApp для браузера | WebApi для ТСД и 1С | Прямые порты API / Web |
| --- | --- | --- | --- | --- |
| Dev | `dev.env` | `https://dev.wms.dobroga.ru` | `https://api.dev.wms.dobroga.ru` | `8206` / `8207` |
| Test | `test.env` | `https://test.wms.dobroga.ru` | `https://api.test.wms.dobroga.ru` | `8306` / `8307` |
| Prod | `prod.env` | `https://wms.dobroga.ru` | `https://api.wms.dobroga.ru` | `8406` / `8407`, только на Docker-хосте |

Для новых подключений используйте доменные адреса по HTTPS. Прямые HTTP-порты
Dev и Test и прежние HTTPS-адреса `vm-xms-dev:8216/8217` и `vm-xms-dev:8316/8317`
используются существующими клиентами и для возврата к прежним настройкам обмена.
