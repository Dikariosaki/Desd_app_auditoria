# Integration checks on disposable folders with real Robocopy and simulated IIS responses.
# Run with Windows PowerShell 5.1. No production folder, IIS service or network is used.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ProgressPreference = 'SilentlyContinue'
$deployScript = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\Deploy-IIS.ps1'))
$nativeRobocopy = (Get-Command robocopy.exe).Source
$checkRoot = Join-Path ([System.IO.Path]::GetTempPath()) "DESD-DeployChecks-$([guid]::NewGuid().ToString('N'))"
$originalTemp = $env:TEMP
$originalTmp = $env:TMP
New-Item -ItemType Directory -Path $checkRoot | Out-Null

function Check([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    Write-Host "PASS: $Message"
}

function Invoke-WebRequest {
    param($Uri, [switch]$UseBasicParsing, $TimeoutSec, $MaximumRedirection, $Headers)
    $context = $global:DeployCheckContext
    $offline = Join-Path $context.Api 'app_offline.htm'
    if ($context.Mode -eq 'wrong-health-service') {
        return [pscustomobject]@{ StatusCode = 200; Content = (@{ service = 'Other'; status = 'ok'; deploymentId = 'old-build' } | ConvertTo-Json) }
    }
    if ((Test-Path -LiteralPath $offline) -and $context.Mode -ne 'wrong-path') {
        return [pscustomobject]@{ StatusCode = 503; Content = [System.IO.File]::ReadAllText($offline) }
    }
    $id = if ($context.Mode -in @('wrong-path', 'stale-process', 'locked')) { 'old-build' }
        else { [System.IO.File]::ReadAllText((Join-Path $context.Api 'SeguimientoProduccion.Api.dll')).Trim() }
    return [pscustomobject]@{ StatusCode = 200; Content = (@{ service = 'SeguimientoProduccion.Api'; status = 'ok'; deploymentId = $id } | ConvertTo-Json) }
}

# Keep deployment checks isolated from IIS on the Windows runner executing them.
function iisreset {
    $global:LASTEXITCODE = 0
}

function robocopy {
    $arguments = @($args)
    $context = $global:DeployCheckContext
    if ($context.Mode -eq 'frontend-copy-failure' -and $arguments[1] -eq $context.Frontend -and $arguments[0] -like '*\frontend') {
        [System.IO.File]::WriteAllText((Join-Path $context.Frontend 'app.js'), 'partial-copy')
        $global:LASTEXITCODE = 8
        return
    }
    & $nativeRobocopy @arguments | Out-Null
    $global:LASTEXITCODE = $LASTEXITCODE
}

try {
    foreach ($mode in @('success', 'wrong-health-service', 'wrong-path', 'stale-process', 'frontend-copy-failure', 'existing-offline', 'locked')) {
        $caseRoot = Join-Path $checkRoot $mode
        $api = Join-Path $caseRoot 'api-live'
        $frontend = Join-Path $caseRoot 'frontend-live'
        $package = Join-Path $caseRoot 'package'
        $sourceApi = Join-Path $package 'api'
        $sourceFrontend = Join-Path $package 'frontend'
        $env:TEMP = Join-Path $caseRoot 'temp'
        $env:TMP = $env:TEMP
        New-Item -ItemType Directory -Path $api, $frontend, $sourceApi, $sourceFrontend, $env:TEMP | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $api 'logs'), (Join-Path $api 'legacy') | Out-Null
        [System.IO.File]::WriteAllText((Join-Path $api 'SeguimientoProduccion.Api.dll'), 'old-build')
        [System.IO.File]::WriteAllText((Join-Path $sourceApi 'SeguimientoProduccion.Api.dll'), 'new-build')
        # Identical sizes and timestamps must not leave old DLL bytes behind.
        (Get-Item -LiteralPath (Join-Path $sourceApi 'SeguimientoProduccion.Api.dll')).LastWriteTimeUtc = (Get-Item -LiteralPath (Join-Path $api 'SeguimientoProduccion.Api.dll')).LastWriteTimeUtc
        foreach ($file in @('SeguimientoProduccion.Api.deps.json', 'SeguimientoProduccion.Api.runtimeconfig.json')) {
            [System.IO.File]::WriteAllText((Join-Path $api $file), 'old-runtime')
            [System.IO.File]::WriteAllText((Join-Path $sourceApi $file), 'new-runtime')
        }
        $webConfig = '<configuration><system.webServer><aspNetCore processPath="dotnet" arguments=".\SeguimientoProduccion.Api.dll" /></system.webServer></configuration>'
        [System.IO.File]::WriteAllText((Join-Path $api 'web.config'), $webConfig)
        [System.IO.File]::WriteAllText((Join-Path $api 'legacy\web.config'), 'protected-nested-config')
        [System.IO.File]::WriteAllText((Join-Path $api 'legacy\obsolete.dll'), 'obsolete-near-config')
        [System.IO.File]::WriteAllText((Join-Path $api 'appsettings.Production.json'), 'server-settings')
        [System.IO.File]::WriteAllText((Join-Path $api 'logs\stdout.log'), 'support-data')
        [System.IO.File]::WriteAllText((Join-Path $api 'obsolete.dll'), 'obsolete')
        [System.IO.File]::WriteAllText((Join-Path $sourceApi 'web.config'), 'must-not-replace-server-config')
        [System.IO.File]::WriteAllText((Join-Path $frontend 'web.config'), 'frontend-server-config')
        [System.IO.File]::WriteAllText((Join-Path $frontend 'index.html'), 'old-index')
        [System.IO.File]::WriteAllText((Join-Path $frontend 'app.js'), 'old-js')
        [System.IO.File]::WriteAllText((Join-Path $frontend 'obsolete.js'), 'obsolete')
        [System.IO.File]::WriteAllText((Join-Path $sourceFrontend 'index.html'), 'new-index')
        [System.IO.File]::WriteAllText((Join-Path $sourceFrontend 'app.js'), 'new-js')
        @{
            schemaVersion = 1; releaseId = 'new-build'
            apiAssemblySha256 = (Get-FileHash -LiteralPath (Join-Path $sourceApi 'SeguimientoProduccion.Api.dll') -Algorithm SHA256).Hash
        } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $package 'release.json') -Encoding UTF8
        $zip = Join-Path $caseRoot 'release.zip'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::CreateFromDirectory($package, $zip)
        $global:DeployCheckContext = @{ Api = $api; Frontend = $frontend; Mode = $mode }
        $offline = Join-Path $api 'app_offline.htm'
        if ($mode -eq 'existing-offline') { [System.IO.File]::WriteAllText($offline, 'existing-maintenance') }
        $lock = $null
        if ($mode -eq 'locked') { $lock = [System.IO.File]::Open((Join-Path $api 'SeguimientoProduccion.Api.dll'), 'Open', 'Read', 'None') }
        $failure = $null
        try {
            & $deployScript -PackagePath $zip -ApiPath $api -FrontendPath $frontend -ApiHealthUrl 'http://iis-check.invalid/api/health' -TimeoutSeconds 1 *> (Join-Path $caseRoot 'deploy.log')
        }
        catch { $failure = $_ }
        finally { if ($lock) { $lock.Dispose() } }

        if ($mode -eq 'success') {
            if ($failure) { throw $failure }
            Check ([System.IO.File]::ReadAllText((Join-Path $api 'SeguimientoProduccion.Api.dll')) -eq 'new-build') 'DLL changes even with equal size and timestamp'
            Check ([System.IO.File]::ReadAllText((Join-Path $frontend 'index.html')) -eq 'new-index') 'frontend published after matching API identity'
            Check (-not (Test-Path -LiteralPath (Join-Path $api 'obsolete.dll')) -and -not (Test-Path -LiteralPath (Join-Path $frontend 'obsolete.js'))) 'obsolete files removed'
            Check (-not (Test-Path -LiteralPath (Join-Path $api 'legacy\obsolete.dll'))) 'stale files removed without deleting nested web.config folders'
        }
        else {
            Check ($null -ne $failure) "$mode fails instead of reporting success"
            Check ([System.IO.File]::ReadAllText((Join-Path $api 'SeguimientoProduccion.Api.dll')) -eq 'old-build') "$mode preserves or restores previous API"
            Check ([System.IO.File]::ReadAllText((Join-Path $frontend 'index.html')) -eq 'old-index' -and [System.IO.File]::ReadAllText((Join-Path $frontend 'app.js')) -eq 'old-js') "$mode preserves or restores previous frontend"
        }
        Check ([System.IO.File]::ReadAllText((Join-Path $api 'web.config')) -eq $webConfig -and [System.IO.File]::ReadAllText((Join-Path $api 'legacy\web.config')) -eq 'protected-nested-config') "$mode preserves root and nested web.config"
        Check ([System.IO.File]::ReadAllText((Join-Path $api 'appsettings.Production.json')) -eq 'server-settings' -and [System.IO.File]::ReadAllText((Join-Path $api 'logs\stdout.log')) -eq 'support-data') "$mode preserves settings and logs"
        if ($mode -eq 'existing-offline') {
            Check ([System.IO.File]::ReadAllText($offline) -eq 'existing-maintenance') 'pre-existing maintenance file is preserved'
        }
        else { Check (-not (Test-Path -LiteralPath $offline)) "$mode removes only this deployment's maintenance file after safe recovery" }
    }
}
finally {
    $env:TEMP = $originalTemp
    $env:TMP = $originalTmp
    Remove-Variable -Name DeployCheckContext -Scope Global -ErrorAction SilentlyContinue
    $allowedRoot = [System.IO.Path]::GetFullPath($originalTemp).TrimEnd('\') + '\'
    $resolvedRoot = [System.IO.Path]::GetFullPath($checkRoot)
    if (-not $resolvedRoot.StartsWith($allowedRoot, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $resolvedRoot) -notlike 'DESD-DeployChecks-*') {
        throw 'Unsafe test cleanup path.'
    }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
