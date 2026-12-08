# syntax=docker/dockerfile:1
#
# One image for all three services. HOMEY_ROLES chooses what runs: api,web,sync together (the default, one Fly machine) or any one
# of them alone after a split. docker/entrypoint.sh starts and supervises them. See docs/deployment.md.

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY src/ src/
RUN dotnet publish src/Homey.Api/Homey.Api.csproj   --configuration Release --output /out/api  --nologo \
 && dotnet publish src/Homey.Web/Homey.Web.csproj   --configuration Release --output /out/web  --nologo \
 && dotnet publish src/Homey.Sync/Homey.Sync.csproj --configuration Release --output /out/sync --nologo

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
COPY --from=build /out/api  ./api
COPY --from=build /out/web  ./web
COPY --from=build /out/sync ./sync
COPY docker/entrypoint.sh /app/entrypoint.sh
RUN chmod +x /app/entrypoint.sh

ENV HOMEY_ROLES=api,web,sync \
    HOMEY_API_PORT=5100 \
    HOMEY_WEB_PORT=8080 \
    DOTNET_gcServer=0 \
    DOTNET_GCHeapHardLimitPercent=70 \
    DOTNET_EnableDiagnostics=0

EXPOSE 8080
# Starts as root only to prepare the data folder, then drops to the unprivileged "app" user before running any service.
ENTRYPOINT ["/app/entrypoint.sh"]
