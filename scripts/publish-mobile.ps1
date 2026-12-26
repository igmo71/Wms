[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$ApkPath,
    [Parameter(Mandatory)] [string]$VersionName,
    [Parameter(Mandatory)] [ValidateRange(1, 2147483647)] [int]$VersionCode,
    [string]$CaddyContainer = 'wms-caddy'
)

$ErrorActionPreference = 'Stop'

function Invoke-WmsDocker {
    & docker @args
    if ($LASTEXITCODE -ne 0) { throw "Docker command failed: $($args[0])" }
}

$wmsApk = Get-Item -LiteralPath $ApkPath
if ($wmsApk -isnot [IO.FileInfo] -or $wmsApk.Extension -ine '.apk' -or $wmsApk.Length -le 0) {
    throw 'Select the signed Prod APK.'
}

$wmsIndex = Join-Path $PSScriptRoot 'mobile-download.html'
$wmsApkName = "wms-prod-$VersionCode.apk"
$wmsStage = "/config/.wms-mobile-$([Guid]::NewGuid().ToString('N'))"
$wmsManifestFile = [IO.Path]::GetTempFileName()
$wmsPublishFile = [IO.Path]::GetTempFileName()
$wmsEncoding = [Text.UTF8Encoding]::new($false)
$wmsStageCreated = $false

$wmsPublish = @'
set -eu
stage="$1"
version="$2"
apk="$3"
expected_hash="$4"
root=/config/wms-mobile
lock=/config/.wms-mobile-lock

mkdir "$lock" || { echo 'A mobile release is already being published.' >&2; exit 1; }
trap 'rmdir "$lock"' EXIT
mkdir -p "$root"

actual_hash=$(sha256sum "$stage/$apk")
[ "${actual_hash%% *}" = "$expected_hash" ] || { echo 'APK checksum mismatch.' >&2; exit 1; }

if [ -f "$root/release.json" ]; then
    current=$(sed -n 's/.*"versionCode":[[:space:]]*\([0-9][0-9]*\).*/\1/p' "$root/release.json")
    [ -n "$current" ] && [ "$version" -ge "$current" ] || { echo 'Use a higher version code.' >&2; exit 1; }
    if [ "$version" -eq "$current" ] && ! cmp -s "$stage/release.json" "$root/release.json"; then
        echo 'A different release already uses this version code.' >&2
        exit 1
    fi
fi

if [ -f "$root/$apk" ]; then
    cmp -s "$stage/$apk" "$root/$apk" || { echo 'A different APK already uses this version code.' >&2; exit 1; }
else
    mv "$stage/$apk" "$root/$apk"
fi
mv "$stage/index.html" "$root/index.html"
mv "$stage/release.json" "$root/release.json"
'@

try {
    $wmsHash = (Get-FileHash -LiteralPath $wmsApk.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $wmsRelease = [ordered]@{
        versionCode = $VersionCode
        versionName = $VersionName
        size = $wmsApk.Length
        sha256 = $wmsHash
    }
    [IO.File]::WriteAllText($wmsManifestFile, ($wmsRelease | ConvertTo-Json -Compress), $wmsEncoding)
    [IO.File]::WriteAllText($wmsPublishFile, $wmsPublish.Replace("`r`n", "`n") + "`n", $wmsEncoding)

    Invoke-WmsDocker exec $CaddyContainer mkdir $wmsStage
    $wmsStageCreated = $true
    Invoke-WmsDocker cp $wmsApk.FullName "${CaddyContainer}:$wmsStage/$wmsApkName"
    Invoke-WmsDocker cp $wmsIndex "${CaddyContainer}:$wmsStage/index.html"
    Invoke-WmsDocker cp $wmsManifestFile "${CaddyContainer}:$wmsStage/release.json"
    Invoke-WmsDocker cp $wmsPublishFile "${CaddyContainer}:$wmsStage/publish.sh"
    Invoke-WmsDocker exec $CaddyContainer sh "$wmsStage/publish.sh" $wmsStage $VersionCode $wmsApkName $wmsHash

    'Published: https://wms.dobroga.ru/mobile/'
    "APK: $wmsApkName"
    "SHA-256: $wmsHash"
} finally {
    if ($wmsStageCreated) {
        & docker exec $CaddyContainer rm -f "$wmsStage/$wmsApkName" "$wmsStage/index.html" "$wmsStage/release.json" "$wmsStage/publish.sh"
        & docker exec $CaddyContainer rmdir $wmsStage
    }
    Remove-Item -LiteralPath $wmsManifestFile, $wmsPublishFile -ErrorAction SilentlyContinue
}
