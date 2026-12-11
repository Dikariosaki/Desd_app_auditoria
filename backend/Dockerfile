# La imagen final reutiliza por defecto la del SDK (ya descargada para compilar), de modo que la
# compilación no depende de bajar una segunda imagen desde mcr.microsoft.com. Para una imagen más
# pequeña en producción use RUNTIME_IMAGE=mcr.microsoft.com/dotnet/aspnet:10.0 (ver .env.example).
ARG SDK_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0
ARG RUNTIME_IMAGE=${SDK_IMAGE}

FROM ${SDK_IMAGE} AS build
WORKDIR /src

COPY backend/src/SeguimientoProduccion.Domain/SeguimientoProduccion.Domain.csproj backend/src/SeguimientoProduccion.Domain/
COPY backend/src/SeguimientoProduccion.Application/SeguimientoProduccion.Application.csproj backend/src/SeguimientoProduccion.Application/
COPY backend/src/SeguimientoProduccion.Infrastructure/SeguimientoProduccion.Infrastructure.csproj backend/src/SeguimientoProduccion.Infrastructure/
COPY backend/src/SeguimientoProduccion.Api/SeguimientoProduccion.Api.csproj backend/src/SeguimientoProduccion.Api/
RUN dotnet restore backend/src/SeguimientoProduccion.Api/SeguimientoProduccion.Api.csproj

COPY backend/src/ backend/src/
COPY backend/database/tenant/07_seguimiento_cargas.sql backend/database/tenant/
RUN dotnet publish backend/src/SeguimientoProduccion.Api/SeguimientoProduccion.Api.csproj \
    --configuration Release --no-restore --output /app/publish /p:UseAppHost=false

FROM ${RUNTIME_IMAGE} AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "SeguimientoProduccion.Api.dll"]
