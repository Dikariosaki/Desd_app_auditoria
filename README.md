# Seguimiento de producción

Aplicación Angular con API ASP.NET Core y persistencia en SQL Server `Desd_app`. El backend reutiliza `dbo.[user]` y `dbo.encargado_users`. La inicialización automática del esquema está desactivada por defecto; si se habilita, solo crea las tablas propias `production_*` y no modifica objetos de otros módulos.

## Requisitos

- .NET SDK 10
- Node.js 26 o superior y npm
- SQL Server con una base `Desd_app` que ya tenga `dbo.[user]` y `dbo.encargado_users`

## Configurar la conexión SQL

En `backend/src/SeguimientoProduccion.Api/appsettings.json`, define el usuario y la contraseña en `ConnectionStrings:Production`. El host, el puerto (`Database:Port`) y la base (`Database:Name`) se configuran por separado; la API los combina con las credenciales para crear una cadena SQL Server válida. Conserva `Database:InitializeSchema` en `false` si las tablas de seguimiento ya existen.

## Ejecutar en desarrollo

En una terminal:

```powershell
dotnet run --project backend/src/SeguimientoProduccion.Api
```

En otra terminal:

```powershell
cd frontend
npm ci
npm start
```

Angular sirve la interfaz en `http://localhost:4200` y reenvía `/api` a la API en `http://localhost:5015`. Swagger UI en desarrollo está en `http://localhost:5015/swagger`.

## Docker Compose

Compose levanta el backend y la interfaz, y utiliza la cadena configurada en `appsettings.json`; no crea ni reemplaza SQL Server. Copia `.env.example` a `.env` y define una clave privada para `AUTH_SIGNING_KEY`.

```powershell
Copy-Item .env.example .env
# Edita .env y define AUTH_SIGNING_KEY (al menos 32 caracteres).
docker compose up --build
```

La interfaz queda en `http://localhost:4200`, Swagger en `http://localhost:4200/swagger` y la API directamente en `http://localhost:5015`. `DATABASE_INITIALIZE_SCHEMA` usa `false` por defecto. Si la base aún no tiene las tablas `production_*`, puedes habilitarlo temporalmente o aplicar `backend/src/SeguimientoProduccion.Infrastructure/Persistence/Schema.sql` con un usuario SQL autorizado; luego deja la inicialización deshabilitada.

### Seguimiento de cargas externas

La [secuencia de reconstrucción de la base de pruebas](backend/database/README.md) incluye las migraciones por empresa, el poblado de auditoría y el historial de asignaciones.

En una base multitenant existente, aplica `backend/database/tenant/07_seguimiento_cargas.sql` antes de actualizar la API. Agrega la fecha de asignación y la vista de evidencia. Las asignaciones previas conservan fecha desconocida. La consulta reconoce el ID o la Caja PROC en la colección, el nombre del archivo o los campos de ítem `filename`, `nombre_archivo` y `production_record_id`.

Aplica `backend/database/tenant/08_configuracion_empresas.sql` en la base multitenant antes de desplegar la configuración de empresas. Conserva los códigos históricos y deriva los nuevos del identificador `IDENTITY`. El superadministrador puede seleccionar **Administrar empresas** al iniciar sesión, incluso si todas las empresas están inactivas.

Asignaciones y Resumen operativo se actualizan cada 60 segundos. Cada ID atendido conserva su responsable. La producción se acredita al usuario de la primera carga completada vigente, usando la fecha UTC del estado externo. Una carga de caja que cubre varios IDs cuenta una vez para el autor. La columna de avance propio incluye únicamente los IDs cargados por su responsable desde la asignación.


La aplicación valida los hashes BCrypt existentes en `dbo.[user].password` y guarda las contraseñas nuevas con BCrypt. Para cambiar las credenciales de una cuenta existente o crear el administrador inicial, configura temporalmente `AUTH_BOOTSTRAP_ADMIN_USERNAME` y `AUTH_BOOTSTRAP_ADMIN_PASSWORD` (mínimo 12 caracteres) al arrancar la API. Este mecanismo actualiza la contraseña y el rol de esa cuenta en cada inicio mientras las variables sigan configuradas; elimínalas del entorno inmediatamente después del arranque inicial. Luego el administrador puede crear y administrar el resto de las cuentas desde la interfaz.

En producción, conserva la cadena SQL en `appsettings.json` o sobrescríbela con `ConnectionStrings__Production`, y define `AUTH_SIGNING_KEY`. Swagger queda deshabilitado por defecto fuera de desarrollo; en Compose se habilita con `SWAGGER_ENABLED=true` y puede desactivarse con `false`.

## Verificación

```powershell
dotnet build SeguimientoProduccion.sln
dotnet test SeguimientoProduccion.sln
cd frontend
npm test -- --watch=false
npm run build
```
