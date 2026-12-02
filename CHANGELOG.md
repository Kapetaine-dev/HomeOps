# Journal des versions

Versions déployées de HomeOps (C4.3.2), distinct de l'historique de révision de la spécification. Chaque version
indique sa date, son commit sur `main`, ses migrations, les recettes couvertes et les correctifs, avec le renvoi aux
fiches d'anomalie ([Docs/Preuves/anomalies.md](Docs/Preuves/anomalies.md)). Les images sont reconstruites et scannées
par la CI à chaque version ; elles ne sont pas publiées sur un registre.

## [Non publié]

- Registre des preuves de certification, journal des versions, registre des anomalies, cahier de recette, journal des
  décisions et suivi du projet ; modèle de ticket d'anomalie.

## [0.2.0] — 2026-12-02 — Lot L2 « Surveillance »

Commit `ba54cc0` · migrations : aucune nouvelle (schéma `20261130183328_AuditAnonymousActor`) · recettes REC05 à REC16 ·
110 méthodes de test (147 cas), CI verte.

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

**Compatibilité** : configuration nouvelle `HomeOps:Targets`, `HomeOps:Smtp`, `HomeOps:PublicBaseUrl` (manuel de
déploiement à venir) ; aucune migration de données.

## [0.1.0] — 2026-12-01 — Lot L1 « Fondation »

Commit `c6fe242` · migrations `20261130143948_Initial`, `20261130183328_AuditAnonymousActor` · recettes REC01 à REC04 ·
34 méthodes de test, CI verte.

**Ajouts**
- Solution .NET 10, modèle EF Core identique au MPD (vérifié par test), comptes de base distincts.
- Initialisation unique, connexion, verrouillage, sessions révocables, kiosque, récupération locale du compte.
- Images web, worker et backup figées par digest ; commande de migration ; santé `live` et `ready`.
- Lab Docker Compose derrière un reverse proxy HTTPS ; sauvegarde chiffrée (age) et restauration éprouvée.
- CI : compilation, tests, CodeQL, images, SBOM, scan Grype, lab, smoke test et exercice de restauration.
- Socle visuel « HomeOps Organique » : thèmes clair, sombre et rouge, composants, écrans du L1.
- Processus : branches, pull requests, `main` protégé, fusion en un seul commit avec CI verte (#3).

**Correctifs** : ANO-001 à ANO-009.

[Non publié]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/Kapetaine-dev/HomeOps/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/Kapetaine-dev/HomeOps/releases/tag/v0.1.0
