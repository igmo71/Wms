# Сборка и установка APK на ТСД

[Развёртывание WMS](staging.md) · [Сопровождение](operations.md) · [Обновление и откат](releases.md)

## Профили Android

У каждого профиля отдельный пакет и сессия. Приложения можно установить рядом.
Debug по умолчанию использует `local`, Release — `test`. Явно задавайте профиль при сборке.

| Профиль | Название под иконкой | Пакет Android | WebApi |
| --- | --- | --- | --- |
| `local` | WMS Local | `ru.igmo.wms.mobile.local` | `https://localhost:7249/` |
| `dev` | WMS Dev | `ru.igmo.wms.mobile.dev` | `https://api.dev.wms.dobroga.ru/` |
| `test` | WMS Test | `ru.igmo.wms.mobile.test` | `https://api.test.wms.dobroga.ru/` |
| `prod` | WMS | `ru.igmo.wms.mobile` | `https://api.wms.dobroga.ru/` |

Для сборки нужен workload MAUI Android. Для установки используйте
[Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools).

<a name="production-apk"></a>
## Соберите рабочий APK

Возьмите коммит мобильной сборки из [комплекта релиза](releases.md#release-package).
Используйте постоянный ключ пакета `ru.igmo.wms.mobile`. Сохраните защищённую
резервную копию хранилища и пароля. Следующий блок создаёт ключ для первой
сборки рабочего пакета.

```powershell
$wmsSigningDirectory = Join-Path $env:LOCALAPPDATA 'WmsSigning'
$wmsKeyStore = Join-Path $wmsSigningDirectory 'prod.keystore'
if (Test-Path -LiteralPath $wmsKeyStore) { throw 'Signing key already exists' }
New-Item -ItemType Directory -Path $wmsSigningDirectory -Force -ErrorAction Stop | Out-Null
keytool.exe -genkeypair -storetype PKCS12 -keystore $wmsKeyStore -alias wms-prod -keyalg RSA -keysize 2048 -validity 10000 -dname 'CN=WMS Prod'
if ($LASTEXITCODE -ne 0) { throw 'Signing key creation failed' }
```

В примере ниже версия `1.0.0` и код сборки `2`. Для установки поверх ранее
установленного пакета укажите `ApplicationVersion` больше установленного.
Этот же порядок действует для APK, собранного из предыдущего кода при откате.
[Правила версий Android](https://developer.android.com/studio/publish/versioning)

Запустите сборку из корня репозитория.

```powershell
$wmsMobileVersion = '1.0.0'
$wmsMobileBuild = 2
$wmsKeyStore = Join-Path $env:LOCALAPPDATA 'WmsSigning\prod.keystore'
$wmsMobileArtifacts = ".\artifacts\mobile-prod-$wmsMobileVersion-$wmsMobileBuild"
$wmsPassword = Read-Host 'Пароль prod.keystore' -AsSecureString

try {
    $env:WMS_PROD_APK_SIGNING_PASSWORD = [System.Net.NetworkCredential]::new('', $wmsPassword).Password
    dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 `
        -p:WmsMobileEnvironment=prod -p:AndroidPackageFormats=apk `
        "-p:ApplicationDisplayVersion=$wmsMobileVersion" "-p:ApplicationVersion=$wmsMobileBuild" `
        -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$wmsKeyStore" -p:AndroidSigningKeyAlias=wms-prod `
        -p:AndroidSigningKeyPass=env:WMS_PROD_APK_SIGNING_PASSWORD `
        -p:AndroidSigningStorePass=env:WMS_PROD_APK_SIGNING_PASSWORD --artifacts-path $wmsMobileArtifacts
    if ($LASTEXITCODE -ne 0) { throw 'Prod APK publication failed' }
} finally {
    Remove-Item Env:\WMS_PROD_APK_SIGNING_PASSWORD -ErrorAction SilentlyContinue
    $wmsPassword.Dispose()
}

$wmsApk = Join-Path $wmsMobileArtifacts 'publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile-Signed.apk'
Get-FileHash -LiteralPath $wmsApk -Algorithm SHA256
```

Сохраните APK и его SHA-256 в комплекте релиза. Для ключа с другим путём или
псевдонимом укажите его фактические параметры. .NET MAUI также поддерживает
задание паролей ключа и хранилища через `file:`.
[Параметры подписи .NET MAUI](https://learn.microsoft.com/dotnet/maui/android/deployment/publish-cli?view=net-maui-10.0)

## Соберите APK Dev или Test

Из корня репозитория укажите нужный профиль. При сборке для кандидата релиза
добавьте согласованные `ApplicationDisplayVersion` и `ApplicationVersion`.

```powershell
$wmsProfile = 'test'
if ($wmsProfile -notin @('dev', 'test')) { throw 'Choose dev or test' }

dotnet publish .\Wms.Mobile\Wms.Mobile.csproj -f net10.0-android -c Release -r android-arm64 "-p:WmsMobileEnvironment=$wmsProfile" -p:AndroidPackageFormats=apk --artifacts-path ".\artifacts\mobile-$wmsProfile"
if ($LASTEXITCODE -ne 0) { throw 'APK publication failed' }

$wmsApk = ".\artifacts\mobile-$wmsProfile\publish\Wms.Mobile\release_android-arm64\ru.igmo.wms.mobile.$wmsProfile-Signed.apk"
```

<a name="install-apk"></a>
## Установите APK на один ТСД

Подключите один ТСД по USB и включите USB-отладку. На рабочей станции откройте
PowerShell. Если используете готовый APK выпуска, задайте его путь в `$wmsApk`.

```powershell
$wmsAdb = (Get-Command adb.exe -ErrorAction SilentlyContinue).Source
if (-not $wmsAdb) { $wmsAdb = 'C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe' }
& $wmsAdb devices
```

Если ТСД отображается как `unauthorized`, подтвердите USB-отладку на устройстве
и повторите `& $wmsAdb devices`. После появления статуса `device` выполните команду установки.

```powershell
& $wmsAdb install -r $wmsApk
```

Ожидается `Success`. Обновление пакета с тем же ключом сохраняет данные.
Если на ТСД остался пилотный пакет `ru.igmo.wms.mobile` с другим ключом,
согласуйте удаление и повторный вход. При удалении очищаются локальные данные.

<a name="device-trust"></a>
## Проверьте доверие к CA и работу на складе

Dev, Test и Prod на одном Caddy используют один корневой сертификат. Если
он уже установлен на ТСД, его можно использовать для всех трёх сред. При
первой установке получите [публичный корневой сертификат](first-deployment.md#caddy-ca).
Следующая команда копирует файл с рабочей станции на ТСД.

```powershell
$wmsCaFile = Join-Path $env:USERPROFILE 'Downloads\wms-caddy-root.crt'
& $wmsAdb push $wmsCaFile /sdcard/Download/wms-caddy-root.crt
```

На ТСД откройте настройки безопасности Android и установите файл как
**сертификат CA**. Достаточно пользовательского хранилища.

Отключите USB и подключитесь к складскому Wi‑Fi. Войдите под оператором,
откройте **«Информация»** и отсканируйте известный товар. Проверьте выбранный
склад и найденный SKU. До загрузки начальных остатков допустимо сообщение
**«Учётных остатков нет»**. Рабочая сборка показывает `WMS` на главном экране
и название раздела в рабочих заголовках. Dev и Test показывают метки среды.
После проверки установите тот же APK на остальные ТСД нужной среды.

Для диагностики перед сборкой можно включить `ShowDiagnostics` в
`Wms.Mobile/Resources/Raw/mobile-api.json`. Отчёт **«Проверить подключение»**
должен показывать имя нужного API и `401` от `/api/mobile/v1/me` без токена.

<a name="wifi-update"></a>
## Обновление рабочего APK по Wi‑Fi

Страница скачивания доступна по адресу `https://wms.dobroga.ru/mobile/`.
[QR-код для ТСД](../../scripts/mobile-download-qr.png) ведёт туда же.
При первой подготовке перенесите `publish-mobile.ps1` и `mobile-download.html`
из `scripts` в `C:\Deploy\WMS` на Docker-хосте и примените
[версию Caddyfile с маршрутом `/mobile/`](first-deployment.md#reload-caddy).

Соберите подписанный рабочий APK и проверьте его на одном ТСД. Перед публикацией
сверьте идентификатор `ru.igmo.wms.mobile`, постоянный ключ подписи, версию и код
сборки. Скопируйте APK на Docker-хост. В примере публикуется сборка `3`.

```powershell
Set-Location C:\Deploy\WMS
.\publish-mobile.ps1 -ApkPath .\ru.igmo.wms.mobile-Signed.apk -VersionName '1.0.0' -VersionCode 3
```

Передавайте значения версии и кода именно из подписанного APK. Скрипт проверяет
SHA-256 после копирования, сохраняет APK по номеру сборки и публикует сведения
о нём после размещения файла. Повтор с тем же APK допустим. Для изменённого
файла нужен больший код сборки. После публикации откройте страницу по QR на
складском Wi‑Fi и проверьте версию и скачивание.

Если публикация прервалась и осталась блокировка, убедитесь, что никто не
публикует APK, и удалите пустой каталог блокировки командой
`docker exec wms-caddy rmdir /config/.wms-mobile-lock`. Затем повторите публикацию.

Для первой раздачи используйте QR. Когда на ТСД будет сборка с проверкой
обновлений, на главном экране появится **«Обновление WMS»**, если опубликован
больший код сборки. Кнопка доступна до входа. APK скачивается внутри WMS, затем
открывается установщик Android. Если Android запросит разрешение на установку
из WMS, подтвердите его для этого источника. Установку нужно подтвердить на ТСД.
При скачивании по QR Android может запросить разрешение для браузера или
файлового менеджера, через который открыт APK.

Обновите один ТСД по складскому Wi‑Fi и проверьте номер установленной сборки,
вход и исправленный сценарий. Затем раздайте обновление остальным. QR остаётся
доступен для новых устройств и ТСД, на которых WMS не запускается.
