FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /src
# Primero solo el .csproj, para reutilizar la caché de paquetes entre compilaciones
COPY src/PersonalAcounting.Api/PersonalAcounting.Api.csproj src/PersonalAcounting.Api/
RUN dotnet restore src/PersonalAcounting.Api
COPY src/ src/
RUN dotnet publish src/PersonalAcounting.Api --no-restore -c Release -o /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
WORKDIR /app
COPY --from=build /app .
# Usuario sin privilegios incluido en la imagen
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=3s --start-period=15s CMD wget -qO /dev/null http://127.0.0.1:8080/health || exit 1
ENTRYPOINT ["dotnet", "PersonalAcounting.Api.dll"]
