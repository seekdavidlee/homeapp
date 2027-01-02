FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/HomeApp.csproj src/
RUN dotnet restore src/HomeApp.csproj
COPY src/ src/
ARG HOMEAPP_VERSION=development
RUN dotnet publish src/HomeApp.csproj --configuration Release --no-restore --output /publish \
    -p:InformationalVersion="$HOMEAPP_VERSION"

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV HOMEAPP_DASHBOARD_BIND_ALL=true \
    HOMEAPP_DATA_ROOT=/data/integrations
RUN apt-get update && apt-get install -y --no-install-recommends ffmpeg \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir /data && chown "$APP_UID" /data
VOLUME ["/data"]
COPY --from=build /publish/ ./
USER $APP_UID
EXPOSE 5180
ENTRYPOINT ["dotnet", "HomeApp.dll"]
