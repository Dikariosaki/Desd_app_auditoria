# Restablece la contrasena de los digitalizadores a "digitalizador" + cedula.
# Sin parametros solo muestra las cuentas (no cambia nada). Con -Aplicar guarda los cambios.
# No toca lideres, administradores ni cuentas sin rol en una empresa.
param([switch]$Aplicar)
$ErrorActionPreference = 'Stop'

$raiz = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$e = @{}
Get-Content (Join-Path $raiz '.env') | Where-Object { $_ -match '^\s*([^#=]+)=(.*)$' } |
    ForEach-Object { $e[$matches[1].Trim()] = $matches[2].Trim().Trim('"') }

$b = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
$b['Data Source'] = "$($e.DATABASE_SERVER),$($e.DATABASE_PORT)"
$b['Initial Catalog'] = 'Desd_app'
$b['User ID'] = $e.DATABASE_USER
$b['Password'] = $e.DATABASE_PASSWORD
$b['TrustServerCertificate'] = $true

# Misma libreria de cifrado que usa la API (la trae "dotnet restore").
Add-Type -Path "$HOME\.nuget\packages\bcrypt.net-next\4.0.3\lib\net35\BCrypt.Net-Next.dll"

$c = New-Object System.Data.SqlClient.SqlConnection $b.ConnectionString
$c.Open()
try {
    $k = $c.CreateCommand()
    $k.CommandText = @"
SELECT u.id, u.username FROM dbo.[user] u
WHERE u.is_super_admin = 0 AND u.is_admin = 0
  AND EXISTS (SELECT 1 FROM dbo.empresa_usuario m WHERE m.user_id = u.id AND m.role = 'user')
  AND NOT EXISTS (SELECT 1 FROM dbo.empresa_usuario m WHERE m.user_id = u.id AND m.role <> 'user')
ORDER BY u.username
"@
    $t = New-Object System.Data.DataTable
    [void](New-Object System.Data.SqlClient.SqlDataAdapter $k).Fill($t)

    $cuentas = @($t.Rows | Where-Object { $_.username -match '^\d+$' })
    $omitidas = @($t.Rows | Where-Object { $_.username -notmatch '^\d+$' })
    "Cuentas a restablecer: $($cuentas.Count)"
    if ($omitidas.Count) { "Omitidas (el usuario no es una cedula): $(($omitidas | ForEach-Object { $_.username }) -join ', ')" }

    if (-not $Aplicar) {
        "SIMULACION: no se cambio nada. Ejecuta de nuevo con -Aplicar para guardar."
        return
    }

    # Respaldo de las claves cifradas actuales, fuera del repositorio, para poder deshacer.
    $k.CommandText = 'SELECT id, password FROM dbo.[user]'
    $previas = New-Object System.Data.DataTable
    [void](New-Object System.Data.SqlClient.SqlDataAdapter $k).Fill($previas)
    $ids = @($cuentas | ForEach-Object { $_.id })
    $respaldo = Join-Path $HOME "respaldo_claves_$(Get-Date -Format yyyyMMdd_HHmmss).sql"
    $previas.Rows | Where-Object { $ids -contains $_.id } |
        ForEach-Object { "UPDATE dbo.[user] SET password = '$($_.password)' WHERE id = $($_.id);" } |
        Set-Content -Path $respaldo -Encoding utf8
    "Respaldo para deshacer: $respaldo"

    $tx = $c.BeginTransaction()
    $hechas = 0
    foreach ($cuenta in $cuentas) {
        $u = $c.CreateCommand()
        $u.Transaction = $tx
        $u.CommandText = 'UPDATE dbo.[user] SET password = @p, updated_at = SYSUTCDATETIME() WHERE id = @id'
        [void]$u.Parameters.AddWithValue('@p', [BCrypt.Net.BCrypt]::HashPassword("digitalizador$($cuenta.username)"))
        [void]$u.Parameters.AddWithValue('@id', $cuenta.id)
        $hechas += $u.ExecuteNonQuery()
    }
    if ($hechas -ne $cuentas.Count) { $tx.Rollback(); throw "Se esperaban $($cuentas.Count) cambios y hubo $hechas; no se guardo nada." }
    $tx.Commit()
    "Contrasenas restablecidas: $hechas"
}
finally { $c.Close() }
