FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["src/AsyncVideoProcessing.Shared/AsyncVideoProcessing.Shared.csproj", "src/AsyncVideoProcessing.Shared/"]
COPY ["src/MediaApi/MediaApi.csproj", "src/MediaApi/"]
RUN dotnet restore "src/MediaApi/MediaApi.csproj"

COPY . .
WORKDIR /src/src/MediaApi
RUN dotnet publish "MediaApi.csproj" --configuration Release --no-restore --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN apt-get update \
    && apt-get install --no-install-recommends --yes curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data/storage \
    && chown -R "$APP_UID":"$APP_UID" /app /data/storage
COPY --from=build --chown=$APP_UID:$APP_UID /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "MediaApi.dll"]
