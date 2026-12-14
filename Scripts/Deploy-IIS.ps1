param(
    [Parameter(Mandatory = $true)] [string] $PackagePath,
    [Parameter(Mandatory = $true)] [string] $ApiPath,
    [Parameter(Mandatory = $true)] [string] $FrontendPath,
    [Parameter(Mandatory = $true)] [string] $ApiHealthUrl,
    [ValidateRange(1, 600)] [int] $TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ProgressPreference = 'SilentlyContinue'

function Resolve-DeploymentPath([string] $Path, [string] $Name) {
    $drivePath = $Path -match '^[A-Za-z]:\\'
    $uncPath = $Path -match '^\\\\[^\\]+\\[^\\]+'
    if ([string]::IsNullOrWhiteSpace($Path) -or (-not $drivePath -and -not $uncPath)) {
        throw "$Name debe ser una ruta absoluta configurada en GitHub Actions Variables."
    }
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) {
        throw "No existe la carpeta de destino para ${Name}: $Path"
    }
    $resolved = (Resolve-Path -LiteralPath $Path).Path
    if ($resolved.TrimEnd('\') -eq [System.IO.Path]::GetPathRoot($resolved).TrimEnd('\')) {
        throw "$Name no puede apuntar a la raíz de una unidad."
    }
    return $resolved.TrimEnd('\')
}

function Copy-ReleaseFiles(
    [string] $Source,
    [string] $Destination,
    [string] $Name,
    [string[]] $AdditionalExcludes = @(),
    [string[]] $ExcludedSourceDirectories = @(),
    [string[]] $ExcludedDestinationDirectories = @()) {
    # Copy first, verify hashes, then remove stale files one by one. Robocopy /MIR
    # can remove a directory that contains an excluded server-local web.config.
    $sourceExclusions = @($ExcludedSourceDirectories)
    foreach ($excludedDestination in $ExcludedDestinationDirectories) {
        $destinationRoot = $Destination.TrimEnd('\') + '\'
        $excludedFullPath = [System.IO.Path]::GetFullPath($excludedDestination).TrimEnd('\')
        if ($excludedFullPath.StartsWith($destinationRoot, [StringComparison]::OrdinalIgnoreCase)) {
            $relativePath = $excludedFullPath.Substring($destinationRoot.Length)
            $matchingSource = Join-Path $Source $relativePath
            if (Test-Path -LiteralPath $matchingSource -PathType Container) { $sourceExclusions += $matchingSource }
        }
    }
    $arguments = @(
        $Source, $Destination, '/E', '/COPY:DAT', '/DCOPY:DAT', '/IS', '/IT', '/XJ', '/R:5', '/W:2', '/NP',
        '/XF', 'web.config', 'appsettings.json', 'appsettings.*.json', 'app_offline.htm'
    ) + $AdditionalExcludes
    if ($sourceExclusions.Count -gt 0) {
        $arguments += '/XD'
        $arguments += $sourceExclusions
    }
    & robocopy @arguments
    $copyCode = $LASTEXITCODE
    $global:LASTEXITCODE = 0
    if ($copyCode -ge 8) {
        throw "Falló la copia de $Name con código de Robocopy $copyCode."
    }
    Remove-StaleReleaseFiles $Source $Destination $ExcludedSourceDirectories $ExcludedDestinationDirectories
}

function Get-ApiPersistentDirectories([string] $ApiDestination) {
    # Los logs de stdout pertenecen al servidor.
    return @(Join-Path $ApiDestination 'logs')
}

function Test-WithinDirectories([string] $Path, [string[]] $Directories) {
    foreach ($directory in $Directories) {
        $root = [System.IO.Path]::GetFullPath($directory).TrimEnd('\')
        $fullPath = [System.IO.Path]::GetFullPath($Path)
        if ($fullPath.Equals($root, [StringComparison]::OrdinalIgnoreCase) -or $fullPath.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}

function Remove-StaleReleaseFiles([string] $Source, [string] $Destination, [string[]] $ExcludedSourceDirectories = @(), [string[]] $ExcludedDestinationDirectories = @()) {
    $sourceFiles = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-ManagedFiles $Source $ExcludedSourceDirectories) { [void]$sourceFiles.Add($file.FullName.Substring($Source.TrimEnd('\').Length + 1)) }
    foreach ($file in Get-ManagedFiles $Destination $ExcludedDestinationDirectories) {
        $relative = $file.FullName.Substring($Destination.TrimEnd('\').Length + 1)
        if (-not $sourceFiles.Contains($relative)) { Remove-Item -LiteralPath $file.FullName -Force }
    }
    # Remove empty directories only. A directory containing a protected web.config
    # or settings file stays in place while unrelated stale files are removed.
    $directories = @()
    $pending = [System.Collections.Generic.Stack[string]]::new()
    $pending.Push($Destination)
    while ($pending.Count -gt 0) {
        $parent = $pending.Pop()
        foreach ($child in Get-ChildItem -LiteralPath $parent -Directory -Force) {
            if ((Test-WithinDirectories $child.FullName $ExcludedDestinationDirectories) -or ($child.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { continue }
            $directories += $child
            $pending.Push($child.FullName)
        }
    }
    $directories = @($directories | Sort-Object { $_.FullName.Length } -Descending)
    foreach ($directory in $directories) {
        if ((Test-WithinDirectories $directory.FullName $ExcludedDestinationDirectories) -or ($directory.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) { continue }
        if (@(Get-ChildItem -LiteralPath $directory.FullName -Force).Count -eq 0) { Remove-Item -LiteralPath $directory.FullName -Force }
    }
}

function Test-DeploymentWriteAccess([string] $Path, [string] $Name) {
    $probePath = Join-Path $Path ".deploy-write-check-$([guid]::NewGuid().ToString('N')).tmp"
    try {
        $stream = [System.IO.File]::Open(
            $probePath,
            [System.IO.FileMode]::CreateNew,
            [System.IO.FileAccess]::Write,
            [System.IO.FileShare]::None)
        $stream.Dispose()
        Remove-Item -LiteralPath $probePath -Force
    }
    catch {
        Remove-Item -LiteralPath $probePath -Force -ErrorAction SilentlyContinue
        throw "El servicio del runner no puede crear y borrar archivos en ${Name}: $Path. Dale permisos Modificar sobre esa carpeta. Detalle: $($_.Exception.Message)"
    }
}

function Publish-FrontendIndexLast([string] $Source, [string] $Destination) {
    $sourceIndex = Join-Path $Source 'index.html'
    $destinationIndex = Join-Path $Destination 'index.html'
    if (-not (Test-Path -LiteralPath $sourceIndex -PathType Leaf)) {
        throw "No se encontró index.html en el frontend compilado: $sourceIndex"
    }

    $stagedIndex = Join-Path $Destination "index.html.deploying-$([guid]::NewGuid().ToString('N'))"
    $backupIndex = Join-Path $Destination "index.html.previous-$([guid]::NewGuid().ToString('N'))"
    Copy-Item -LiteralPath $sourceIndex -Destination $stagedIndex -Force
    try {
        if (-not (Test-Path -LiteralPath $destinationIndex -PathType Leaf)) {
            [System.IO.File]::Move($stagedIndex, $destinationIndex)
            return
        }

        for ($attempt = 1; $attempt -le 5; $attempt++) {
            try {
                [System.IO.File]::Replace($stagedIndex, $destinationIndex, $backupIndex)
                return
            }
            catch {
                if ($attempt -eq 5) { throw }
                Start-Sleep -Seconds 2
            }
        }
    }
    finally {
        Remove-Item -LiteralPath $stagedIndex -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $backupIndex -Force -ErrorAction SilentlyContinue
    }
}

function Get-ManagedFiles([string] $Root, [string[]] $ExcludedDirectories = @()) {
    foreach ($item in Get-ChildItem -LiteralPath $Root -Force) {
        $excluded = $false
        foreach ($directory in $ExcludedDirectories) {
            if ($item.FullName.Equals($directory, [StringComparison]::OrdinalIgnoreCase)) { $excluded = $true; break }
        }
        if ($excluded) { continue }
        if ($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) {
            throw "No se puede desplegar sobre un enlace o junction: $($item.FullName)"
        }
        if ($item.PSIsContainer) {
            Get-ManagedFiles $item.FullName $ExcludedDirectories
        }
        elseif ($item.Name -notin @('web.config', 'appsettings.json', 'app_offline.htm') -and $item.Name -notlike 'appsettings.*.json') {
            $item
        }
    }
}

function Assert-ReleaseFiles([string] $Source, [string] $Destination, [string[]] $ExcludedSourceDirectories = @(), [string[]] $ExcludedDestinationDirectories = @(), [string[]] $ExcludedFiles = @()) {
    $count = 0
    foreach ($file in Get-ManagedFiles $Source $ExcludedSourceDirectories) {
        if ($file.Name -in $ExcludedFiles) { continue }
        $relative = $file.FullName.Substring($Source.TrimEnd('\').Length + 1)
        $target = Join-Path $Destination $relative
        if (Test-WithinDirectories $target $ExcludedDestinationDirectories) { continue }
        $found = $false
        for ($attempt = 1; $attempt -le 5; $attempt++) {
            if (Test-Path -LiteralPath $target -PathType Leaf) {
                $found = $true
                break
            }
            Start-Sleep -Milliseconds 500
        }
        if (-not $found) {
            $parentDir = Split-Path -Parent $target
            $parentExists = Test-Path -LiteralPath $parentDir
            $parentFiles = if ($parentExists) { (Get-ChildItem -LiteralPath $parentDir | Select-Object -ExpandProperty Name) -join ', ' } else { 'NO EXISTE' }
            throw "No se copió el archivo requerido: $target (Carpeta contenedora: $parentDir; Existe: $parentExists; Contenido: [$parentFiles])"
        }
        $expected = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        $actual = $null
        for ($attempt = 1; $attempt -le 5; $attempt++) {
            try {
                $actual = (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash
                break
            }
            catch {
                if ($attempt -eq 5) { throw }
                Start-Sleep -Milliseconds 500
            }
        }
        if ($actual -ne $expected) { throw "El contenido publicado no coincide con el paquete: $target" }
        $count++
    }
    Write-Host "SHA256 verificado: $count archivos en $Destination"
}

function Assert-ApiEntryPoint([string] $Destination) {
    $configFile = Join-Path $Destination 'web.config'
    if (-not (Test-Path -LiteralPath $configFile -PathType Leaf)) { throw 'Falta web.config en la carpeta de la API. Revisa IIS_API_PATH.' }
    [xml]$config = Get-Content -LiteralPath $configFile -Raw
    $nodes = @($config.SelectNodes('//system.webServer/aspNetCore'))
    if ($nodes.Count -ne 1) { throw 'El web.config de IIS_API_PATH no identifica una aplicación ASP.NET Core.' }
    $processPath = $nodes[0].GetAttribute('processPath')
    if ([System.IO.Path]::GetFileName($processPath) -in @('dotnet', 'dotnet.exe')) {
        $arguments = $nodes[0].GetAttribute('arguments')
        if ($arguments -notmatch '^\s*(?:"([^"]+\.dll)"|(\S+\.dll))(?:\s|$)') {
            throw 'No se pudo identificar la DLL que inicia web.config. Revisa la configuración actual de IIS.'
        }
        $entry = if ($Matches[1]) { $Matches[1] } else { $Matches[2] }
        $expected = Join-Path $Destination 'SeguimientoProduccion.Api.dll'
    }
    else {
        $entry = $processPath
        $expected = Join-Path $Destination 'SeguimientoProduccion.Api.exe'
    }
    if (-not [System.IO.Path]::IsPathRooted($entry)) { $entry = Join-Path $Destination $entry }
    if (-not [System.IO.Path]::GetFullPath($entry).Equals($expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'web.config inicia una API ubicada fuera de IIS_API_PATH o con otro nombre. Corrige la ruta de despliegue; no se modificó web.config.'
    }
}

function Get-ApiResponse([string] $Url) {
    $uri = [System.UriBuilder]::new($Url)
    $query = $uri.Query.TrimStart('?')
    $uri.Query = ($query + '&deployCheck=' + [guid]::NewGuid().ToString('N')).TrimStart('&')
    try {
        $response = Invoke-WebRequest -Uri $uri.Uri.AbsoluteUri -UseBasicParsing -TimeoutSec 10 -MaximumRedirection 0 -Headers @{ 'Cache-Control' = 'no-cache, no-store' }
        return [pscustomobject]@{ Status = [int]$response.StatusCode; Body = [string]$response.Content }
    }
    catch {
        # Windows PowerShell throws on ANCM's maintenance response (HTTP 503).
        $response = if ($_.Exception.PSObject.Properties['Response']) { $_.Exception.Response } else { $null }
        if ($null -ne $response) {
            $body = ''
            if ($response.PSObject.Methods['GetResponseStream']) {
                $reader = [System.IO.StreamReader]::new($response.GetResponseStream())
                try { $body = $reader.ReadToEnd() } finally { $reader.Dispose() }
            }
            elseif ($response.Content) { $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() }
            return [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $body }
        }
        return [pscustomobject]@{ Status = 0; Body = $_.Exception.Message }
    }
}

function Invoke-IisReset(
    [ValidateSet('Stop', 'Start')] [string] $Action,
    [switch] $AllowAccessDeniedFallback) {
    if (-not (Get-Command iisreset -ErrorAction SilentlyContinue)) {
        throw 'No se encontró iisreset.exe. El runner debe ejecutarse en Windows Server con IIS instalado.'
    }

    if ($Action -eq 'Stop') {
        Write-Host 'Deteniendo todos los sitios IIS con iisreset /stop /noforce.'
        & iisreset /stop /noforce
    }
    else {
        Write-Host 'Iniciando todos los sitios IIS después de la copia.'
        & iisreset /start
    }

    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        if ($Action -eq 'Stop' -and $AllowAccessDeniedFallback -and $exitCode -eq 5) {
            Write-Warning 'El runner no tiene permiso para detener todo IIS; se usará app_offline.htm para detener únicamente la API.'
            return $false
        }
        $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        throw "iisreset /$($Action.ToLowerInvariant()) falló con código $exitCode para $identity. El servicio del runner necesita permisos de administrador local para controlar IIS. No se continuará con la copia."
    }
    return $true
}

function Wait-ApiOffline([string] $Url, [string] $Marker) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $response = Get-ApiResponse $Url
        if ($response.Body.Contains($Marker) -or $response.Status -eq 503) {
            Write-Host 'La URL de salud validada confirmó que la API está offline.'
            return
        }
        # The health URL was verified as this API immediately before placing
        # app_offline.htm. IIS custom errors or a reverse proxy may replace its
        # body while preserving ANCM's expected 503 status, hiding our marker.
        if ($response.Status -eq 503) {
            Write-Host 'IIS devolvió HTTP 503 desde la URL de salud previamente validada; se continuará con la comprobación de liberación de archivos.'
            return
        }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "La API no quedó offline (HTTP $($response.Status)); no se copiarán los archivos."
}

function Wait-ApiFilesReleased([string] $Destination, [string[]] $ExcludedDirectories) {
    $files = @(Get-ManagedFiles $Destination $ExcludedDirectories | Where-Object { $_.Extension -in @('.dll', '.exe') })
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        $locked = $null
        foreach ($file in $files) {
            try {
                $stream = [System.IO.File]::Open($file.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
                $stream.Dispose()
            }
            catch { $locked = $file.FullName; break }
        }
        if ($null -eq $locked) { Write-Host 'Las DLL y ejecutables están liberados para la copia.'; return }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "IIS no liberó el archivo o el runner no tiene permiso para modificarlo: $locked"
}

function Wait-ApiVersion([string] $Url, [string] $ExpectedId) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $observed = 'sin respuesta válida'
    do {
        $response = Get-ApiResponse $Url
        if ($response.Status -eq 200) {
            try {
                $health = $response.Body | ConvertFrom-Json
                if ($health.PSObject.Properties['deploymentId']) { $observed = [string]$health.deploymentId }
                if ($health.service -eq 'SeguimientoProduccion.Api' -and $health.status -eq 'ok' -and $health.PSObject.Properties['deploymentId'] -and $health.deploymentId -eq $ExpectedId) {
                    Write-Host "API ejecutando la compilación esperada: $ExpectedId"
                    return
                }
            }
            catch { $observed = 'respuesta sin identificador de compilación' }
        }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "La API no está ejecutando la compilación $ExpectedId. Recibido: $observed (HTTP $($response.Status)). Revisa ruta IIS, pool, Hosting Bundle y logs de inicio."
}

$healthUri = $null
if (-not [Uri]::TryCreate($ApiHealthUrl, [UriKind]::Absolute, [ref]$healthUri) -or $healthUri.Scheme -notin @('http', 'https') -or $healthUri.UserInfo) {
    throw 'ApiHealthUrl debe ser una URL HTTP(S) absoluta, sin credenciales, accesible desde el runner.'
}
$resolvedPackagePath = (Resolve-Path -LiteralPath $PackagePath).Path
$tempRoot = if ($env:RUNNER_TEMP -and (Test-Path -LiteralPath $env:RUNNER_TEMP)) { $env:RUNNER_TEMP } else { [System.IO.Path]::GetTempPath() }
$deploymentTemp = Join-Path $tempRoot "DESD-IIS-$([guid]::NewGuid().ToString('N'))"
$preserveTemp = $false
New-Item -ItemType Directory -Force -Path $deploymentTemp | Out-Null
try {
    Expand-Archive -LiteralPath $resolvedPackagePath -DestinationPath $deploymentTemp
    $packageRoot = $deploymentTemp
    $apiSource = Join-Path $packageRoot 'api'
    $frontendSource = Join-Path $packageRoot 'frontend'
    $apiDestination = Resolve-DeploymentPath $ApiPath 'IIS_API_PATH'
    $frontendDestination = Resolve-DeploymentPath $FrontendPath 'IIS_FRONTEND_PATH'

    foreach ($source in @($apiSource, $frontendSource)) {
        if (-not (Test-Path -LiteralPath $source -PathType Container)) {
            throw "El paquete no contiene la carpeta requerida: $source"
        }
    }

    if ($apiDestination -eq $frontendDestination -or
        $apiDestination.StartsWith("$frontendDestination\", [StringComparison]::OrdinalIgnoreCase) -or
        $frontendDestination.StartsWith("$apiDestination\", [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Las rutas IIS de API y frontend deben ser carpetas separadas.'
    }

    foreach ($required in @('api\SeguimientoProduccion.Api.dll', 'api\SeguimientoProduccion.Api.deps.json', 'api\SeguimientoProduccion.Api.runtimeconfig.json', 'frontend\index.html', 'release.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $packageRoot $required) -PathType Leaf)) { throw "El paquete está incompleto: falta $required" }
    }
    $release = Get-Content -LiteralPath (Join-Path $packageRoot 'release.json') -Raw | ConvertFrom-Json
    if ($release.schemaVersion -ne 1 -or $release.releaseId -notmatch '^[A-Za-z0-9_.-]{1,128}$') { throw 'El manifiesto de la publicación no es válido.' }
    $apiHash = (Get-FileHash -LiteralPath (Join-Path $apiSource 'SeguimientoProduccion.Api.dll') -Algorithm SHA256).Hash
    if ($apiHash -ne $release.apiAssemblySha256) { throw 'La DLL del paquete no coincide con su manifiesto.' }
    Assert-ApiEntryPoint $apiDestination
    if (-not (Test-Path -LiteralPath (Join-Path $apiDestination 'SeguimientoProduccion.Api.dll') -PathType Leaf) -or
        -not (Test-Path -LiteralPath (Join-Path $frontendDestination 'index.html') -PathType Leaf)) {
        throw 'Se requiere una publicación existente de API y frontend para respaldarla antes de actualizar. Revisa las rutas IIS.'
    }
    Write-Host "Runner: $([System.Security.Principal.WindowsIdentity]::GetCurrent().Name)"
    Write-Host "Publicación: $($release.releaseId); SHA256 API: $apiHash"
    Write-Host "Destino API: $apiDestination; destino frontend: $frontendDestination"
    Write-Host "Comprobación HTTP: $ApiHealthUrl"

    # Validate both targets before taking the API offline or mirroring files.
    Test-DeploymentWriteAccess $apiDestination 'IIS_API_PATH'
    Test-DeploymentWriteAccess $frontendDestination 'IIS_FRONTEND_PATH'

    $offlineFile = Join-Path $apiDestination 'app_offline.htm'
    if (Test-Path -LiteralPath $offlineFile) { throw 'La API ya tiene app_offline.htm. Resuelve ese mantenimiento antes de iniciar otro despliegue.' }
    $apiPersistentDirectories = Get-ApiPersistentDirectories $apiDestination
    $apiExcludedDirectories = @($apiPersistentDirectories)
    $frontendExcludedDirectories = @()
    # Enumerating both trees rejects links/junctions before any mirroring or deletion.
    @(Get-ManagedFiles $apiDestination $apiPersistentDirectories) | Out-Null
    @(Get-ManagedFiles $frontendDestination) | Out-Null
    $backupApi = Join-Path $deploymentTemp 'backup-api'
    $backupFrontend = Join-Path $deploymentTemp 'backup-frontend'
    New-Item -ItemType Directory -Path $backupApi, $backupFrontend | Out-Null
    $apiChanged = $false
    $frontendChanged = $false
    $iisStopped = $false
    $iisStopAttempted = $false
    $useAppOffline = $false
    $ownsOffline = $false
    $offlineMarker = "DESD-DEPLOY-$([guid]::NewGuid().ToString('N'))"
    $previousId = $null
    $before = Get-ApiResponse $ApiHealthUrl
    if ($before.Status -ne 200) { throw "La API no responde antes del despliegue (HTTP $($before.Status)). No se modificó ninguna carpeta." }
    try { $beforeHealth = $before.Body | ConvertFrom-Json }
    catch { throw 'La URL de salud no devolvió JSON de la API. Revisa IIS_API_HEALTH_URL antes del despliegue.' }
    # La primera publicación manual puede no informar 'service' todavía.
    $service = if ($beforeHealth.PSObject.Properties['service']) { $beforeHealth.service } else { 'SeguimientoProduccion.Api' }
    if ($service -ne 'SeguimientoProduccion.Api' -or $beforeHealth.status -ne 'ok') {
        throw 'La URL de salud responde, pero no identifica la API de DESD. Revisa IIS_API_HEALTH_URL; no se modificó ninguna carpeta.'
    }
    if ($beforeHealth.PSObject.Properties['deploymentId']) { $previousId = [string]$beforeHealth.deploymentId }

    # Back up both published trees before stopping IIS or the API application.
    Copy-ReleaseFiles -Source $apiDestination -Destination $backupApi -Name 'respaldo API' -ExcludedSourceDirectories $apiExcludedDirectories
    Assert-ReleaseFiles $apiDestination $backupApi $apiExcludedDirectories
    Copy-ReleaseFiles -Source $frontendDestination -Destination $backupFrontend -Name 'respaldo frontend'
    Assert-ReleaseFiles $frontendDestination $backupFrontend

    try {
        $iisStopAttempted = $true
        if (Invoke-IisReset Stop -AllowAccessDeniedFallback) {
            $iisStopped = $true
        }
        else {
            $useAppOffline = $true
            $iisStopAttempted = $false
            Set-Content -LiteralPath $offlineFile -Value "Despliegue en curso. $offlineMarker" -Encoding UTF8
            $ownsOffline = $true
            Wait-ApiOffline $ApiHealthUrl $offlineMarker
        }
        Wait-ApiFilesReleased $apiDestination $apiPersistentDirectories

        $apiChanged = $true
        Copy-ReleaseFiles -Source $apiSource -Destination $apiDestination -Name 'API' `
            -ExcludedDestinationDirectories $apiExcludedDirectories
        Assert-ReleaseFiles $apiSource $apiDestination @() $apiExcludedDirectories

        if ($useAppOffline) {
            Remove-Item -LiteralPath $offlineFile -Force
            $ownsOffline = $false
            Wait-ApiVersion $ApiHealthUrl $release.releaseId
        }

        $frontendChanged = $true
        Copy-ReleaseFiles $frontendSource $frontendDestination 'frontend' @('index.html') @() $frontendExcludedDirectories
        Assert-ReleaseFiles $frontendSource $frontendDestination @() $frontendExcludedDirectories @('index.html')
        Publish-FrontendIndexLast $frontendSource $frontendDestination
        Assert-ReleaseFiles $frontendSource $frontendDestination @() $frontendExcludedDirectories

        if ($iisStopped) {
            Invoke-IisReset Start
            $iisStopped = $false
        }
        Wait-ApiVersion $ApiHealthUrl $release.releaseId
    }
    catch {
        $deploymentError = $_
        if ($apiChanged) {
            Write-Warning "Falló el despliegue; se restaurará la publicación anterior. $($deploymentError.Exception.Message)"
            try {
                if (-not $useAppOffline) {
                    if (Invoke-IisReset Stop -AllowAccessDeniedFallback) {
                        $iisStopped = $true
                    }
                    else {
                        $useAppOffline = $true
                    }
                }
                if ($useAppOffline) {
                    Set-Content -LiteralPath $offlineFile -Value "Restauración en curso. $offlineMarker" -Encoding UTF8
                    $ownsOffline = $true
                    Wait-ApiOffline $ApiHealthUrl $offlineMarker
                }
                Wait-ApiFilesReleased $apiDestination $apiPersistentDirectories
                Copy-ReleaseFiles -Source $backupApi -Destination $apiDestination -Name 'restauración API' -ExcludedDestinationDirectories $apiExcludedDirectories
                Assert-ReleaseFiles $backupApi $apiDestination @() $apiExcludedDirectories
                if ($frontendChanged) {
                    Copy-ReleaseFiles $backupFrontend $frontendDestination 'restauración frontend' @('index.html') @() $frontendExcludedDirectories
                    Publish-FrontendIndexLast $backupFrontend $frontendDestination
                    Assert-ReleaseFiles $backupFrontend $frontendDestination @() $frontendExcludedDirectories
                }
                if ($useAppOffline) {
                    Remove-Item -LiteralPath $offlineFile -Force
                    $ownsOffline = $false
                }
                else {
                    Invoke-IisReset Start
                    $iisStopped = $false
                }
                if ($previousId) { Wait-ApiVersion $ApiHealthUrl $previousId }
                Write-Warning 'Archivos anteriores restaurados. El despliegue queda fallido para que se revise su causa.'
            }
            catch {
                $preserveTemp = $true
                if ($useAppOffline -and -not (Test-Path -LiteralPath $offlineFile)) {
                    Set-Content -LiteralPath $offlineFile -Value "Mantenimiento: restauración pendiente. $offlineMarker" -Encoding UTF8 -ErrorAction Continue
                }
                throw "Falló el despliegue: $($deploymentError.Exception.Message). También falló la restauración: $($_.Exception.Message). Respaldos conservados en $deploymentTemp. IIS detenido: $iisStopped; API offline: $useAppOffline."
            }
        }
        elseif ($ownsOffline -and (Test-Path -LiteralPath $offlineFile)) {
            Remove-Item -LiteralPath $offlineFile -Force
            $ownsOffline = $false
        }
        elseif ($iisStopped -or $iisStopAttempted) {
            try {
                Invoke-IisReset Start
                $iisStopped = $false
            }
            catch {
                $preserveTemp = $true
                throw "El despliegue falló antes de modificar archivos y tampoco pudo iniciar IIS: $($_.Exception.Message)."
            }
        }
        throw $deploymentError
    }
    Write-Host "Despliegue $($release.releaseId) verificado: API en ejecución y archivos de frontend coinciden. Se conservaron web.config y configuraciones locales." -ForegroundColor Green
}
finally {
    $tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    $resolvedTemp = [System.IO.Path]::GetFullPath($deploymentTemp)
    if (-not $preserveTemp -and $resolvedTemp.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $resolvedTemp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Robocopy uses codes 0-7 for successful copies and non-fatal differences.
# Clear its non-zero success code so GitHub Actions treats this script as successful.
$global:LASTEXITCODE = 0
