# Памятка по базе WMS

[Карта развёртывания](staging.md) · [Обновление Prod](releases.md#routine-update)

Выполняйте команды в SSMS, подключившись к экземпляру SQL Server с `Wms_prod`. Путь
`B:\Backup\Wms_prod` относится к SQL-серверу. Учётной записи службы SQL Server
нужна запись в эту папку.

| Когда | Что сделать |
| --- | --- |
| Первый запуск Prod | [Настроить задания Agent](#schedule) и [проверить восстановление](#restore-drill). |
| Перед обновлением или переключением склада | [Сделать разовую полную копию](#pre-release-backup), проверить её и сохранить путь. |
| Плановая проверка | Проверить задания Agent, наличие файлов вне SQL-сервера и свободное место. Периодически [восстанавливать копию](#restore-drill) и [проверять целостность](#maintenance). |
| Сбой после обновления | Сохранить текущее состояние и согласовать [порядок возврата Prod](releases.md#production-rollback). |

<a name="schedule"></a>
## Настроить и проверить расписание

| Задание SQL Server Agent | График для WMS | Результат |
| --- | --- | --- |
| `Wms_prod.FullBackup` | Каждый день в `03:10` по времени SQL Server | Обычная полная копия `.bak` с `CHECKSUM`. |
| `Wms_prod.LogBackup` | Каждые `15` минут | Копия журнала `.trn` с `CHECKSUM`. |

1. Создайте папку для копий и проверьте, что `Wms_prod` использует модель
   восстановления `FULL`. Проверьте согласованный график в SQL Server Agent.
2. Для задания полной копии возьмите блок T-SQL ниже и удалите `COPY_ONLY`.
   Для задания журнала используйте такое же объявление имени файла с
   `_log_` и `.trn` и команду
   `BACKUP LOG [Wms_prod] TO DISK = @BackupFile WITH CHECKSUM`.
   При первой настройке запустите обычную полную копию, затем копию журнала.
3. Проверьте историю заданий и передачу готовых `.bak` и `.trn` в
   защищённое хранилище вне SQL-сервера. Храните полную копию и непрерывную
   цепочку журнала, нужную для восстановления за согласованный срок.

Последние завершённые копии по данным SQL Server. `D` означает полную копию,
`L` — копию журнала.

```sql
SELECT TOP (10) type, backup_finish_date, has_backup_checksums, is_copy_only
FROM msdb.dbo.backupset
WHERE database_name = N'Wms_prod' AND type IN ('D', 'L')
ORDER BY backup_finish_date DESC;
```

<a name="pre-release-backup"></a>
## Сделать копию перед обновлением

Для очередного релиза выполните блок после остановки приложений и обмена.
Для начального импорта используйте его на шаге, указанном в
[процедуре перехода](warehouse-cutover.md#production-cutover).
С `COPY_ONLY` плановые дифференциальные копии продолжают опираться
на предыдущую обычную полную копию. После успешной проверки запишите путь
из результата и сохраните файл вне SQL-сервера.

```sql
DECLARE @BackupFile nvarchar(260) =
    N'B:\Backup\Wms_prod\Wms_prod_full_' + CONVERT(nvarchar(8), GETDATE(), 112)
    + N'_' + CONVERT(nvarchar(36), NEWID()) + N'.bak';

BACKUP DATABASE [Wms_prod] TO DISK = @BackupFile WITH COPY_ONLY, CHECKSUM, STATS = 10;
RESTORE VERIFYONLY FROM DISK = @BackupFile WITH CHECKSUM;
SELECT @BackupFile AS BackupFile;
```

`RESTORE VERIFYONLY` проверяет читаемость копии и контрольные суммы.
Работоспособность базы подтверждает пробное восстановление.
[Разовые копии в SQL Server](https://learn.microsoft.com/sql/relational-databases/backup-restore/copy-only-backups-sql-server)

<a name="restore-drill"></a>
## Восстановить копию для проверки

1. Возьмите полную копию из внешнего хранилища и, если нужна более поздняя
   точка восстановления, подходящие копии журнала.
2. В SSMS откройте **Restore Database**, выберите файл и задайте новое имя,
   например `Wms_prod_restore_check`. Укажите отдельные пути файлов данных и
   журнала. При восстановлении через T-SQL используйте `MOVE`.
3. Если восстанавливаете и журнал, оставьте базу в `NORECOVERY` после
   полной копии и промежуточных файлов журнала. Примените их по порядку
   без пропусков. Завершите восстановление с `RECOVERY`.
4. Убедитесь, что база `ONLINE`, откройте данные в SSMS и проверьте
   целостность. Запишите время восстановления и точку, до которой дошли.

[Восстановление в отдельную базу](https://learn.microsoft.com/sql/relational-databases/backup-restore/restore-a-database-to-a-new-location-sql-server) ·
[Восстановление журнала](https://learn.microsoft.com/sql/relational-databases/backup-restore/apply-transaction-log-backups-sql-server)

<a name="maintenance"></a>
## Контроль базы и обслуживание

Сверяйте задания Agent, свободное место под файлы базы и копии, состояние
и модель восстановления. При росте журнала проверьте `log_reuse_wait_desc`
и успешность копирования журнала.

```sql
SELECT name, state_desc, recovery_model_desc, log_reuse_wait_desc
FROM sys.databases
WHERE name = N'Wms_prod';

DBCC CHECKDB (N'Wms_prod_restore_check') WITH NO_INFOMSGS;
```

Подставьте фактическое имя восстановленной базы в `DBCC CHECKDB`.
Проверку рабочей базы планируйте на период низкой нагрузки. Если найдены
ошибки целостности, сохраните вывод, проверьте состояние копий и согласуйте
действия по восстановлению.
[Проверка целостности SQL Server](https://learn.microsoft.com/sql/t-sql/database-console-commands/dbcc-checkdb-transact-sql)
