# Registre des preuves de certification

HomeOps est le projet support du titre RNCP39583 « Expert en développement logiciel ». Ce registre relie chaque
livrable attendu par le règlement de certification aux pièces du dossier
([HomeOps-DOSSIER-CERTIFICATION.docx](../HomeOps-DOSSIER-CERTIFICATION.docx), P01 à P22) et à leur emplacement. Il est
tenu à jour à chaque étape. Les arguments sont dans le dossier ; ici figurent les **preuves de réalisation**.

**États** : *fait* · *en cours* (alimenté à chaque étape) · *à produire* (moment prévu).

## Pièces tenues dans le dépôt

| Fichier | Contenu | Pièces |
|---|---|---|
| [CHANGELOG.md](../../CHANGELOG.md) | Journal des versions déployées et de leurs correctifs | P22 |
| [anomalies.md](anomalies.md) | Processus de collecte, registre et fiches d'anomalie réelles | P13, P20 |
| [recette.md](recette.md) | Exécution du cahier de recette REC01 à REC36, par version | P11, P13 |
| [decisions.md](decisions.md) | Arbitrages, points de validation, écarts à reporter dans la spec | P15–P17 |
| [suivi.md](suivi.md) | Méthode, outils, planning réel et indicateurs | P15 |
| [accessibilite.md](accessibilite.md) | Échantillon RGAA : méthode, résultats, limites | P12 |
| [ecoconception.md](ecoconception.md) | Mesures REC34, premier affichage, choix d'écoconception | P10, P12 |
| [securite.md](securite.md) | Grille de la campagne REC28 et synthèse OWASP Top 10:2025 | P12 |

## BC01 — Cadrer le projet (oral, 30 min)

| Livrable attendu | Pièce | Emplacement | État |
|---|---|---|---|
| Parties prenantes, analyse de la demande, objectifs et enjeux | P01, P02 | Dossier §2.1–2.3, spec §2 | fait |
| Opportunités et menaces | P04 | Dossier §2.5–2.6 | fait |
| Démarche d'audit, diagnostic de l'existant | P03 | Dossier §2.4 | fait |
| Cartographie des risques, référentiel d'évaluation et de suivi, indicateurs de contrôle | P05 | Dossier §2.7, spec §21.2 | fait |
| Méthode de recherche, sources et outils de veille | P06 | Dossier §2.8 | fait |
| Étude comparative des solutions | P06 | Dossier §2.8, spec §4.3 | fait |
| Ressources, cahier des charges fonctionnel, charge, coûts, budget | P01, P07 | Dossier §2.9, spec | fait |
| Schémas d'architecture, préconisations, argumentaire | P08, P02 | Spec §3–4, §13–14 ; dossier §2.10 | fait |
| Support de présentation | — | — | à produire (avant l'épreuve) |

## BC02 — Concevoir et développer (écrit, 30 pages + code)

| Livrable attendu | Pièce | Emplacement | État |
|---|---|---|---|
| Protocole d'intégration continue | P09 | [.github/workflows/ci.yml](../../.github/workflows/ci.yml), [CLAUDE.md](../../CLAUDE.md), ruleset de `main` | fait |
| Protocole de déploiement continu | P09, P14 | Lab éphémère déployé et contrôlé à chaque PR (smoke test, restauration) | en cours : promotion vers un environnement réel à documenter (manuel de mise à jour) |
| Critères de qualité et de performance | P10, P12 | CI (tests, CodeQL, Grype) ; couverture et mesures de performance ; [jeu de charge](recette.md#jeu-de-charge-rec33) (REC33) | [ecoconception.md](ecoconception.md) (REC34) ; en cours : couverture de code |
| Architecture maintenable, frameworks et paradigmes | P08, P10 | `src/`, spec §3–4 | fait |
| Présentation d'un prototype | P01, P10 | Design « HomeOps Organique », écrans livrés | fait |
| Jeu de tests unitaires couvrant une fonctionnalité | P11 | Unitaires : `TargetTests`, `SmtpSettingsTests` ; intégration sur PostgreSQL réel : `ObservationTests` (REC12) | fait ; tests unitaires purs à renforcer |
| Mesures de sécurité | P12 | Spec §15 ; politique réseau, sessions, CSP, CodeQL, Grype ; fiche ANO-016 ; connecteur Docker (mTLS épinglé, liste, conteneurs HomeOps refusés) ; [securite.md](securite.md) : campagne REC28 et synthèse OWASP | fait |
| Accessibilité | P12 | [accessibilite.md](accessibilite.md) : échantillon RGAA dans les trois thèmes (contrastes, clavier, focus, 320 px, zoom, formulaires, mouvement, kiosque) | en cours : lecteur d'écran et téléphone réels |
| Historique des versions | P22 | [CHANGELOG.md](../../CHANGELOG.md) ; tags et releases GitHub `v0.1.0`, `v0.2.0`, `v0.3.0`, `v0.4.0` | fait |
| Dernière version fonctionnelle | P10 | `main`, version 0.4.0 | en cours |
| Cahier de recette | P13 | Spec §20.2 et [recette.md](recette.md) | en cours |
| Plan de correction des bogues | P13 | [anomalies.md](anomalies.md) | en cours |
| Manuels de déploiement, d'utilisation, de mise à jour | P14 | README (développement, sauvegarde) ; [guide d'exploitation](../Guide-exploitation.md) (réseau, secrets, sauvegarde, restauration, opérations UNKNOWN, mises à jour) | en cours : guide utilisateur et installation sur le matériel réel en L5 |

## BC03 — Coordonner et piloter (oral, 45 min, démonstration)

| Livrable attendu | Pièce | Emplacement | État |
|---|---|---|---|
| Méthodologie, planning détaillé, ressources, outil de suivi | P15 | [suivi.md](suivi.md) ; GitHub (PR, Actions) | en cours |
| Cas d'arbitrage | P16 | [decisions.md](decisions.md) (réels) ; ARB01 du dossier (simulé) | fait |
| Affectation des missions, styles managériaux, outils de communication | P16 | Dossier §4.2, §4.5 (RACI et MAN01 simulés) | fait |
| Grille d'évaluation et plan de développement des compétences | P16 | Dossier §4.6 (simulé) | fait |
| Comptes rendus, points de validation, indicateurs de satisfaction | P17 | [decisions.md](decisions.md) ; CR01 du dossier | en cours : comptes rendus de lot et indicateurs de satisfaction |
| Démonstration de la dernière version | P17 | Lab Compose | à produire (script de démonstration avant l'épreuve) |

## BC04 — Maintenir en condition opérationnelle (écrit, 20 pages)

| Livrable attendu | Pièce | Emplacement | État |
|---|---|---|---|
| Processus de mise à jour des dépendances | P18 | [.github/dependabot.yml](../../.github/dependabot.yml), règle de `CLAUDE.md`, PR #2, #8, ARB-08 | fait |
| Système de supervision | P19 | Santé `live`/`ready`, heartbeat du worker, courriels en difficulté ; heartbeat externe en L5 | en cours |
| Processus de collecte et de consignation des anomalies | P20 | [anomalies.md](anomalies.md), modèle de ticket GitHub | fait |
| Fiche de consignation d'une anomalie | P20 | Fiches ANO-016, ANO-021, ANO-027 | fait |
| Traitement d'une anomalie | P20 | Fiche ANO-021 : reproduction, cause, correctif, test, PR #9 | fait |
| Recommandations d'amélioration | P21 | Dossier §5.6 | à produire à partir des mesures (L5) |
| Exemplaire du journal de version | P22 | [CHANGELOG.md](../../CHANGELOG.md) | fait |
| Problème résolu avec le support client | P21 | SUP-SIM01 du dossier (simulé) | fait (simulation), à remplacer par un cas réel s'il survient |
