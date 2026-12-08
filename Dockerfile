# Images HomeOps (spec §18) : les mêmes pour le lab et le réel, seule la configuration change (REQ-DEP01).
# Bases figées par version et digest (DEC01). Cibles : web (aussi pour « migrate »), worker, connector, backup, et pm1-sim,
# prise simulée du lab, jamais déployée en réel.
# L'étiquette homeops.component fait refuser ces conteneurs par le connecteur Docker, où qu'ils soient déployés (§4.2).
FROM mcr.microsoft.com/dotnet/sdk:10.0.404-noble@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/HomeOps.Data/HomeOps.Data.csproj src/HomeOps.Data/packages.lock.json src/HomeOps.Data/
COPY src/HomeOps.Web/HomeOps.Web.csproj src/HomeOps.Web/packages.lock.json src/HomeOps.Web/
COPY src/HomeOps.Worker/HomeOps.Worker.csproj src/HomeOps.Worker/packages.lock.json src/HomeOps.Worker/
COPY src/HomeOps.Connector/HomeOps.Connector.csproj src/HomeOps.Connector/packages.lock.json src/HomeOps.Connector/
COPY tests/HomeOps.Pm1Simulator/HomeOps.Pm1Simulator.csproj tests/HomeOps.Pm1Simulator/packages.lock.json tests/HomeOps.Pm1Simulator/
RUN dotnet restore src/HomeOps.Web --locked-mode && dotnet restore src/HomeOps.Worker --locked-mode \
 && dotnet restore src/HomeOps.Connector --locked-mode && dotnet restore tests/HomeOps.Pm1Simulator --locked-mode
COPY src/ src/
COPY tests/HomeOps.Pm1Simulator/ tests/HomeOps.Pm1Simulator/
RUN dotnet publish src/HomeOps.Web -c Release --no-restore -o /out/web \
 && dotnet publish src/HomeOps.Worker -c Release --no-restore -o /out/worker \
 && dotnet publish src/HomeOps.Connector -c Release --no-restore -o /out/connector \
 && dotnet publish tests/HomeOps.Pm1Simulator -c Release --no-restore -o /out/pm1-sim

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS web
LABEL homeops.component=web
RUN install -d -o "$APP_UID" -g "$APP_UID" /var/lib/homeops/keys
WORKDIR /app
COPY --from=build /out/web .
USER $APP_UID
# Pas de curl dans l'image : bash suffit pour interroger la liveness.
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --start-interval=2s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/live HTTP/1.0\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "HomeOps.Web.dll"]

# Image aspnet, déjà figée pour le Web : le worker tient Data Protection du framework partagé ASP.NET Core. Le dossier des
# clés du Web, monté en lecture seule, appartient à l'application : le volume partagé garde ce propriétaire, quel que
# soit le conteneur qui le crée.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS worker
LABEL homeops.component=worker
RUN install -d -o "$APP_UID" -g "$APP_UID" /var/lib/homeops/keys
WORKDIR /app
COPY --from=build /out/worker .
USER $APP_UID
ENTRYPOINT ["dotnet", "HomeOps.Worker.dll"]

# Connecteur Docker (spec §4.2) : installé sur l'hôte piloté, seul à recevoir le socket ; journal dans un volume.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS connector
LABEL homeops.component=connector
RUN install -d -o "$APP_UID" -g "$APP_UID" /var/lib/homeops-connector
WORKDIR /app
COPY --from=build /out/connector .
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --start-interval=2s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health/ready HTTP/1.0\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "HomeOps.Connector.dll"]

# Prise Shelly PM1 simulée du lab (spec §17) : API de la prise sur le port 80, pilotage des scénarios sur le port 8081.
FROM mcr.microsoft.com/dotnet/aspnet:10.0.15-noble@sha256:aac50ceef10391e78a899e3d2ccd00bbafa2dcb56ccf4586cbccf00edb84fc21 AS pm1-sim
LABEL homeops.component=pm1-sim
WORKDIR /app
COPY --from=build /out/pm1-sim .
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --start-interval=2s \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8081 && printf 'GET /lab/requests HTTP/1.0\\r\\n\\r\\n' >&3 && head -n1 <&3 | grep -q ' 200 '"]
ENTRYPOINT ["dotnet", "HomeOps.Pm1Simulator.dll"]

# age compilé avec un Go à jour (celui de Debian embarque une bibliothèque standard ancienne) ; modules vérifiés
# par la base de sommes de contrôle de Go. Dependabot suit l'image Go, pas age : version à relever à la main.
FROM golang:1.27.4-alpine@sha256:70bd7ddea8b6cbe5d6943cde279d6b67feb10cc924fb9100d1d8757c1575b280 AS age
RUN CGO_ENABLED=0 go install -trimpath filippo.io/age/cmd/age@v1.3.2

# Sauvegarde et restauration (spec §19.2) : outils PostgreSQL du serveur et chiffrement age.
FROM postgres:17.11@sha256:ff87138949ad9a46f32ff23bd6852b52ce024a13dffe9b4087be98292cdd3b4f AS backup
LABEL homeops.component=backup
COPY --from=age /go/bin/age /usr/local/bin/age
COPY --chmod=0755 deploy/backup/homeops-backup.sh /usr/local/bin/homeops-backup
ENTRYPOINT ["homeops-backup"]
