# Images HomeOps (spec §18) : les mêmes pour le lab et le réel, seule la configuration change (REQ-DEP01).
# Bases figées par version et digest (DEC01). Cibles : web (aussi pour « migrate »), worker, backup.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble@sha256:8c6edfb26c85153f236d26efebd9ad349aec403583f343f201ee67838b23658d AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/HomeOps.Data/HomeOps.Data.csproj src/HomeOps.Data/packages.lock.json src/HomeOps.Data/
COPY src/HomeOps.Web/HomeOps.Web.csproj src/HomeOps.Web/packages.lock.json src/HomeOps.Web/
COPY src/HomeOps.Worker/HomeOps.Worker.csproj src/HomeOps.Worker/packages.lock.json src/HomeOps.Worker/
RUN dotnet restore src/HomeOps.Web --locked-mode && dotnet restore src/HomeOps.Worker --locked-mode
COPY src/ src/
RUN dotnet publish src/HomeOps.Web -c Release --no-restore -o /out/web \
 && dotnet publish src/HomeOps.Worker -c Release --no-restore -o /out/worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS web
RUN install -d -o "$APP_UID" -g "$APP_UID" /var/lib/homeops/keys
WORKDIR /app
COPY --from=build /out/web .
USER $APP_UID
# Pas de curl dans l'image : bash suffit pour interroger la liveness.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --start-interval=2s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.0\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "HomeOps.Web.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0.15-noble@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498 AS worker
WORKDIR /app
COPY --from=build /out/worker .
USER $APP_UID
ENTRYPOINT ["dotnet", "HomeOps.Worker.dll"]

# Sauvegarde et restauration (spec §19.2) : outils PostgreSQL du serveur, chiffrement age (paquet Debian signé).
FROM postgres:17.11@sha256:ff87138949ad9a46f32ff23bd6852b52ce024a13dffe9b4087be98292cdd3b4f AS backup
RUN apt-get update && apt-get install -y --no-install-recommends age && rm -rf /var/lib/apt/lists/*
COPY --chmod=0755 deploy/backup/homeops-backup.sh /usr/local/bin/homeops-backup
ENTRYPOINT ["homeops-backup"]
