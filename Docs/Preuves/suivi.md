# Suivi du projet : planning réel et indicateurs

Pièce P15 du dossier de certification (C3.1, C3.2.1). Dates **réelles**, tirées de l'historique git et des pull
requests ; le planning prévisionnel et les charges estimées restent ceux du dossier (§2.9, §4.1).

## Méthode et outils

- **Méthode** : lots du plan de livraison (spec §21.3), découpés en étapes ; depuis la fin du lot L1, une branche et une
  pull request par étape ; tests automatisés, revue indépendante dont les défauts sont corrigés avant fusion ; CI verte
  obligatoire ; fusion en un seul commit avec l'accord du commanditaire ; version à la fin de chaque lot.
- **Outils** : GitHub (dépôt, pull requests, Actions, Dependabot, ruleset de `main`, secret scanning) ; .NET 10,
  PostgreSQL 17, Docker Desktop et Compose pour le lab ; Claude Code comme assistant de développement et pour les revues
  indépendantes par agents ; ce registre de preuves dans le dépôt.

## Planning réel

| Lot / étape | Début | Fin | Livraison | Recettes |
|---|---|---|---|---|
| L0 Conception (périmètre, spec v1.0 à v1.6, MCD, MLD, MPD) | 2026-09-28 | 2026-11-04 | spec v1.6, `0e249c4` | — |
| L1 Fondation : solution, modèle, comptes et sessions ; spec v1.7 et MPD v1.2 finalisés | 2026-11-30 | 2026-11-30 | commits `387fb8e` à `d37cf46` | REC01–REC04 |
| L1 Fondation : images, CI, sauvegarde et restauration | 2026-12-01 | 2026-12-01 | commits `a9c3387` à `270dced` | — |
| Socle visuel | 2026-12-01 | 2026-12-01 | `d6f9bbd`, `f97ea02` | — |
| Processus : branches, PR, `main` protégé | 2026-12-01 | 2026-12-01 | PR #3 · **version 0.1.0** | — |
| L2.1 Inventaire des services et des sondes | 2026-12-01 | 2026-12-01 | PR #4 | REC05–REC07 |
| L2.2 Exécution des sondes par le worker | 2026-12-01 | 2026-12-01 | PR #7 | REC08, REC10, REC11 |
| L2.3 Incidents, modes, disponibilité agrégée | 2026-12-01 | 2026-12-01 | PR #9 | REC12–REC15 |
| L2.4 Alertes, épisodes TLS, réglages | 2026-12-02 | 2026-12-02 | PR #10 | REC09, REC16 |
| Clôture de L2 : relais de capture, envois incertains | 2026-12-02 | 2026-12-02 | PR #11 · **version 0.2.0** | REC16 (lab) |
| Preuves de certification | 2026-12-02 | 2026-12-02 | PR #12, puis tenues à chaque étape | — |
| L3.1 Connecteur Docker | 2026-12-03 | 2026-12-03 | PR #13 | REC17, REC20 (connecteur) |
| L3.2 Association d'un conteneur ; spec v1.8 et MPD v1.3 | 2026-12-03 | 2026-12-03 | PR #14 | REC17 |
| L3.3 Interventions Docker | 2026-12-03 | 2026-12-04 | PR #15 | REC18–REC20 |
| L3.4 Levée d'un UNKNOWN, rapprochement après restauration, guide ; MPD v1.4 | 2026-12-04 | 2026-12-04 | PR #16 · **version 0.3.0** | REC20, REC29 (en partie) |
| L4.1 Calculs énergétiques | 2026-12-04 | 2026-12-04 | PR #18 | REC22–REC24 (calculs), REC26 (énergie) |
| L4.2 Source et relevés ; spec v1.9 et MPD v1.5 | 2026-12-05 | 2026-12-05 | PR #19 | REC21–REC24 (simulé), REC26 |
| L4.3 Consultation de l'énergie | 2026-12-06 | 2026-12-07 | PR #20 | REC21, REC23, REC24 (simulé), REC25 (en partie) |
| L4.4 Kiosque et actualisation | 2026-12-07 | 2026-12-07 | PR #21 | REC03, REC04, REC25 et REC32 (en partie) |
| L4.5 PWA, mobile, accessibilité | 2026-12-07 | 2026-12-07 | PR #22 · **version 0.4.0** | REC25, REC32 (en partie) |
| Lab ouvert au réseau local, pour les essais sur vrais appareils | 2026-12-08 | 2026-12-08 | PR #24 | REC25, REC32 (moyens) |
| L5 Exploitation | 2026-12-08 | — | en cours · version 1.0.0 prévue | REC25–REC36 |
| L5.1 Accès distant par Tailscale | 2026-12-08 | 2026-12-08 | PR #25 | REC25 (en partie) |
| L5.2 Déploiement réel | 2026-12-10 | 2026-12-10 | PR #31 | REC31, REC36 (en partie) |
| L5 Design Organique | 2026-12-10 | 2026-12-10 | PR #32 | REC25, REC32 (en partie) |
| L5.3 Jeu de charge et base de 30 jours | 2026-12-10 | 2026-12-10 | PR #37 | REC33 |
| L5.4 Migration et retour arrière | 2026-12-10 | 2026-12-10 | PR #38 | REC31 |
| L5 Retouches visuelles | 2026-12-10 | 2026-12-10 | PR #39 | REC25, REC32 (en partie) |
| L5 Champs de date | 2026-12-10 | 2026-12-10 | PR #40 | REC25 (en partie) |
| L5 Sécurité | 2026-12-11 | 2026-12-11 | PR #42 | REC28, REC30 |
| L5 Écoconception | 2026-12-11 | 2026-12-11 | PR #43 | REC34 (en partie), REC33 |
| L5 Observateur extérieur | 2026-12-11 | 2026-12-11 | PR #44 | REC35 |
| L5 Rétention d'un incident ancien | 2026-12-12 | 2026-12-12 | PR #45 | REC27 |
| L5 Journal du connecteur dans la sauvegarde | 2026-12-12 | 2026-12-12 | PR #46 | REC29 |
| L5 Diagnostic et manuels | 2026-12-12 | 2026-12-12 | PR #47 | REC36 |
| L5 Mises à jour Dependabot | 2026-12-12 | 2026-12-12 | PR #30, #33, #34, #35, #36 | — |
| L5 Second essai des manuels | 2026-12-12 | 2026-12-12 | PR #49 | REC36 |

## Indicateurs

| Indicateur | 0.1.0 | 0.2.0 | 0.3.0 | 0.4.0 | Cible |
|---|---|---|---|---|---|
| Recettes vertes (sur 36) | 4 | 12 | 16 | 17, et 4 sur simulateur | 36 à la version 1.0.0 |
| Méthodes de test automatisé | 34 | 110 (147 cas) | 168 (236 cas) | 251 (351 cas) | croissance à chaque étape |
| Pull requests fusionnées avec CI verte (cumul) | 2 sur 2 | 8 sur 8 | 13 sur 13 | 19 sur 19 | 100 % |
| Exécutions CI en échec sur `main` | 2 (`54082ae`, `d6f9bbd`) | 0 | 0 | 0 | 0, garanti par la protection de `main` |
| Anomalies consignées et corrigées (par version) | 9, présentes sur `main` | 23, toutes avant fusion | 38, toutes avant la version (ANO-060 : limite connue de L3.3, corrigée en L3.4) | 44 : 43 avant fusion, ANO-114 (preuve de REC25) avec la version | corrigées avant fusion |
| Anomalies P1 ouvertes | 0 | 0 | 0 | 0 | 0 |
| Anomalies en production | — | — | — | — | aucun déploiement réel à ce jour |
| Durée de l'exercice de restauration (CI) | 13 s | 13–14 s | 13–14 s, avec rapprochement | 13–14 s | RTO 60 min (DEC13) |
| Vulnérabilités critiques des images | 0 non traitée, 2 exceptions motivées | 0 non traitée, 2 exceptions motivées | 0 non traitée, 2 exceptions motivées (image `connector` comprise) | 0 non traitée, 2 exceptions motivées (image `pm1-sim` comprise) | 0 non traitée (bloquant en CI) ; exceptions dans `.grype.yaml` |
