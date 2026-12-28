# WMS на ТСД

[Карта развёртывания](staging.md) · [Серверный релиз](releases.md)

| Задача | Порядок работы |
| --- | --- |
| Первая раздача рабочей WMS | [Собрать и проверить APK → подготовить публикацию → установить по QR](#first-mobile-deployment) |
| Обновление рабочей WMS | [Собрать и проверить APK → опубликовать → обновить ТСД по Wi‑Fi](#wifi-update) |
| Проверка Dev или Test | [Собрать APK среды](#test-apk) и [установить по USB](#install-apk) |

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
## Сборка рабочего APK на рабочей станции

Откройте корень репозитория на коммите мобильного выпуска. Если APK входит
в серверный релиз, укажите этот коммит в [комплекте](releases.md#accepted-release).
Используйте постоянный ключ пакета `ru.igmo.wms.mobile`. Если рабочий APK
уже выпускался, переходите к команде сборки с действующим ключом. Для первого
выпуска создайте хранилище ключа и сохраните его защищённую копию вместе
с паролем.

```powershell
$wmsSigningDirectory = Join-Path $env:LOCALAPPDATA 'WmsSigning'
$wmsKeyStore = Join-Path $wmsSigningDirectory 'prod.keystore'
if (Test-Path -LiteralPath $wmsKeyStore) { throw 'Signing key already exists' }
New-Item -ItemType Directory -Path $wmsSigningDirectory -Force -ErrorAction Stop | Out-Null
keytool.exe -genkeypair -storetype PKCS12 -keystore $wmsKeyStore -alias wms-prod -keyalg RSA -keysize 2048 -validity 10000 -dname 'CN=WMS Prod'
if ($LASTEXITCODE -ne 0) { throw 'Signing key creation failed' }
```

В примере версия `1.0.0`, код сборки `4`. Для нового выпуска задайте
`ApplicationVersion` больше кода последнего опубликованного APK. При
возврате предыдущего кода соберите его с тем же ключом и новым, большим
кодом сборки.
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
псевдонимом укажите его фактические параметры. Проверьте APK по USB на одном
ТСД перед публикацией. .NET MAUI поддерживает также передачу паролей ключа
и хранилища через `file:`.
[Параметры подписи .NET MAUI](https://learn.microsoft.com/dotnet/maui/android/deployment/publish-cli?view=net-maui-10.0)

<a name="test-apk"></a>
## Сборка APK Dev или Test на рабочей станции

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
## Установка APK по USB на один ТСД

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

Для диагностики перед сборкой можно включить `ShowDiagnostics` в
`Wms.Mobile/Resources/Raw/mobile-api.json`. Отчёт **«Проверить подключение»**
должен показывать имя нужного API и `401` от `/api/mobile/v1/me` без токена.

<a name="first-mobile-deployment"></a>
## Первая раздача рабочего APK

1. [Соберите рабочий APK](#production-apk) и [проверьте на одном ТСД](#install-apk).
2. На Docker-хосте создайте `C:\Deploy\WMS\mobile-release`. Из `scripts`
   перенесите в неё `publish-mobile.ps1` и `mobile-download.html`.
   Маршрут `/mobile/` уже есть в репозиторном `scripts/Caddyfile`. Если
   действующий Caddy ещё не использует этот маршрут,
   [примените конфигурацию](first-deployment.md#reload-caddy).
3. [Опубликуйте APK](#publish-mobile). На ТСД [установите CA](#device-trust),
   подключитесь к складскому Wi‑Fi и откройте
   [страницу скачивания](https://wms.dobroga.ru/mobile/) по
   [QR-коду](../../scripts/mobile-download-qr.png).
4. Скачайте и откройте APK. При запросе Android разрешите установку для
   браузера или файлового менеджера, через который открыт файл. Проверьте
   номер сборки, вход и сканирование и установите APK на остальные ТСД.

<a name="wifi-update"></a>
## Очередной выпуск рабочего APK

Совместимый с действующим WebApi APK можно выпустить отдельно от сервера.

1. [Соберите APK](#production-apk) с увеличенным кодом сборки и тем же
   ключом подписи. [Проверьте его по USB](#install-apk) на выделенном ТСД.
2. [Опубликуйте APK на Docker-хосте](#publish-mobile) и сверьте код сборки
   на странице скачивания.
3. На другом ТСД с предыдущей сборкой откройте главный экран по складскому
   Wi‑Fi. Если установленная WMS умеет проверять обновления, нажмите
   **«Обновление WMS»** до входа и подтвердите установку в Android.
   При запросе разрешите установку из WMS. Для ТСД без этой кнопки
   используйте [QR-код скачивания](../../scripts/mobile-download-qr.png).
4. Проверьте номер сборки, вход и затронутый сценарий. Затем обновите
   остальные ТСД.

<a name="publish-mobile"></a>
## Публикация APK на Docker-хосте

Скопируйте `ru.igmo.wms.mobile-Signed.apk` в `C:\Deploy\WMS\mobile-release`.
Рядом должны лежать `publish-mobile.ps1` и `mobile-download.html`.
В команду подставьте версию и код из APK. В примере это `1.0.0` и `4`.

```powershell
Set-Location 'C:\Deploy\WMS\mobile-release'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\publish-mobile.ps1 -ApkPath .\ru.igmo.wms.mobile-Signed.apk -VersionName '1.0.0' -VersionCode 4
if ($LASTEXITCODE -ne 0) { throw 'WMS Mobile publication failed' }
```

Скрипт сверяет SHA-256, сохраняет файл `wms-prod-4.apk` и переключает
манифест после размещения APK. После сообщения `Published` сверьте версию
и код в [манифесте](https://wms.dobroga.ru/mobile/release.json) и проверьте
скачивание со [страницы WMS](https://wms.dobroga.ru/mobile/) по складскому
Wi‑Fi. Тот же APK можно опубликовать повторно с теми же параметрами.

| Если публикация остановилась | Что проверить |
| --- | --- |
| PowerShell блокирует запуск | `-ExecutionPolicy Bypass` действует в запущенном процессе. Если ошибка сохраняется, запустите `Get-ExecutionPolicy -List` в Windows PowerShell и проверьте `MachinePolicy` и `UserPolicy`. [Приоритет политик PowerShell](https://learn.microsoft.com/powershell/module/microsoft.powershell.core/about/about_execution_policies?view=powershell-5.1) |
| Такой код сборки уже занят | Проверьте сведения в манифесте. Для другого APK соберите пакет с большим кодом. |
| Скрипт сообщает об активной публикации после прерывания | Убедитесь, что никто не публикует APK, затем удалите пустую блокировку командой `docker exec wms-caddy rmdir /config/.wms-mobile-lock` и повторите публикацию. |
