# Сборка и публикация серверного API.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY backend/Doska.sln backend/
COPY backend/src backend/src
COPY backend/tests backend/tests

# Публикуем под конкретный RID: иначе в образ попадают нативные ассеты SkiaSharp
# для всех платформ (десятки мегабайт лишнего).
RUN dotnet publish backend/src/Doska.Api/Doska.Api.csproj -c Release -r linux-musl-x64 --self-contained false -o /app/publish --nologo

# Минимальный runtime на Alpine: есть shell и busybox (wget) для healthcheck.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS runtime

# Npgsql динамически загружает GSSAPI; без пакета в логах появляется ошибка загрузки.
RUN apk add --no-cache krb5-libs

WORKDIR /app
COPY --from=build /app/publish .

# Каталоги, в которые приложение пишет от непривилегированного пользователя:
# медиафайлы, ключи Data Protection (Production — $HOME/.aspnet, Development — /app/media/keys).
RUN mkdir -p /var/www/media /app/media/keys /home/app/.aspnet/DataProtection-Keys \
    && chown -R app:app /app/media /var/www/media /home/app/.aspnet

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

USER app
ENTRYPOINT ["dotnet", "Doska.Api.dll"]
