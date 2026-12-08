param(
    [string]$Registry = "192.168.1.55:5000",
    [string]$Tag = (Get-Date -Format "yyyy-MM-dd_HH-mm")
)

$ErrorActionPreference = "Stop"

function Assert-ExitCode([int]$ExitCode, [string]$Step) {
    if ($ExitCode -ne 0) {
        throw "$Step failed with exit code $ExitCode."
    }
}

function Publish-ApplicationContainer([string]$Project, [string]$Repository) {
    # A downgrade can leave a newer dependency DLL in an existing publish directory.
    $publishPath = Join-Path ([IO.Path]::GetTempPath()) "$Repository-$([Guid]::NewGuid().ToString('N'))"
    $publishDirectory = New-Item -ItemType Directory -Path $publishPath
    try {
        dotnet publish $Project `
          -c Release `
          --os linux `
          --arch x64 `
          --output $publishDirectory.FullName `
          /t:PublishContainer `
          "-p:ContainerRepository=$Repository" `
          "-p:ContainerImageTag=$Tag" `
          "-p:LocalRegistry=Docker"
        Assert-ExitCode $LASTEXITCODE "$Repository container publish"
    }
    finally {
        $stagingDirectory = Get-Item -LiteralPath $publishDirectory.FullName -ErrorAction SilentlyContinue
        if ($stagingDirectory -and $stagingDirectory.FullName -eq $publishDirectory.FullName -and
            -not ($stagingDirectory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $stagingDirectory.FullName -Recurse -Force
        }
    }
}

Publish-ApplicationContainer .\Wms.WebApi\Wms.WebApi.csproj wms-webapi
Publish-ApplicationContainer .\Wms.WebApp\Wms.WebApp.csproj wms-webapp

docker tag wms-webapi:$Tag $Registry/wms-webapi:$Tag
Assert-ExitCode $LASTEXITCODE "WebApi image tag"
docker tag wms-webapp:$Tag $Registry/wms-webapp:$Tag
Assert-ExitCode $LASTEXITCODE "WebApp image tag"

docker push $Registry/wms-webapi:$Tag
Assert-ExitCode $LASTEXITCODE "WebApi image push"
docker push $Registry/wms-webapp:$Tag
Assert-ExitCode $LASTEXITCODE "WebApp image push"

Write-Host ""
Write-Host "Published:"
Write-Host "$Registry/wms-webapi:$Tag"
Write-Host "$Registry/wms-webapp:$Tag"
Write-Host ""
Write-Host "Set WMS_TAG=$Tag in the target environment file"
