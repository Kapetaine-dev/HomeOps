# HomeOps

Application web **auto-hébergée** de supervision de homelab : inventaire des services,
surveillance de disponibilité (HTTP/HTTPS, TCP, expiration TLS), diagnostic d'incidents,
pilotage Docker limité (démarrer / arrêter / redémarrer des conteneurs autorisés) et
suivi de consommation électrique via une prise compatible. Une instance par détenteur,
un seul compte administrateur.

Ce dépôt contient la **conception** du projet (périmètre, spécification, schémas,
maquettes) et le **code** en cours de réalisation (lots L1 à L4 livrés, version 0.4.0).

## Structure

```
Docs/
  HomeOps-PERIMETRE.docx              Fiche de périmètre MVP (règles métier RM01–RM26)
  HomeOps-SPECIFICATION.docx          Spécification fonctionnelle et technique — v1.9,
                                      111 exigences, 36 recettes, 16 schémas, 17 décisions, MCD, MLD
  HomeOps-DOSSIER-CERTIFICATION.docx  Dossier de certification
  Guide-exploitation.md               Réseau, secrets, sauvegarde, restauration, opérations UNKNOWN, mises à jour
  Preuves/                            Registre des preuves : recette, anomalies, décisions, suivi
Conception/
  BDD/                                MCD v1.4, MLD v1.1 (.md, .svg, .png) ;
                                      MPD v1.4 PostgreSQL 17 (MPD.sql, MPD.md, MPD-tests.sql)
  Cas-utilisation/                    7 vues cas d'usage UML (accès, services, consultation,
                                      incidents, pilotage, réglages/alertes, énergie)
  Maquettes/                          7 captures d'écran de référence (thème clair)
src/
  HomeOps.Data/                       Modèle EF Core conforme au MPD, migrations
  HomeOps.Web/                        Application web (ASP.NET Core)
  HomeOps.Worker/                     Worker (sondes, notifications, relevés, interventions Docker)
  HomeOps.Connector/                  Connecteur Docker (API privée mTLS, liste des conteneurs, journal SQLite)
tests/
  HomeOps.Data.Tests/                 Parité migration/MPD, règles du MPD, rôles, incidents, modes, épisodes TLS (REC09, REC12, REC14, REC15)
  HomeOps.Web.Tests/                  Recettes REC01–REC07, REC13, REC17–REC20 (compte, kiosque, inventaire, incidents, association, interventions), santé, en-têtes
  HomeOps.Worker.Tests/               Recettes REC08, REC10, REC11, REC16–REC20 (sondes, ordonnancement, SMTP, connecteur, interventions) contre des serveurs locaux
  HomeOps.Connector.Tests/            Recettes REC17, REC20 (identité mTLS, liste, routes, journal) contre un faux Docker
deploy/
  compose.lab.yaml                    Lab Docker Compose (base, migration, Web, worker, connecteur, reverse proxy)
  db/init-roles.sh                    Comptes distincts de la base (migration / application)
  real/                               Réel : second projet Compose, images du lab figées, paramètres propres (guide, §9)
  proxy/Caddyfile                     Reverse proxy HTTPS, commun au lab et au réel
  proxy/tailscale-serve.json          Accès distant par Tailscale : publication réservée au tailnet
  backup/homeops-backup.sh            Sauvegarde chiffrée et restauration
  new-secrets.ps1                     Génère les secrets et certificats du lab, ou du réel avec -Real (hors dépôt)
  tag-release.ps1                     Fige les images du lab sous une version, pour le réel
  lab-check.sh                        Smoke test et exercice de restauration du lab
  real-check.sh                       Contrôles d'un réel vierge, démarré à côté du lab
  load-check.sh, compose.load.yaml    Jeu de charge sur une base de 30 jours, lab isolé au profil de 2 vCPU (REC33)
.github/                              CI GitHub Actions et Dependabot
Dockerfile                            Images web (et commande migrate), worker, connector et backup
HomeOps.slnx                          Solution .NET 10
global.json, Directory.*.props        SDK, options de compilation et versions de paquets figés
homeops-sync.ps1                      Script de synchronisation git multi-postes
CHANGELOG.md                          Journal des versions
```

> Les figures (cas d'usage, MCD, architecture…) sont intégrées dans la spécification ;
> les PNG de `Cas-utilisation/` en sont un export découpé, à garder alignés sur le document.

## Statut

Spécification **v1.9** (5 décembre 2026 ; v1.7 figée le 30 novembre, puis tables techniques ContainerCheck et EnergyCheck) : fonctionnalités, règles métier, contrats,
critères de recette, MCD (FIG04) et MLD (FIG20). Le MPD (`Conception/BDD/MPD.sql`) fait référence
pour le schéma. Le gel ne vaut pas implémentation.

Lot L1 « Fondation » terminé (1er décembre 2026) : solution .NET 10, modèle EF Core et migration initiale (identique au MPD,
vérifié par test), compte et sessions (initialisation, connexion, verrouillage, kiosque,
récupération locale : REC01–REC04 automatisées), images Web/worker, commande de migration,
santé, lab Compose complet derrière un reverse proxy HTTPS, CI, sauvegarde chiffrée et
restauration éprouvée.

Socle visuel d'après le design « HomeOps Organique » : thèmes clair, sombre et rouge (contrastes
4,5:1 vérifiés), polices Geist locales (OFL), composants et mise en page bureau et mobile, appliqués
aux écrans du L1. Les écrans des lots suivants s'en composent.

Lot L2 « Surveillance » terminé (2 décembre 2026, version 0.2.0) : inventaire des services et des sondes (REC05–REC07), exécution des
sondes HTTP, TCP et TLS par le worker (REC08, REC10, REC11 : 5 contrôles en parallèle, contrôle immédiat,
reprise étalée, erreur interne distincte, rétention de 30 jours), incidents et modes (REC12–REC15 : ouverture
au seuil d'échecs, rétablissement au seuil de réussites, maintenance à échéance, suspension, disponibilité
agrégée, vue d'ensemble et écran Incidents avec prise en charge et notes), alertes par courriel (REC09, REC16 :
outbox dans la transaction de l'événement, relances à 1 et 5 min, abandon à 15 min, statut incertain après
coupure, épisodes d'expiration TLS) et écran Réglages. Politique réseau des cibles
`HomeOps:Targets`, identique pour le Web et le worker : `Networks` (CIDR), `Domains` et `Ports` autorisés,
rien par défaut ; `Denied` pour les réseaux de HomeOps (base, proxy), refusés même dans une plage autorisée.
Un refus de la politique est « non concluant », jamais une panne de la cible. Les certificats sont vérifiés
avec le seul magasin de confiance du worker, sans téléchargement d'émetteur ni de révocation : un serveur
doit envoyer ses intermédiaires. Reste à prévoir au déploiement : l'ajout d'une autorité privée du homelab à
ce magasin (REQ-P02), sans quoi ses certificats sont « non approuvés ».
Relais SMTP fixé au déploiement (`HomeOps:Smtp` : `Host`, `Port`, `Mode` StartTls/Tls, `User`, `PasswordFile`,
`From` ; `HomeOps:PublicBaseUrl` en https pour le lien des courriels ; `HomeOps:InstanceName`) : certificat
toujours vérifié, relais sans TLS admis seulement avec `HomeOps:Environment=lab`. Seul le destinataire se
règle dans l'interface. Une tentative incertaine (relais coupé après l'envoi des données) est relancée,
doublon possible (DEC11), et ne finit jamais en échec puisque le message a pu partir.

Lot L3 « Pilotage » terminé (4 décembre 2026, version 0.3.0). Connecteur Docker (spec §4.2, §14.4), installé sur l'hôte piloté (Linux seulement, par
son image) et seul à recevoir le socket : API Docker 1.44 figée (moteur 25 et suivants ; inspect, start, stop, restart), aucune route générique.
`/v1/containers/{id}/state`, `/v1/operations` et `/v1/operations/{id}` en mTLS, sur le port de l'API ;
`/health/ready` en clair, sur le port d'exploitation. Configuration fixée au déploiement : `Connector:Allowlist`
(fichier des identifiants complets autorisés), `Connector:ClientCertificates` (certificats PEM de l'instance HomeOps,
épinglés), `Connector:Journal` (fichier SQLite), `Connector:DockerSocket`, et le certificat serveur par
`Kestrel:Endpoints`. Un conteneur étiqueté `homeops.component` est refusé même s'il est dans la liste. Chaque
opération est validée sur disque avant l'appel à Docker, exécutée une seule fois et relue ensuite depuis le journal ;
une opération interrompue devient UNKNOWN au redémarrage, sans nouvel essai.
Association d'un conteneur à un service (SRV-03) par son identifiant complet, sans balayage du moteur : le Web demande
la vérification (`container_check`), le worker, seul client du connecteur, la fait en mTLS ; refus du connecteur affiché
avec son motif, liaison précédente conservée dans l'historique. Le worker relève l'état des conteneurs associés toutes
les 30 s, « inconnu » sans réponse exploitable. Configuration du worker (`HomeOps:Connector`) : `Url` (https, à la racine ;
son autorité identifie le connecteur), `ClientCertificate` et `ClientKey` (PEM du worker), `ServerCertificate` (PEM du
connecteur, épinglé). Sans `Url`, l'association répond que le connecteur n'est pas configuré.
Interventions (PIL-01 à PIL-03) : démarrer, arrêter ou redémarrer le conteneur associé depuis l'aperçu du service, après
une confirmation qui rappelle l'action et la cible ; l'arrêt exige une protection (maintenance ou suspension), enregistrée
avec la commande et conservée quel que soit le résultat, et un démarrage ne lève jamais une protection. Une seule
intervention bloque un conteneur ; une même confirmation envoyée deux fois ne crée qu'une commande. Le worker l'envoie au
connecteur (délai de 30 s) ; sans réponse, il relit le journal du connecteur sans jamais renvoyer la commande : absente du
journal après 3 min, elle n'a pas été reçue (FAILED) ; journal illisible pendant 5 min, elle devient UNKNOWN et bloque le
conteneur jusqu'à la levée contrôlée de son verrou par l'exploitant, procédure locale décrite dans le
[guide d'exploitation](Docs/Guide-exploitation.md). Une commande restée plus de 2 min en file
(worker arrêté) est close sans envoi ; chaque commande et chaque refus sont audités. Le résultat d'une commande ne
clôt jamais un incident : seules les sondes déclarent le service rétabli.
Après une restauration, le mode de récupération retient commandes et courriels jusqu'à ce que l'exploitant rapproche les
interventions restaurées du journal du connecteur et le lève (`end-recovery`) : une commande restaurée n'est jamais
renvoyée.

Lot L4 « Énergie et interfaces » terminé (7 décembre 2026, version 0.4.0). Suivi énergétique facultatif par une prise Shelly à compteur PM1 (spec §11),
réglé dans l'écran Réglages : adresse sur le réseau local, mot de passe de l'utilisateur admin de la prise, tarif unique et
puissance maximale du matériel. Le worker teste la prise à l'activation et quand son adresse ou son mot de passe change
(identité et puissance du moment, rien dans l'historique) ; une autre prise ouvre un nouvel historique, et désactiver garde
l'historique. Il la lit toutes les
60 s (`Shelly.GetDeviceInfo` puis `PM1.GetStatus`), en Digest SHA-256 seulement, sans jamais lui envoyer de commande
(REQ-E10). Le mot de passe, jamais réaffiché, est chiffré par Data Protection : le worker lit le trousseau du Web en
lecture seule et la sauvegarde le restaure avec les clés. L'adresse de la prise et son port 80 doivent être autorisés par
`HomeOps:Targets`. Mode simulé (`HomeOps:Energy:Simulated=true`, admis seulement avec `HomeOps:Environment=lab`) : sources
et relevés marqués « simulé », jamais additionnés aux relevés réels ; le lab fournit une prise simulée (`pm1`).
Consultation de l'énergie sur la vue d'ensemble, dans `/energy` et par `GET /api/energy` ; kiosque réel et vue
d'ensemble actualisés toutes les 15 s ; PWA (manifeste, icônes) dont le service worker ne garde aucune donnée authentifiée et
affiche une page hors ligne ; échantillon RGAA dans `Docs/Preuves/accessibilite.md`.

CI à chaque push sur `main`, pull request et chaque lundi : restauration verrouillée, compilation,
tests, CodeQL, images, SBOM et scan Grype de toutes les images (vulnérabilité critique bloquante),
lab, smoke test (dont une sonde exécutée par le worker sur le réseau « cibles », un courriel de test
reçu par le relais de capture, l'association de la cible depuis le Web, son arrêt protégé puis son démarrage confirmés depuis
le Web et exécutés par le worker, la levée d'un verrou par la procédure locale, son redémarrage par le connecteur, exécuté
une seule fois, la prise simulée testée depuis le Web puis lue par le worker en lecture seule) et exercice de restauration
avec une commande et un courriel en attente (`deploy/lab-check.sh`). Les secrets sont surveillés par
le secret scanning et la push protection de GitHub.

## Développer

Prérequis, identiques sur les deux postes :

- **SDK .NET 10.0.404**, figé par `global.json` (les correctifs 10.0.4xx sont acceptés) :
  `winget install --id Microsoft.DotNet.SDK.10`. `homeops-sync.ps1` signale un SDK manquant.
- **Docker Desktop**.

```powershell
dotnet build HomeOps.slnx
dotnet test --solution HomeOps.slnx   # PostgreSQL 17 jetable via Testcontainers
```

Lab local, pile complète dans les images (https://localhost:8443, certificat de l'autorité
locale du lab à accepter, servie sur `/lab-ca.crt` ; iPhone par Tailscale : guide d'exploitation, §8 ; autre appareil du réseau local : §2 ; courriels reçus par le relais de capture, sur http://localhost:58025 ; prise simulée pilotée
par http://localhost:58081, routes `/lab/state` et `/lab/requests`). Le premier `--build` télécharge les images de
base, les paquets NuGet et l'outil age (accès à Internet) ; hors réseau, avec des images déjà construites, remplacer
`--build` par `--no-build --pull never`. Le conteneur commandable du lab est `target` : l'autoriser au connecteur (guide
d'exploitation, §2) avant de l'associer à un service. Prise simulée : adresse `172.30.90.20`, sans mot de passe.

```powershell
./deploy/new-secrets.ps1
docker compose -f deploy/compose.lab.yaml --profile app up -d --build --wait
docker compose -f deploy/compose.lab.yaml --profile app down    # ajouter -v pour effacer les données
```

Réel (https://homeops.localhost:9443 sur l'hôte, appareils par Tailscale) : second projet Compose, lancé depuis un arbre
de travail dédié, images du lab figées sous une version, paramètres dans `deploy/real/.env` ; mise en service et mises à jour au [guide d'exploitation](Docs/Guide-exploitation.md), §9.

Ou base seule, application lancée depuis le poste (https://localhost:7297) :

```powershell
dotnet tool restore
docker compose -f deploy/compose.lab.yaml up -d --wait
$pw = Get-Content deploy/secrets/db_migrator_password -Raw
dotnet ef database update -p src/HomeOps.Data -s src/HomeOps.Data --connection "Host=127.0.0.1;Port=55432;Database=homeops;Username=homeops_migrator;Password=$pw"
dotnet run --project src/HomeOps.Web
```

Les migrations s'appliquent avec `homeops_migrator`, par le service `migrate` (commande
`migrate` de l'image web) avant le démarrage applicatif ; le Web et le worker utilisent
`homeops_app`, sans droit sur le schéma et en lecture seule sur l'historique des migrations
(REQ-B03) ; un lab créé avant le schéma `migrations` se recrée une fois (`down -v`). Santé :
`/health/live` et `/health/ready` (base, schéma, heartbeat du worker), sur le réseau interne
seulement (port 8080 du conteneur web), jamais via le proxy. Au premier accès,
l'initialisation demande le code d'installation (`deploy/secrets/bootstrap_secret`) ; le kiosque
s'active sur `/kiosk/activate` avec `deploy/secrets/kiosk_secret`. Récupération locale du compte
(REQ-A10) : `docker compose -f deploy/compose.lab.yaml exec -it web dotnet HomeOps.Web.dll reset-admin-password`,
ou `dotnet run --project src/HomeOps.Web -- reset-admin-password` depuis le poste.

## Sauvegarder et restaurer

Sauvegarder, puis restaurer sur une base neuve (ici, le lab entièrement effacé, journal du connecteur compris : une
intervention restaurée devient alors `UNKNOWN JOURNAL_RESET`) :

```powershell
docker compose -f deploy/compose.lab.yaml run --rm backup backup
docker compose -f deploy/compose.lab.yaml --profile app down -v
docker compose -f deploy/compose.lab.yaml up -d --wait db
docker compose -f deploy/compose.lab.yaml run --rm -v "${PWD}/deploy/secrets/backup_identity:/identity:ro" backup restore homeops-AAAAMMJJTHHMMSSZ.tar.age
docker compose -f deploy/compose.lab.yaml --profile app up -d --wait
docker compose -f deploy/compose.lab.yaml --profile app run --rm --no-deps worker end-recovery
```

L'archive (base, clés Data Protection, manifeste de versions) est chiffrée avec age pour la clé
publique `backup_identity.pub` : sauvegarder ne demande pas la clé privée. Sept archives sont
conservées dans `deploy/backups` (réel : `HOMEOPS_BACKUP_DIR`). La restauration se fait en une
transaction, révoque les sessions, pose le mode de récupération (ni commande ni courriel jusqu'à `end-recovery`), trace
l'opération et ne rouvre pas l'initialisation ; procédure complète dans le [guide d'exploitation](Docs/Guide-exploitation.md). Exercice
complet sur le lab (sauvegarde, perte de l'hôte HomeOps, restauration, rapprochement), avec le mot de
passe du compte créé par le smoke test :

```bash
export SMOKE_PASSWORD=$(openssl rand -hex 16)
bash deploy/lab-check.sh smoke && bash deploy/lab-check.sh restore
```

En réel : générer la paire hors de l'hôte (`ssh-keygen -t ed25519 -f homeops-backup`, avec une
phrase de passe, demandée au déchiffrement), ne déposer sur l'hôte que la clé publique, garder la
privée et sa copie ailleurs, monter `HOMEOPS_BACKUP_DIR` sur une destination hors de l'hôte et
planifier `run --rm backup backup` chaque jour (guide, §9).

## Travailler depuis plusieurs postes

`main` est protégé et toujours vert : chaque étape vit sur une branche `<lot>/<sujet>` et arrive dans
`main` par pull request, une fois la CI verte, fusionnée en un seul commit (règles complètes dans
`CLAUDE.md`). Les `.docx` / `.png` sont binaires et ne fusionnent pas : **synchroniser au début et à la
fin de chaque session**.

```powershell
git switch -c l2/inventaire              # nouvelle étape, depuis main à jour
.\homeops-sync.ps1                       # commit + pull --rebase + push de la branche courante
.\homeops-sync.ps1 -Message "Ajout MLD"  # message de commit personnalisé
.\homeops-sync.ps1 -Force                # passer outre l'alerte « fichier Office ouvert »
git switch l2/inventaire                 # reprendre sur l'autre poste, après un premier sync
```

Sur `main`, le script se contente de le mettre à jour et refuse de committer. Il refuse aussi de
committer si un document Office est encore ouvert (verrou `~$...`) : le fermer, ou utiliser `-Force`.
Nouveau poste : `git clone https://github.com/Kapetaine-dev/HomeOps.git`.
