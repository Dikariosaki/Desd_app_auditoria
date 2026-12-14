# Genera artifacts/DESD-release-<fecha>.zip con la API publicada (api/) y el sitio Angular (frontend/).
param(
    [string] $FrontendBaseHref = '/DESDWEB/',   # aplicacion IIS del frontend; la URL de la API va en environment.production.ts
    [string] $ArtifactPath,                     # por defecto artifacts/DESD-release-<fecha>.zip
    [string] $ReleaseId,                        # identifica la compilacion en /api/health
    [switch] $SkipInstall
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not $FrontendBaseHref.StartsWith('/') -or -not $FrontendBaseHref.EndsWith('/')) {
    throw 'FrontendBaseHref debe comenzar y terminar con /, por ejemplo /DESDWEB/.'
}

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$frontend = Join-Path $root 'frontend'
$apiProject = Join-Path $root 'backend/src/SeguimientoProduccion.Api/SeguimientoProduccion.Api.csproj'
$artifacts = Join-Path $root 'artifacts'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path ([IO.Path]::GetTempPath()) "DESD-release-$stamp"
$apiOut = Join-Path $work 'api'
$webOut = Join-Path $work 'frontend'
if (-not $ReleaseId) { $ReleaseId = "local-$stamp" }
if ($ReleaseId -notmatch '^[A-Za-z0-9_.-]{1,128}$') { throw 'ReleaseId contiene caracteres no validos.' }
if (-not $ArtifactPath) { $ArtifactPath = "artifacts/DESD-release-$stamp.zip" }
$zip = if ([IO.Path]::IsPathRooted($ArtifactPath)) { $ArtifactPath } else { Join-Path $root $ArtifactPath }

try {
    New-Item -ItemType Directory -Force -Path $apiOut, $webOut, $artifacts | Out-Null

    Write-Host 'Publicando API .NET (Release)...'
    dotnet publish $apiProject -c Release -o $apiOut -p:EnableSourceLink=false -p:EnableSourceControlManagerQueries=false "-p:DeploymentId=$ReleaseId"
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish fallo ($LASTEXITCODE)." }

    if (-not $SkipInstall) {
        Write-Host 'Instalando dependencias del frontend...'
        npm ci --prefix $frontend
        if ($LASTEXITCODE -ne 0) { throw "npm ci fallo ($LASTEXITCODE)." }
    }

    Write-Host 'Compilando Angular (produccion)...'
    npm run build --prefix $frontend -- --configuration production --base-href $FrontendBaseHref
    if ($LASTEXITCODE -ne 0) { throw "La compilacion del frontend fallo ($LASTEXITCODE)." }
    Copy-Item -Path (Join-Path $frontend 'dist/frontend/browser/*') -Destination $webOut -Recurse -Force

    # La configuracion y los secretos viven en el servidor: no van en el paquete.
    Get-ChildItem -LiteralPath $apiOut -Filter 'appsettings*.json' -File | Remove-Item -Force

    if (-not (Test-Path (Join-Path $apiOut 'SeguimientoProduccion.Api.dll'))) { throw 'Falta la DLL de la API.' }
    if (-not (Test-Path (Join-Path $webOut 'index.html'))) { throw 'Falta index.html.' }
    if (-not (Test-Path (Join-Path $webOut 'web.config'))) { throw 'Falta el web.config del frontend.' }

    @{
        schemaVersion = 1
        releaseId = $ReleaseId
        apiAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $apiOut 'SeguimientoProduccion.Api.dll') -Algorithm SHA256).Hash
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $work 'release.json') -Encoding UTF8

    Compress-Archive -Path (Join-Path $work '*') -DestinationPath $zip -CompressionLevel Optimal
    Write-Host "Paquete generado: $zip" -ForegroundColor Green
}
finally {
    if (Test-Path $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
