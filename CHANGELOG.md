# Journal des versions

Versions livrées de HomeOps (C4.3.2), fusionnées sur `main` et taguées ; distinct de l'historique de révision de la
spécification. Chaque version indique sa date, son commit, ses migrations, les recettes couvertes, les correctifs (avec
renvoi aux fiches d'anomalie, [Docs/Preuves/anomalies.md](Docs/Preuves/anomalies.md)), ses limites et son retour arrière.
Les images de base sont figées par digest ; les images HomeOps sont reconstruites et scannées par la CI à chaque version,
sans publication sur un registre : aucun digest d'image livrée à ce jour.

## [Non publié]

- Registre des preuves de certification, journal des versions, registre des anomalies, cahier de recette, journal des
  décisions et suivi du projet ; modèle de ticket d'anomalie.
- Test du remplacement de cible pour un incident OPEN, en plus d'ACKNOWLEDGED (REC05).
- Connecteur Docker (L3.1) : API privée en mTLS (état d'un conteneur, opérations, relecture du journal), certificat
  client épinglé, liste des identifiants complets autorisés, conteneurs de HomeOps refusés, API Docker 1.44 figée ;
  journal SQLite validé sur disque avant l'appel à Docker, opération exécutée une seule fois, UNKNOWN après une
  interruption, conservation de 30 jours ; image `connector`, réseau de pilotage et cible sacrificielle dans le lab,
  contrôles du connecteur dans le smoke test (REC17, REC20 côté connecteur) ; correctifs avant fusion : ANO-033 à
  ANO-040.
- Dépendance : Microsoft.Data.Sqlite 10.0.15 (avec SQLitePCLRaw 2.1.13), signatures vérifiées.
- Association d'un conteneur (L3.2, SRV-03) : identifiant complet saisi dans l'aperçu du service, vérifié par le worker
  auprès du connecteur par la table technique `container_check` (migration `20261203094847_ContainerCheck`, MPD v1.3,
  spec v1.8) ; refus du connecteur affichés avec leur motif et audités, révision périmée, conteneur déjà pris et opération
  bloquante refusés, liaison précédente conservée dans l'historique ; état des conteneurs associés relevé par le worker
  toutes les 30 s, inconnu sans réponse ou sans relevé récent ; worker relié au connecteur dans le lab, association dans le
  smoke test (REC17) ; correctifs avant fusion : ANO-041 à ANO-049 (fiche ANO-049 : association concurrente d'un service
  sans liaison).
- Interventions Docker (L3.3, PIL-01 à PIL-03) : démarrer, arrêter ou redémarrer le conteneur associé après une
  confirmation de l'action et de la cible ; arrêt protégé par une maintenance ou une suspension enregistrée avec la mise en
  file, protection jamais levée par un démarrage ; une intervention bloquante par conteneur, clé d'idempotence créée à
  l'affichage, révision de la liaison contrôlée ; envoi par le worker au connecteur, réponse perdue relue dans le journal
  sans second envoi, non reçue après 3 min, UNKNOWN après 5 min sans journal lisible, commande en file plus de 2 min
  close sans envoi ; suivi à l'écran (`/api/interventions/{id}`) ; résultat sans effet sur les incidents ; arrêt et
  démarrage depuis le Web dans le smoke test (REC18 à REC20) ; commandes et refus audités ; correctifs avant fusion :
  ANO-050 à ANO-059 (fiche ANO-058 : audit des interventions).
- Exploitation du pilotage (L3.4) : mode de récupération posé par la restauration dans la même transaction que la base
  (migration `20261204091203_RecoveryMode`, MPD v1.4) : ni commande ni courriel, commandes refusées et signalées dans le
  Web ; procédure locale `end-recovery` (image du worker) qui rapproche les interventions restaurées du journal du
  connecteur sans jamais les renvoyer, puis lève le mode ; levée contrôlée du verrou d'une intervention UNKNOWN
  (`release-intervention`) : worker arrêté, journal relu, opérateur et motif enregistrés et audités, historique
  conservé ; worker déclaré arrêté dès un arrêt propre ; référence d'une intervention indéterminée affichée ; guide
  d'exploitation ; levée d'un verrou et restauration avec commande et courriel en attente dans le lab (REC20, REC29 en
  partie). Le journal du connecteur garde sa date de création : absente d'un journal recréé depuis la demande, une
  opération est UNKNOWN `JOURNAL_RESET`, jamais « non reçue ». Restauration refusée Web ou worker connecté ; une archive
  antérieure à 0.3.0 n'est plus restaurable. Correctifs avant fusion : ANO-060 à ANO-070 (fiches ANO-060 : journal
  recréé, ANO-068 : fin de récupération attribuée).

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

[Non publié]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/Kapetaine-dev/HomeOps/releases/tag/v0.1.0
