# syntax=docker/dockerfile:1
#
# One image for all three services. HOMEY_ROLES chooses what runs: api,web,sync together (the default, one Fly machine) or any one
# of them alone after a split. docker/entrypoint.sh starts and supervises them. See docs/deployment.md.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY src/ src/
RUN dotnet publish src/Homey.Api/Homey.Api.csproj   --configuration Release --output /out/api    --nologo \
 && dotnet publish src/Homey.Web/Homey.Web.csproj   --configuration Release --output /out/web    --nologo \
 && dotnet publish src/Homey.Sync/Homey.Sync.csproj --configuration Release --output /out/sync   --nologo \
 && dotnet publish src/Homey.Admin/Homey.Admin.csproj --configuration Release --output /out/admin --nologo \
 && dotnet publish src/Homey.Import.Cli/Homey.Import.Cli.csproj --configuration Release --output /out/import --nologo

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
# pg_dump, for the nightly backup. It must be the same major version as the database server or newer (it cannot dump a newer server).
RUN apt-get update  && apt-get install -y --no-install-recommends postgresql-client  && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /out/api  ./api
COPY --from=build /out/web  ./web
COPY --from=build /out/sync ./sync
# One-off tools, run by hand over `fly ssh console` against the app's own database (they are not started as services):
#   dotnet /app/admin/Homey.Admin.dll members list
#   dotnet /app/import/Homey.Import.Cli.dll /data/favorites_tracker.xlsx --dry-run
COPY --from=build /out/admin  ./admin
COPY --from=build /out/import ./import
COPY docker/entrypoint.sh /app/entrypoint.sh
# Belt and braces: a script checked out with Windows line endings must still run.
RUN sed -i 's/\x0d$//' /app/entrypoint.sh && chmod +x /app/entrypoint.sh

ENV HOMEY_ROLES=api,web,sync \
    HOMEY_API_PORT=5100 \
    HOMEY_WEB_PORT=8080 \
    DOTNET_gcServer=0 \
    DOTNET_GCHeapHardLimitPercent=70 \
    DOTNET_EnableDiagnostics=0

EXPOSE 8080
# Starts as root only to prepare the data folder, then drops to the unprivileged "app" user before running any service.
ENTRYPOINT ["/app/entrypoint.sh"]
