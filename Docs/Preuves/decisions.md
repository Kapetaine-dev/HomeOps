# Décisions, arbitrages et points de validation

Pièces P15 à P17 du dossier de certification (C3.1, C3.2.2, C3.4.1). Décisions **réelles** du projet, prises par le
porteur (commanditaire et responsable) sur proposition argumentée ; les rôles simulés (RACI, management) restent ceux
du dossier §4.2 à §4.6.

## Arbitrages

| ID | Date | Écart ou question | Options étudiées | Décision et motif | Impact |
|---|---|---|---|---|---|
| ARB-01 | 2026-12-01 | Construire tous les écrans du design avant de poursuivre les lots ? | (a) tous les écrans d'abord ; (b) socle visuel puis écrans au fil des lots | (b) : thèmes, composants et écrans du L1 d'abord, chaque lot ajoute ses écrans ; évite des écrans sans données réelles | Socle visuel livré avant L2 |
| ARB-02 | 2026-12-01 | Travailler sur `main` malgré une CI complète ? | (a) commits directs ; (b) branches, pull requests, `main` protégé | (b) : `main` toujours déployable, CI obligatoire et revue avant fusion | Ruleset GitHub, PR #3 |
| ARB-03 | 2026-12-01 | Fiabilité des dépendances téléchargées | Confiance par défaut ou vérification systématique | Accord explicite, version figée (digest, empreinte), provenance et signature vérifiées | Règle de `CLAUDE.md` ; images par digest, Grype par empreinte signée |
| ARB-04 | 2026-12-01 | Deux PR Dependabot CodeQL en échec | Fusion séparée, ou regroupement | Regroupement des étapes CodeQL dans une PR, et à l'avenir par Dependabot | PR #8 |
| ARB-05 | 2026-12-01 | Un refus de la politique réseau est-il une panne de la cible ? | Échec (incident, courriel) ou « non concluant » | Non concluant : un changement de politique ne déclenche pas d'alerte de panne | Écart d'interprétation à reporter dans la spec |
| ARB-06 | 2026-12-02 | Client SMTP : bibliothèque ou code propre ? | MailKit (téléchargement) ou client minimal | Client minimal : aucun téléchargement, sait si le message a pu être accepté (UNKNOWN exact) | Client testé contre un faux relais |
| ARB-07 | 2026-12-02 | Courriel peut-être accepté puis connexion coupée | UNKNOWN définitif (pas de doublon) ou relance (doublon possible) | Relance, conforme à DEC11 : rater une alerte de panne est pire qu'un doublon | PR #11 |
| ARB-08 | 2026-12-02 | Version du relais de capture du lab | v1.34.1 (2 jours) ou v1.34.0 (15 jours) | v1.34.0 : délai de sûreté de 7 jours, comme pour Dependabot | PR #11 |
| ARB-09 | 2026-12-02 | Journal du connecteur Docker | SQLite (paquet officiel) ou fichier maison | SQLite, comme la spec : moins de code, durabilité éprouvée | Lot L3 |
| ARB-10 | 2026-12-02 | Preuves de certification : fin de projet ou au fil de l'eau ? | Rédaction finale ou registre tenu à chaque étape | Au fil de l'eau, avant L3 : les preuves réelles se perdent si on attend | Ce registre |
| ARB-11 | 2026-12-02 | Documents de l'école dans un dépôt public ? | Versionnés ou locaux | Locaux seulement (`.gitignore`) | `Docs/Attendus TITRE/` exclu |

## Points de validation

Chaque pull request est fusionnée avec l'accord explicite du commanditaire, une fois la CI verte et la revue
indépendante appliquée.

| Date | Objet validé | Forme | Résultat |
|---|---|---|---|
| 2026-11-30 | Spécification v1.7 et MPD v1.2 figés | Gel du document de référence | Base du développement |
| 2026-12-01 | Référence d'interface « HomeOps Organique » | Choix du design à suivre | Socle visuel |
| 2026-12-01 | Processus de branches et protection de `main` | « Oui, fusionne » | PR #3 fusionnée |
| 2026-12-01 | L2.1 Inventaire | « Oui, dès que verte » | PR #4 fusionnée |
| 2026-12-01 | L2.2 Exécution des sondes | « Oui, dès que verte » | PR #7 fusionnée |
| 2026-12-01 | CodeQL regroupé | « Oui, dès que verte » | PR #8 fusionnée |
| 2026-12-01 | L2.3 Incidents et modes | « Oui, dès que verte » | PR #9 fusionnée |
| 2026-12-02 | L2.4 Alertes, épisodes TLS, réglages | « Oui, dès que verte » | PR #10 fusionnée |
| 2026-12-02 | Clôture de L2 | « Oui, dès que verte » | PR #11 fusionnée, version 0.2.0 |
| 2026-12-02 | Architecture du lot L3 | Validation de la proposition | L3 lancé |

## Écarts à reporter dans la spécification et le dossier

- §14.1 : le CRUD passe par des formulaires HTML MVC (routes `/services`, `/probes`, `/incidents`, `/settings`), pas
  par des routes `/api` JSON.
- §7.3 et §8.3 : une sonde TLS suit les épisodes de certificat et n'ouvre pas d'incident de disponibilité.
- §9 et DEC11 : une tentative incertaine est relancée ; un courriel qui a pu partir ne finit jamais FAILED (ARB-07).
- §15.1 : un refus de la politique réseau est « non concluant » (ARB-05) ; les réseaux de HomeOps sont refusés par
  `HomeOps:Targets:Denied`.
- §12.4 : la maintenance démarre par un formulaire (durée, motif, bouton), sans dialogue de confirmation séparé.
