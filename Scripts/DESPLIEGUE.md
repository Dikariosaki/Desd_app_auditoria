# Despliegue manual en IIS

## 1. Generar el paquete (en tu equipo)

```powershell
.\Scripts\Build-Release.ps1
```

Queda en `artifacts\DESD-release-<fecha>.zip` con `api\` y `frontend\`. No incluye `appsettings*.json`.

El servidor es `psyprbds02.eastus.cloudapp.azure.com`:

| | URL | Dónde se configura |
| --- | --- | --- |
| Web | `http://psyprbds02.eastus.cloudapp.azure.com/DESDWEB/` | `-FrontendBaseHref` del script |
| API | `http://psyprbds02.eastus.cloudapp.azure.com/DESDAPI/api` | `frontend/src/environments/environment.production.ts` |
| Swagger | `http://psyprbds02.eastus.cloudapp.azure.com/DESDAPI/swagger` | `Swagger:Enabled` (activado) |

La URL completa de la API queda compilada: si cambia, edita ese archivo y genera el paquete de nuevo.
La API tiene CORS abierto a cualquier origen (temporal).

## 2. Requisitos del servidor (una vez)

- .NET 10 Hosting Bundle (luego `iisreset`).
- IIS con URL Rewrite (no hace falta ARR).
- SQL Server con la base ya migrada (`backend/database/README.md`).

## 3. Aplicaciones IIS (una vez)

Dentro del sitio existente, crear dos aplicaciones:

| Alias | Ruta física | App pool |
| --- | --- | --- |
| `DESDAPI` | `C:\inetpub\DesdApi` | propio, «No Managed Code» |
| `DESDWEB` | `C:\inetpub\DesdWeb` | cualquiera |

## 4. Configuración de la API (una vez)

Crear `C:\inetpub\DesdApi\appsettings.json`:

```json
{
  "Database": { "InitializeSchema": false, "Server": "SERVIDOR", "Port": 1433, "Name": "BASE" },
  "ConnectionStrings": { "Production": "User ID=USUARIO;Password=CLAVE;Encrypt=True;TrustServerCertificate=True" },
  "Security": { "UseHttpsRedirection": false },
  "Swagger": { "Enabled": true },
  "AllowedHosts": "*"
}
```

`AUTH_SIGNING_KEY` (mínimo 32 caracteres) es variable de entorno obligatoria: agrégala en el sitio de la API
(IIS Manager → Configuration Editor → `system.webServer/aspNetCore` → `environmentVariables`), y se
guardará en `applicationHost.config` para que no se pierda al copiar una versión nueva:

```powershell
& "$env:windir\system32\inetsrv\appcmd.exe" set config "NOMBRE_DEL_SITIO/DESDAPI" -section:system.webServer/aspNetCore /+"environmentVariables.[name='AUTH_SIGNING_KEY',value='PON_AQUI_LA_CLAVE']" /commit:apphost
```

## 5. Actualizar una versión

1. Respaldar `C:\inetpub\DesdApi` y `C:\inetpub\DesdWeb`.
2. Detener el app pool de la API.
3. Copiar `api\*` sobre `DesdApi` (sin borrar `appsettings.json`) y `frontend\*` sobre `DesdWeb`.
4. Iniciar el app pool y probar `http://psyprbds02.eastus.cloudapp.azure.com/DESDAPI/api/health` y el inicio de sesión.

## 6. Despliegue automático (GitHub Actions)

Cada `push` a `main` ejecuta `.github/workflows/deploy-iis.yml`: compila en GitHub, prueba el script
y publica desde un runner instalado en el servidor, igual que en PYS: ejecuta `iisreset` (detiene **todos** los
sitios del servidor mientras copia) y, si la cuenta del runner no tiene permiso, detiene solo la API con
`app_offline.htm`. Si algo falla, restaura la versión anterior.

Preparación (una vez):

1. Hacer el primer despliegue manual (secciones 2 a 4). El automático exige una versión ya publicada y respondiendo.
2. En GitHub: Settings → Actions → Runners → New self-hosted runner (Windows). Instalarlo en el servidor
   como servicio, en una carpeta propia. El repositorio debe ser privado.
3. Dar permiso **Modificar** a la cuenta del servicio sobre `C:\inetpub\DesdApi` y `C:\inetpub\DesdWeb`.
4. En Settings → Secrets and variables → Actions → Variables:

| Variable | Valor |
| --- | --- |
| `IIS_API_PATH` | `C:\inetpub\DesdApi` |
| `IIS_FRONTEND_PATH` | `C:\inetpub\DesdWeb` |
| `IIS_API_HEALTH_URL` | `http://psyprbds02.eastus.cloudapp.azure.com/DESDAPI/api/health` |
| `FRONTEND_BASE_HREF` | `/DESDWEB/` |

`appsettings*.json`, `web.config` y `logs\` del servidor no se tocan: un cambio en `web.config` se copia a mano.

Prueba local del script de despliegue (no toca IIS):

```powershell
powershell -ExecutionPolicy Bypass -File .\Scripts\tests\Deploy-IIS.Checks.ps1
```
