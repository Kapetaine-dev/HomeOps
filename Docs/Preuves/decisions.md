# Décisions, arbitrages et points de validation

Pièces P15 à P17 du dossier de certification (C3.1, C3.2.2, C3.4.1). Décisions **réelles** du projet, prises par le
porteur (commanditaire et responsable) sur proposition argumentée. Elles sont numérotées ARB-Rnn pour les distinguer du
cas simulé ARB01 du dossier ; les rôles simulés (RACI, management) restent ceux du dossier §4.2 à §4.6.

## Arbitrages

| ID | Date | Écart ou question | Options étudiées | Décision et motif | Impact |
|---|---|---|---|---|---|
| ARB-R01 | 2026-12-01 | Construire tous les écrans du design avant de poursuivre les lots ? | (a) tous les écrans d'abord ; (b) socle visuel puis écrans au fil des lots | (b) : thèmes, composants et écrans du L1 d'abord, chaque lot ajoute ses écrans ; évite des écrans sans données réelles | Socle visuel livré avant L2 |
| ARB-R02 | 2026-12-01 | Travailler sur `main` malgré une CI complète ? | (a) commits directs ; (b) branches, pull requests, `main` protégé | (b) : `main` toujours déployable, CI obligatoire et revue avant fusion ; deux exécutions CI avaient échoué sur `main` pendant L1 | Ruleset GitHub, PR #3 |
| ARB-R03 | 2026-12-01 | Fiabilité des dépendances téléchargées | Confiance par défaut ou vérification systématique | Accord explicite, version figée (digest, empreinte), provenance et signature vérifiées | Règle de `CLAUDE.md` ; images de base par digest, Grype par empreinte signée |
| ARB-R04 | 2026-12-01 | Deux PR Dependabot CodeQL en échec | Fusion séparée, ou regroupement | Regroupement des étapes CodeQL dans une PR, et à l'avenir par Dependabot | PR #8 |
| ARB-R05 | 2026-12-01 | Un refus de la politique réseau est-il une panne de la cible ? | Échec (incident, courriel) ou « non concluant » | Non concluant : un changement de politique ne déclenche pas d'alerte de panne | Interprétation à reporter dans la spec |
| ARB-R06 | 2026-12-02 | Client SMTP : bibliothèque ou code propre ? | MailKit (téléchargement) ou client minimal | Client minimal : aucun téléchargement, sait si le message a pu être accepté | Client testé contre un faux relais |
| ARB-R07 | 2026-12-02 | Courriel peut-être accepté puis connexion coupée | UNKNOWN définitif (pas de doublon) ou relance (doublon possible) | Relance : rater une alerte de panne est pire qu'un doublon, que DEC11 admet ; interprétation du §9 à préciser dans la spec | PR #11 |
| ARB-R08 | 2026-12-02 | Version du relais de capture du lab | v1.34.1 (publiée le 30/11) ou v1.34.0 (17/11) | v1.34.0 : délai de sûreté de 7 jours, comme pour Dependabot | PR #11 |
| ARB-R09 | 2026-12-02 | Journal du connecteur Docker | SQLite (paquet officiel) ou fichier maison | SQLite, comme la spec : moins de code, durabilité éprouvée | Lot L3 |
| ARB-R10 | 2026-12-02 | Preuves de certification : fin de projet ou au fil de l'eau ? | Rédaction finale ou registre tenu à chaque étape | Au fil de l'eau, avant L3 : les preuves réelles se perdent si on attend | Ce registre |
| ARB-R11 | 2026-12-02 | Documents de l'école dans un dépôt public ? | Versionnés ou locaux | Locaux seulement (`.gitignore`) | `Docs/Attendus TITRE/` exclu |

## Points de validation

Chaque pull request est fusionnée avec l'accord explicite du commanditaire, donné en séance de travail (par exemple
« Oui, fusionne », « Oui, dès que verte »), une fois la CI verte et la revue indépendante appliquée. Cet accord n'est pas
une revue GitHub : sa trace est la fusion elle-même et la description de la pull request, qui liste la revue appliquée.

| Date | Objet validé | Forme | Résultat |
|---|---|---|---|
| 2026-11-30 | Spécification v1.7 et MPD v1.2, finalisés au début du L1 (`d37cf46`) | Document de référence | Base du développement |
| 2026-12-01 | Référence d'interface « HomeOps Organique » | Choix du design à suivre | Socle visuel |
| 2026-12-01 | Processus de branches et protection de `main` | Accord en séance | PR #3 fusionnée |
| 2026-12-01 | L2.1 Inventaire | Accord en séance (fusion dès la CI verte) | PR #4 fusionnée |
| 2026-12-01 | L2.2 Exécution des sondes | idem | PR #7 fusionnée |
| 2026-12-01 | CodeQL regroupé | idem | PR #8 fusionnée |
| 2026-12-01 | L2.3 Incidents et modes | idem | PR #9 fusionnée |
| 2026-12-02 | L2.4 Alertes, épisodes TLS, réglages | idem | PR #10 fusionnée |
| 2026-12-02 | Clôture de L2 | idem | PR #11 fusionnée, version 0.2.0 |
| 2026-12-02 | Architecture du lot L3 | Accord sur la proposition | L3 à démarrer après les preuves |

## Écarts à reporter dans la spécification et le dossier

- §14.1 : le CRUD passe par des formulaires HTML MVC (routes `/services`, `/probes`, `/incidents`, `/settings`), pas
  par des routes `/api` JSON.
- §7.3 et §8.3 : une sonde TLS suit les épisodes de certificat et n'ouvre pas d'incident de disponibilité.
- §9 : une tentative incertaine est relancée et un courriel qui a pu partir ne finit jamais FAILED (ARB-R07).
- §15.1 : un refus de la politique réseau est « non concluant » (ARB-R05) ; les réseaux de HomeOps sont refusés par
  `HomeOps:Targets:Denied`.
- §12.4 : la maintenance démarre par un formulaire (durée, motif, bouton), sans dialogue de confirmation séparé.
