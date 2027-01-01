FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["src/AsyncVideoProcessing.Shared/AsyncVideoProcessing.Shared.csproj", "src/AsyncVideoProcessing.Shared/"]
COPY ["src/MediaWorker/MediaWorker.csproj", "src/MediaWorker/"]
RUN dotnet restore "src/MediaWorker/MediaWorker.csproj"

COPY . .
WORKDIR /src/src/MediaWorker
RUN dotnet publish "MediaWorker.csproj" --configuration Release --no-restore --output /app/publish

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
RUN apt-get update \
    && apt-get install --no-install-recommends --yes ffmpeg \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data/storage \
    && chown -R "$APP_UID":"$APP_UID" /data/storage
WORKDIR /app
COPY --from=build --chown=$APP_UID:$APP_UID /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "MediaWorker.dll"]
