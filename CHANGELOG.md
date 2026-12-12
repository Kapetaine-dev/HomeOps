# Journal des versions

Versions livrées de HomeOps (C4.3.2), fusionnées sur `main` et taguées ; distinct de l'historique de révision de la
spécification. Chaque version indique sa date, son commit, ses migrations, les recettes couvertes, les correctifs (avec
renvoi aux fiches d'anomalie, [Docs/Preuves/anomalies.md](Docs/Preuves/anomalies.md)), ses limites et son retour arrière.
Les images de base sont figées par digest ; les images HomeOps sont reconstruites et scannées par la CI à chaque version,
sans publication sur un registre : aucun digest d'image livrée à ce jour.

## [Non publié]

**Ajouts**
- Lab ouvert à la demande aux appareils du réseau local (iPhone, autre PC) pour la recette sur vrais appareils
  (REC25, REC32, ARB-R48) : fermé au réseau par défaut ; `HOMEOPS_LAB_ADDRESS`, adresse IP du poste, le publie sur
  cette seule adresse avec un certificat pour elle, servi aussi sans SNI ; autorité du lab servie sur `/lab-ca.crt`,
  vérifiée par le smoke test ; procédure, pare-feu et retrait de l'autorité dans le guide d'exploitation, §2 (#24).
- Accès distant par Tailscale (L5.1, REC25, ARB-R50 et ARB-R51) :
  - conteneur `tailscale`, à la demande (profil `vpn`), image figée par digest : nœud du tailnet de l'exploitant,
    certificat public de son nom, aucun journal envoyé à Tailscale, rien de publié sur l'hôte ni sur Internet ;
  - le proxy l'écoute sur le seul réseau `vpn` et ne croit `X-Forwarded-For` et `-Proto` que de son adresse ; le Web reçoit
    une seule adresse, sans en-tête d'identité Tailscale ;
  - smoke test de l'accès simulé, Funnel absent de la configuration ; image scannée par la CI ;
  - guide d'exploitation §8 : mise en place, recette depuis l'iPhone, fermeture, PC de la maison (#25).
- Déploiement réel (L5.2, ARB-R54, spec §18.3 et §18.4) :
  - second projet Compose, `homeops` (`deploy/real/compose.yaml`) : réseaux, volumes, secrets et paramètres propres
    (`deploy/real/.env`, modèle versionné) ; `HomeOps:Environment=real`, ni relais de capture, ni prise simulée, ni outil
    de contrôle ; redémarrage automatique ; proxy sur `https://homeops.localhost:9443`, boucle locale, nom distinct du
    lab pour ses cookies ; accès distant par le nœud Tailscale `homeops` ; lancé depuis un arbre de travail dédié, figé
    sur le commit de la version ;
  - mêmes images que le lab, figées sous une version par `deploy/tag-release.ps1`, sans reconstruction, seulement celles
    du lab démarré et essayé ; une version déjà attribuée est refusée (REQ-DEP01) ;
  - `deploy/new-secrets.ps1 -Real` (ex-`new-lab-secrets.ps1`), clé de sauvegarde générée hors de l'hôte, secrets d'essai
    refusés ; archives du lab toujours dans `deploy/backups` ; Caddyfile et publication Tailscale communs au lab et au
    réel (`deploy/proxy/`) ;
  - CI : réel vierge démarré à côté du lab et contrôlé (`deploy/real-check.sh`) ; Dependabot : une PR par image pour les
    deux fichiers Compose ;
  - guide d'exploitation §9 : mise en service sur le PC de la maison, courriels, sauvegarde quotidienne planifiée et
    contrôlée, restauration, mise à jour et retour arrière par version (#31 ; revue : ANO-127 à ANO-135, ARB-R55).
- Interface au design « HomeOps Organique » (L5, ARB-R56 à ARB-R58), sans changement de comportement (#32) :
  - vue d'ensemble et kiosque : services en orbite autour du nom de l'instance jusqu'à 8 services, en grille au-delà
    et sous 1200 px ; incidents actifs en colonne ; comptes Disponibles, Indisponibles, Inconnus ; anneaux et vague
    décoratifs, immobiles quand les animations sont réduites ; motif et fraîcheur visibles dans les bulles, grille dès qu'un
    service porte un mode ou un avertissement de certificat ;
  - pouls des services : barres des 30 derniers contrôles réels des 24 h (temps de réponse en échelle logarithmique,
    échec en rouge, non concluant en tiret) dans les cartes, la liste et la fiche, avec une légende chiffrée et, dans la
    fiche, le tableau des valeurs ; sondes TLS exclues ;
  - incidents : bandeau d'état et chronologie à pastilles ; énergie : pictogramme et période segmentée ; réglages :
    carte Apparence (trois thèmes) et interrupteurs.
- Jeu de charge (L5.3, REC33, ARB-R59) : `deploy/load-check.sh` monte un lab isolé (`homeops-load`) au profil de
  2 vCPU, sème une base de 30 jours (60 sondes, 2,6 millions de résultats, incidents, courriels, audit, énergie), charge
  la synthèse par deux administrateurs et un kiosque, puis mesure la durée côté serveur, le retard de lancement des
  sondes, la mémoire et le processeur en charge et au repos, avec un verdict par objectif (REQ-PERF01, 02, 04) qui exige
  aussi zéro erreur, des latences tenues et aucune sonde muette (ANO-141 à ANO-144) ; cible
  à latence contrôlée `/delay/{ms}` du simulateur de prise.
- Migration et retour arrière (L5.4, REC31, ARB-R60 et ARB-R61, ANO-145 à ANO-151) : `deploy/lab-check.sh migration`, joué par la CI après la
  restauration. Schéma plus récent que les images (version précédente relancée après une migration) : `migrate` sans
  effet, readiness en échec, heartbeat et interventions suspendus, commande refusée, puis readiness et interventions
  rétablies avec le schéma attendu. Migration en échec : Web et worker non relancés, schéma intact, puis version
  précédente relancée ; historique remis si un contrôle échoue. Guide
  d'exploitation §6 : retour arrière selon le cas, base intacte ou restauration requise (REQ-DEP04).
- Campagne de sécurité (REC28, REC30, ARB-R64, ARB-R65, #42) : `SecurityTests` éprouve toutes les routes et tous les formulaires ; le smoke test
  cherche les secrets dans les journaux, la configuration et les images ; grille et synthèse OWASP dans
  `Docs/Preuves/securite.md`.
- Écoconception (REC34, ARB-R66, ARB-R67, #43) : `deploy/eco-check.mjs`, joué par la CI, mesure dans un vrai navigateur le
  poids des pages à froid, les actualisations, onglet masqué compris, et le premier affichage sur mobile ; le jeu de charge mesure le
  stockage et la collecte ; textes compressés par le proxy. Résultats dans `Docs/Preuves/ecoconception.md`.
- Observateur extérieur (REC35, ARB-R68, #44) : le worker signale HomeOps vivant à Healthchecks.io toutes les 60 s, si la
  readiness du Web répond ; adresse dans le secret `heartbeat_url`, vide sans observateur ; alerte par courriel après 3 min
  sans signal. Essayé : arrêt du Web, du worker, coupure d'alimentation. Guide d'exploitation, §10 ; réel déjà installé :
  `new-secrets.ps1 -Real` avant la mise à jour, qui crée ce secret vide.
- REC27 prouvée (#45) : un incident ancien garde son résumé, sa chronologie et ses notes une fois ses résultats purgés,
  en base et sur sa fiche ; purge des résultats mesurée par lots de 1000.
- Journal du connecteur dans la sauvegarde (REC29, REQ-B04, ARB-R70, #46) : copie cohérente tenue par le connecteur,
  ajoutée à l'archive après la base, une fois passé le délai de réception d'une intervention récente (ANO-183),
  sauvegarde refusée si le journal existe sans copie (`connector_journal` au manifeste) ; `restore-journal <archive>` la repose sur un hôte
  piloté perdu, refusée si un journal existe. `deploy/lab-check.sh restore` simule la perte totale de l'hôte et affiche
  RPO et RTO. Le service `backup` monte le volume `connector-data`.

- Diagnostic et manuels (REC36, REQ-OPS03) : chaque ligne du Web écrite pendant une requête porte sa référence
  (`RequestId`, portées de la console) ; guide d'exploitation §7 : de la référence aux journaux, à l'audit et à
  l'intervention ; guide utilisateur (`Docs/Guide-utilisateur.md`) : installation, services, états, maintenance,
  commandes, énergie, récupération du compte, signalement ; essai sur clone vierge, défauts corrigés (ANO-185) ;
  revue (ANO-187) ; téléchargement fait sans accord pendant l'essai, signalé (ANO-186) ; second essai sans construction
  ni téléchargement, précisions des guides (ANO-188).

**Changements**
- Images de base (Dependabot, empreintes vérifiées) : PostgreSQL 17.12 (base et sauvegarde, #33, #30), ASP.NET
  10.0.16 (#35), SDK .NET 10.0.405 (#36), relais de capture mailpit 1.34.1 (#34).

**Correctifs**
- Purge quotidienne : audit de plus de 90 jours et sessions expirées (ANO-168). Suivi d'une intervention et page hors ligne
  silencieux onglet masqué (ANO-167). Profil : « aucune autre depuis 90 jours » au lieu d'un tiret (ANO-173).
- App installée : un formulaire envoyé hors réseau ramène, par une lecture, à la page qui le portait, hors ligne puis
  rechargée seule au retour du réseau ; jamais rejoué. Il laissait l'app sur la page d'erreur du navigateur, sans bouton
  (ANO-124, ARB-R53, trouvé à la recette sur l'iPhone). Une adresse réservée aux formulaires, lue, mène à l'accueil au lieu
  d'une page vide (ANO-125). `Referrer-Policy` : `same-origin` (#25).
- Retouches du design Organique après les essais de l'utilisateur : vignettes Disponibles, Indisponibles et Inconnus
  centrées sous le cœur de l'orbite, et non plus sous la carte Énergie (ANO-152) ; filtres des incidents sur une colonne
  sur téléphone, le champ « Au » débordait (ANO-153) ; champs de date à la taille d'une date, valeur calée à gauche
  (ANO-154).
- Sécurité (ANO-155 à ANO-159, ANO-161 à ANO-163, #42) : caractère nul refusé (400) ; échecs et verrouillage au changement de mot de passe audités ;
  requêtes limitées à 64 Kio ; erreurs en Problem Details sous `/api`, référence seule ailleurs, 503 si la base ne répond
  pas ; aucune page conservée par le navigateur.
- Guide d'exploitation §10 : en fin de session, arrêter le lab avant de mettre son contrôle en pause, sinon un dernier
  signal le réactive et il alerte (ANO-180, #45).
- Service suspendu depuis plus de 30 jours : état « Données périmées » et sondes « surveillance suspendue », au lieu
  d'« En attente d'une observation » et « première observation à venir », une fois son dernier résultat purgé (ANO-181, #45).

## [0.4.0] — 2026-12-07 — Lot L4 « Énergie et interfaces »

Commit `7dc5b2f` · migration `20261205191523_EnergyCheck` (MPD v1.5, spec v1.9) · recettes REC26, REC21 à REC24 sur
simulateur, REC25 et REC32 partielles · 251 méthodes de test (351 cas), CI verte.

**Ajouts**
- Calculs énergétiques, domaine partagé sans interface (`HomeOps.Data.Energy`, ARB-R27 à ARB-R31) :
  - relevés validés : première référence, remise à zéro du compteur sans delta, relevés invalides ou en erreur sans delta, intervalles impossibles écartés ;
  - énergie des 24 h glissantes et de 7 ou 30 jours dans le fuseau de l'instance : répartition estimée à minuit sans trou, jours de 23 ou 25 h, complétude ;
  - courbe de puissance par tranches de 5 min, avec trous ;
  - coût estimatif au tarif actuel ;
  - purge à 30 jours de l'historique énergétique (#18).
- Source et relevés énergétiques (ARB-R32 à ARB-R36, migration `20261205191523_EnergyCheck`, MPD v1.5, spec v1.9) :
  - Réglages « Énergie » : prise testée par le worker à l'activation ou au changement d'adresse ou de mot de passe (table
    technique `energy_check`, 8 s au plus), son identité désignant la source ; une autre prise ou un autre mode ouvre une
    nouvelle source, le retour à une prise connue reprend son historique ; puissance maximale exigée à l'activation (contrainte
    `ck_energy_source_enabled`) ; tarif, puissance et désactivation sans test ;
  - mot de passe de la prise en écriture seule, chiffré par Data Protection du Web, lu par le worker sur les clés en
    lecture seule (image du worker sur aspnet) ; jamais envoyé à une autre adresse ni à une autre prise (Digest seulement
    si le realm est l'identité attendue) ;
  - lecture toutes les 60 s par le worker : deux GET, Digest SHA-256 seulement, corps de 64 Kio au plus, politique réseau
    des sondes (port 80) ; aucune commande envoyée à la prise ; une autre prise à l'adresse donne un relevé en erreur
    `IDENTITY_CHANGED` ;
  - purge des tests de prise et des sources désactivées depuis 30 jours sans historique ;
  - prise Shelly PM1 simulée dans le lab (image `pm1-sim`) : REC21 à REC24 recettées sur simulateur, recette sur une
    vraie prise à faire (#19).
- Consultation de l'énergie (ARB-R37 à ARB-R39) :
  - carte de la vue d'ensemble : puissance actuelle, énergie du jour, coût estimatif au tarif actuel, fraîcheur ; sans
    prise, lien vers les Réglages ;
  - détail `/energy` sur 24 h (courbe par tranches de 5 min, pic, couverture), 7 ou 30 jours (barres quotidiennes, jours
    partiels, parts estimées) ; trous hachurés, jamais à zéro ; jours non mesurés et part rattachée à aucun jour signalés ;
    graphiques SVG rendus par le serveur, avec résumé chiffré et tableau des valeurs, par tranche ou par jour ;
  - badges « Données simulées », « Mesure périmée », « Collecte désactivée » ; autres sources consultables une à une,
    jamais additionnées ;
  - `GET /api/energy` (période, source facultative) : puissance, énergie, coût et qualité, 289 points ou 30 jours au plus,
    erreurs en Problem Details ; aucune route de commande de la prise (#20).
- Kiosque et actualisation automatique (ARB-R42) :
  - kiosque réel : synthèse réduite calculée par le serveur (services avec mode et disponibilité, incidents actifs,
    avertissements, dernière actualisation, énergie et ses badges), sans notes, adresses, sondes, détails Docker, identité
    de la prise ni lien vers l'administration ; `GET /api/kiosk` sert la même synthèse en JSON, dates UTC en Z ;
  - vue d'ensemble et kiosque actualisés toutes les 15 s par un seul fragment HTML rendu par le serveur (`GET /summary`,
    `GET /kiosk/summary`, jamais mis en cache) : pause, heure de la dernière mise à jour, arrêt onglet masqué et reprise au
    retour, focus gardé, annonce vocale des seuls changements de comptes et d'avertissements, page rechargée vers la
    connexion ou l'activation quand la session tombe ;
  - l'actualisation automatique ne repousse pas l'inactivité de 30 min de la session administrateur (DEC03), même celle
    d'un kiosque ouvert dans le même navigateur (#21).
- PWA, mobile et accessibilité (ARB-R45 à ARB-R47) :
  - manifeste et icônes servis par l'application, sans session ; aucune erreur d'installabilité relevée par Chromium en
    HTTPS, l'installation sur téléphone restant à vérifier ; la navigation web reste le parcours de référence ; couleur de
    la barre du navigateur suivant le thème affiché ;
  - service worker réduit à la page hors ligne et à ses ressources anonymes : aucune réponse authentifiée, commande ni
    secret en cache ; réseau coupé ou serveur arrêté derrière le proxy, une navigation affiche « HomeOps est injoignable »,
    qui se recharge seule à l'adresse demandée au retour du serveur, kiosque compris ; aucune action n'est mise en file ni
    rejouée ;
  - échantillon RGAA dans les trois thèmes : contrastes, clavier, focus, 320 px, zoom 200 %, formulaires, mouvement réduit,
    kiosque ([accessibilite.md](Docs/Preuves/accessibilite.md)) ; lecteur d'écran, iPhone et écran du kiosque réels à faire ;
  - guide d'exploitation : le certificat HTTPS doit être approuvé par chaque appareil, faute de quoi ni page hors ligne ni
    installation (#22).

**Changements**
- Worker sur l'image aspnet, avec le cadre partagé d'ASP.NET Core au lieu du paquet `Microsoft.Extensions.Hosting`, pour
  déchiffrer le mot de passe de la prise (ARB-R33, #19).

**Correctifs** (trouvés par les revues indépendantes, les tests et les vérifications visuelles, avant fusion) : ANO-071 à
ANO-113 (fiches ANO-080 : retour à une prise connue, ANO-081 : mot de passe de la prise, ANO-102 : inactivité contournée
par le kiosque) ; ANO-114, une preuve inexacte de REC25, est corrigée avec la version.

**Compatibilité** : une migration additive ; le worker monte les clés Data Protection du Web en lecture seule
(`HomeOps:DataProtectionKeysPath`) ; suivi énergétique facultatif, l'adresse de la prise et son port 80 devant être
autorisés par `HomeOps:Targets` ; mode simulé (`HomeOps:Energy:Simulated`) admis seulement dans le lab ; certificat HTTPS
de l'instance à approuver sur chaque appareil pour la PWA (guide d'exploitation, §2).

**Limites** : REC21 à REC24 prouvées sur la prise simulée, recette sur une vraie prise à faire (ARB-R34) ; lecteur
d'écran, installation sur iPhone via le VPN et écran réel du kiosque à vérifier (REC25 et REC32 partielles) ; une PWA
installée s'ouvre sur la vue d'ensemble, le kiosque reste un onglet ouvert sur `/kiosk` (ARB-R47).

**Retour arrière** : le Web et le worker 0.3.0 refusent le schéma 0.4.0 (REQ-DEP02) ; revenir à 0.3.0 en restaurant,
avec ses images, la sauvegarde prise avant la mise à jour (guide d'exploitation, §6). Le service worker de 0.4.0 reste
actif dans les navigateurs, sans effet sur les pages puisque le réseau passe d'abord, jusqu'à l'effacement des données du
site (ARB-R47).

## [0.3.0] — 2026-12-04 — Lot L3 « Pilotage »

Commit `4e32385` · migrations `20261203094847_ContainerCheck` et `20261204091203_RecoveryMode` (MPD v1.4) · recettes
REC17 à REC20, REC29 partielle · 168 méthodes de test (236 cas), CI verte.

**Ajouts**
- Connecteur Docker : API privée en mTLS (état d'un conteneur, opérations, relecture du journal), certificat client
  épinglé, liste des identifiants complets autorisés, conteneurs de HomeOps refusés, API Docker 1.44 figée ; journal
  SQLite validé sur disque avant l'appel à Docker, opération exécutée une seule fois, UNKNOWN après une interruption,
  conservation de 30 jours ; image `connector`, réseau de pilotage et cible sacrificielle dans le lab (#13).
- Association d'un conteneur à un service, vérifiée par le worker auprès du connecteur (table technique
  `container_check`, spec v1.8) ; refus affichés avec leur motif et audités ; état des conteneurs associés relevé toutes
  les 30 s (#14).
- Interventions Docker : démarrer, arrêter ou redémarrer après confirmation de l'action et de la cible ; arrêt protégé
  par une maintenance ou une suspension enregistrée avec la mise en file ; une intervention bloquante par conteneur, clé
  d'idempotence ; envoi par le worker, réponse perdue relue dans le journal sans second envoi, UNKNOWN bloquant si
  l'issue est invérifiable ; suivi à l'écran ; commandes et refus audités ; résultat sans effet sur les incidents (#15).
- Exploitation du pilotage : mode de récupération posé par la restauration, rien n'est envoyé avant le rapprochement
  des interventions restaurées avec le journal du connecteur (`end-recovery`) ; levée contrôlée du verrou d'une
  intervention UNKNOWN (`release-intervention`) ; journal du connecteur daté, un journal recréé ne prouvant jamais la
  non-réception ; worker déclaré arrêté dès un arrêt propre ; guide d'exploitation (#16).
- Registre des preuves de certification, journal des versions, registre des anomalies, cahier de recette, journal des
  décisions, suivi du projet ; modèle de ticket d'anomalie (#12).

**Changements**
- Dépendance Microsoft.Data.Sqlite 10.0.15 (avec SQLitePCLRaw 2.1.13), signatures vérifiées (#13).
- Test du remplacement de cible pour un incident OPEN, en plus d'ACKNOWLEDGED (REC05, #12).
- Restauration refusée tant que le Web ou le worker est connecté à la base (#16).

**Correctifs** (trouvés par les revues indépendantes, les tests et les essais, avant fusion) : ANO-033 à ANO-070
(fiches ANO-049 : association concurrente, ANO-058 : audit des interventions, ANO-060 : journal du connecteur recréé,
ANO-068 : fin de récupération attribuée).

**Compatibilité** : nouveau service `connector` sur l'hôte piloté (socket Docker, secrets `connector_cert`,
`connector_key`, `connector_allowlist`, configuration `Connector:*`) ; configuration `HomeOps:Connector` du worker et
secrets `worker_cert`, `worker_key` ; deux migrations additives. Une archive antérieure à 0.3.0 n'est plus restaurable
(ARB-R23) : sauvegarder de nouveau après la mise à jour.

**Limites** : journal du connecteur hors de la sauvegarde (L5, ARB-R25) ; REC29 partielle (réseau isolé, RPO et RTO sur
le matériel de référence) ; autorité privée du homelab à ajouter au magasin de confiance du worker (REQ-P02) ; pas
encore d'énergie, de kiosque complet ni de mobile.

**Retour arrière** : le Web et le worker 0.2.0 refusent le schéma 0.3.0 (REQ-DEP02) ; revenir à 0.2.0 en restaurant,
avec ses images, la sauvegarde prise avant la mise à jour (guide d'exploitation, §6).

## [0.2.0] — 2026-12-02 — Lot L2 « Surveillance »

Commit `ba54cc0` · migrations : aucune nouvelle (schéma `20261130183328_AuditAnonymousActor`) · recettes REC05 à REC16
(REC06, REC07, REC11 et REC15 partielles) · 110 méthodes de test (147 cas), CI verte.

**Ajouts**
- Inventaire : 20 services au plus, 3 sondes par service, nom unique, suppression en cascade confirmée par le nom (#4).
- Politique réseau des cibles `HomeOps:Targets` : rien par défaut, plages réservées refusées, réseaux de HomeOps exclus (#4, #7).
- Exécution des sondes HTTP, TCP et TLS par le worker : 5 en parallèle, contrôle immédiat, reprise étalée, erreur
  interne distincte, rétention de 30 jours (#7).
- Incidents au seuil d'échecs, rétablissement au seuil de réussites, modes maintenance et suspension, disponibilité
  agrégée, vue d'ensemble et écran Incidents avec prise en charge et notes (#9).
- Alertes par courriel par outbox (relances à 1 et 5 min, abandon à 15 min), épisodes d'expiration TLS, écran
  Réglages, courriel de test (#10) ; relais de capture dans le lab et relance des envois incertains (#11).

**Changements**
- CodeQL 4.39.5, mises à jour de CodeQL regroupées par Dependabot (#8).

**Correctifs** (trouvés par les revues indépendantes et les essais, avant fusion) : ANO-010 à ANO-032.

**Compatibilité** : configuration nouvelle `HomeOps:Targets`, `HomeOps:Smtp`, `HomeOps:PublicBaseUrl`,
`HomeOps:InstanceName`, `HomeOps:Environment` (manuel de déploiement à venir) ; aucune migration de données.

**Limites** : pas encore de pilotage Docker, d'énergie ni de kiosque complet ; autorité privée du homelab à ajouter au
magasin de confiance du worker (REQ-P02).

**Retour arrière** : schéma identique à 0.1.0, retour à l'image 0.1.0 sans restauration ; les données de surveillance
créées depuis restent en base.

## [0.1.0] — 2026-12-01 — Lot L1 « Fondation »

Commit `c6fe242` · migrations `20261130143948_Initial`, `20261130183328_AuditAnonymousActor` · recettes REC01 à REC04 ·
34 méthodes de test, CI verte.

**Ajouts**
- Solution .NET 10, modèle EF Core identique au MPD (vérifié par test), comptes de base distincts.
- Initialisation unique, connexion, verrouillage, sessions révocables, kiosque, récupération locale du compte.
- Images web, worker et backup construites sur des bases figées par digest ; commande de migration ; santé `live` et
  `ready`.
- Lab Docker Compose derrière un reverse proxy HTTPS ; sauvegarde chiffrée (age) et restauration éprouvée.
- CI : compilation, tests, CodeQL, images, SBOM, scan Grype, lab, smoke test et exercice de restauration.
- Socle visuel « HomeOps Organique » : thèmes clair, sombre et rouge, composants, écrans du L1.
- Processus : branches, pull requests, `main` protégé, fusion en un seul commit avec CI verte (#3).

**Correctifs** : ANO-001 à ANO-009.

**Limites** : interface limitée au compte, aux réglages d'apparence et au kiosque vide ; pas de surveillance.

**Retour arrière** : première version ; reprise par restauration d'une sauvegarde.

[Non publié]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/Kapetaine-dev/HomeOps/releases/tag/v0.1.0
