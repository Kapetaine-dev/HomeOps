# Anomalies : processus, registre et fiches

Pièces P13 et P20 du dossier de certification (C2.3.2, C4.2.1, C4.2.2). Les anomalies ci-dessous sont **réelles** :
détectées pendant la réalisation, avant toute fusion dans `main`, puis corrigées et livrées par la chaîne CI/CD.

## Processus de collecte et de consignation

1. **Collecte** : une anomalie vient d'une revue indépendante avant fusion (règle du projet), d'un test automatisé ou de
   la CI, d'un essai dans le navigateur, de la supervision de HomeOps (readiness, heartbeat du worker, courriels en
   difficulté) ou d'un utilisateur, par le modèle de ticket GitHub « Anomalie »
   ([.github/ISSUE_TEMPLATE/anomalie.yml](../../.github/ISSUE_TEMPLATE/anomalie.yml)).
2. **Consignation** : une ligne dans le registre ci-dessous (identifiant ANO-nnn, version, source, impact) ; une fiche
   détaillée pour toute anomalie de sécurité ou d'intégrité.
3. **Qualification** (dossier §3.6) : impact parmi *sécurité*, *intégrité des données*, *blocage d'usage*,
   *dégradation*, *défaut mineur* ; priorité P1 (sécurité, intégrité, blocage : la fusion attend le correctif),
   P2 (dégradation : corrigée avant fusion ou dans la version suivante), P3 (mineur : planifiée).
4. **Traitement** : reproduction, si possible par un test qui échoue ; analyse de la cause ; correctif sur la branche ;
   test de non-régression vérifié en échec sans le correctif ; revue ; pull request avec CI verte ; mention dans le
   [journal des versions](../../CHANGELOG.md).

## Registre

| ID | Version | Source | Impact (priorité) | Anomalie | Correctif livré |
|---|---|---|---|---|---|
| ANO-001 | 0.1.0 | Revue | Sécurité (P1) | Sans proxy de confiance déclaré, les en-têtes X-Forwarded étaient crus de tout client | `a9c3387` |
| ANO-002 | 0.1.0 | Revue | Sécurité (P1) | Frontend Dockerfile (`# syntax`) non figé : chaîne d'approvisionnement non maîtrisée | `a9c3387` |
| ANO-003 | 0.1.0 | Revue | Dégradation (P2) | Dependabot proposait PostgreSQL 18, contraire à DEC01 (versions majeures figées) | `ff7ccd0` |
| ANO-004 | 0.1.0 | Revue | Intégrité (P1) | Restauration non atomique : une erreur laissait une base partielle | `3c1ff94` |
| ANO-005 | 0.1.0 | Revue | Dégradation (P2) | `lab-check.sh` non rejouable sur un lab déjà initialisé | `3c1ff94` |
| ANO-006 | 0.1.0 | Revue | Sécurité (P2) | Fichier temporaire d'archive laissé après une sauvegarde interrompue | `3c1ff94` |
| ANO-007 | 0.1.0 | Revue | Blocage d'usage (P2) | Après un échec de formulaire, le focus n'allait pas à l'erreur (accessibilité, REQ-ACC03) | `f97ea02` |
| ANO-008 | 0.1.0 | Revue | Blocage d'usage (P1) | Changement de thème depuis une page issue d'un POST : erreur 405 | `f97ea02` |
| ANO-009 | 0.1.0 | Revue | Défaut mineur (P3) | Smoke test : deux jetons anti-CSRF concaténés, faux échec | `54082ae` |
| ANO-010 | 0.2.0 | Revue, navigateur | Blocage d'usage (P1) | Champ de sonde masqué mais invalide : envoi bloqué sans message | #4 |
| ANO-011 | 0.2.0 | Revue | Défaut mineur (P3) | Port refusé par la politique signalé sous la cible au lieu du port | #4 |
| ANO-012 | 0.2.0 | Revue | Dégradation (P2) | Suppression d'un service supprimé entre-temps : erreur 500 | #4 |
| ANO-013 | 0.2.0 | Revue | Dégradation (P2) | Politique réseau invalide détectée seulement à l'usage (500) au lieu du démarrage | #4 |
| ANO-014 | 0.2.0 | Tests | Défaut mineur (P3) | Accents servis en entités HTML (`&#xE9;`) | #4 |
| ANO-015 | 0.2.0 | Tests | Défaut mineur (P3) | Attribut `hidden` écrasé par le style des champs : champs masqués visibles | #4 |
| ANO-016 | 0.2.0 | Revue | **Sécurité (P1)** | Vérification de certificat : téléchargement de l'émetteur hors politique réseau (SSRF), délai non borné — [fiche](#ano-016) | #7 |
| ANO-017 | 0.2.0 | Revue | Dégradation (P2) | Statut HTTP hors 100–599 : sonde relancée chaque seconde, aucun résultat | #7 |
| ANO-018 | 0.2.0 | Revue | Dégradation (P2) | Purge par lots de 5 000 lignes, au-delà de REQ-B02 (1 000) | #7 |
| ANO-019 | 0.2.0 | Revue | Dégradation (P2) | Test instable pouvant faire échouer la CI sans défaut du produit | #7 |
| ANO-020 | 0.2.0 | Revue | Défaut mineur (P3) | README affirmant une prise en charge inexistante de l'autorité privée (REQ-P02) | #7 |
| ANO-021 | 0.2.0 | Revue | **Intégrité (P1)** | Interblocage PostgreSQL (40P01) entre un changement de mode et la modification d'une sonde — [fiche](#ano-021) | #9 |
| ANO-022 | 0.2.0 | Revue | Dégradation (P2) | Filtre de date au 31/12/9999 : erreur 500 | #9 |
| ANO-023 | 0.2.0 | Revue | Dégradation (P2) | Filtre d'état non ASCII recopié dans l'en-tête Location : 500 après une prise en charge enregistrée | #9 |
| ANO-024 | 0.2.0 | Revue | Dégradation (P2) | Contrôle en vol écrasant la replanification après un changement de mode : observation retardée jusqu'à 1 h | #9 |
| ANO-025 | 0.2.0 | Revue | Défaut mineur (P3) | Contrôle immédiat en suspension sans mention de son absence d'effet (§8.4) | #9 |
| ANO-026 | 0.2.0 | Navigateur | Défaut mineur (P3) | Filtres d'incidents et formulaire de maintenance mal disposés (règle `main form` en colonne) | #9 |
| ANO-027 | 0.2.0 | Revue | **Intégrité (P1)** | Course entre l'envoi d'une ouverture et le rétablissement : courriel « Rétabli » perdu — [fiche](#ano-027) | #10 |
| ANO-028 | 0.2.0 | Revue | Dégradation (P2) | Avertissement de certificat effacé par une négociation TLS ratée (REQ-I09, REQ-N05) | #10 |
| ANO-029 | 0.2.0 | Revue | Dégradation (P2) | Secret SMTP non validé ; fichier illisible : relance toutes les 5 s au lieu de 1 et 5 min | #10 |
| ANO-030 | 0.2.0 | Navigateur, revue | Défaut mineur (P3) | Barre de navigation débordant entre 721 et 1 180 px | #10 |
| ANO-031 | 0.2.0 | Revue | Intégrité (P1) | Courriel peut-être parti marqué annulé ou en échec dans trois cas : rétablissement non annoncé | #11 |
| ANO-032 | 0.2.0 | Revue | Dégradation (P2) | Smoke test : faux positifs (demande refusée acceptée, doublon non détecté) | #11 |

## Fiches détaillées

### ANO-016

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-01, revue indépendante de la branche `l2/sondes` avant fusion |
| Environnement | Image du worker (Linux), essai dans un conteneur sans réseau ; poste Windows 11 pour les tests |
| Symptôme | Une sonde TLS ou HTTPS dont le certificat indique l'adresse de son émetteur (champ AIA) provoque un `GET` vers cette adresse, par exemple `127.0.0.1`, pourtant toujours refusée par la politique ; si l'adresse ne répond pas, la sonde dure 15 s au lieu de 2 s |
| Reproduction | Certificat feuille signé par une autorité absente du serveur, AIA vers un serveur local ; lancer la sonde ; compter les connexions reçues par ce serveur |
| Qualification | Sécurité (SSRF, spec §15.1) et dégradation (une des 5 places bloquée) ; P1, fusion suspendue |
| Cause | La construction de chaîne de .NET télécharge par défaut les certificats manquants et interroge la révocation, hors du chemin qui applique la politique réseau |
| Correctif | Politique de chaîne explicite : `DisableCertificateDownloads = true`, `RevocationMode = NoCheck` ; un serveur doit envoyer ses intermédiaires (documenté) |
| Non-régression | `ProbeRunnerTests.The_certificate_chain_policy_downloads_nothing` : aucune connexion avec la politique du worker, une sans elle |
| Livraison | PR #7, commit `d0b2f96`, CI verte ; version 0.2.0 |
| Statut | Corrigée et vérifiée |

### ANO-021

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-01, revue indépendante de la branche `l2/incidents` ; reproduit deux fois sur deux |
| Environnement | PostgreSQL 17.11 (Testcontainers), deux sessions concurrentes |
| Symptôme | `40P01 deadlock detected` : erreur 500 côté Web ; côté worker, la fin automatique d'une maintenance pouvait échouer et relancer l'ordonnancement |
| Reproduction | Session A : `SELECT … FROM probe … FOR UPDATE` (modification d'une sonde) ; session B : changement de mode du service ; A met à jour `probe_state` |
| Qualification | Intégrité et blocage d'usage ; P1 |
| Cause | Ordre des verrous inversé : le changement de mode écrivait `probe_state` avant `probe`, la modification d'une sonde verrouillait `probe` avant `probe_state` |
| Correctif | Ordre unique service → sonde → état → incident, documenté dans `Observations` ; `ServiceModes.ChangeAsync` met à jour les sondes avant leur état |
| Non-régression | `ObservationTests.A_mode_change_waits_for_a_probe_edit_instead_of_deadlocking`, vérifié en échec (40P01) avec l'ancien ordre |
| Livraison | PR #9, commit `ccfebc1`, CI verte ; version 0.2.0 |
| Statut | Corrigée et vérifiée |

### ANO-027

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-02, revue indépendante de la branche `l2/notifications` ; reproduit par un test jetable |
| Environnement | Worker et faux relais SMTP local ; PostgreSQL 17.11 |
| Symptôme | L'administrateur reçoit « Incident ouvert » mais jamais « Rétabli » |
| Reproduction | Pendant la session SMTP du courriel d'ouverture (après `DATA`, avant l'accusé), l'incident se rétablit ; le rétablissement voit l'ouverture encore en attente et l'annule ; l'expéditeur écrit ensuite « envoyé » et écrase l'annulation |
| Qualification | Intégrité des alertes (§9 : ouverture envoyée ⇒ rétablissement éligible) ; P1 |
| Cause | Écriture concurrente sans verrou ni condition d'état sur la ligne de l'outbox |
| Correctif | L'expéditeur verrouille la ligne pendant toute la tentative et la relit ; le rétablissement lit les ouvertures avec `FOR UPDATE` et attend l'issue de l'envoi |
| Non-régression | `SmtpTests.A_recovery_during_the_opening_send_waits_for_it_and_still_announces_the_recovery`, vérifié en échec (ouverture annulée, pas de rétablissement) sans le verrou |
| Livraison | PR #10, commit `64fdd43`, CI verte ; version 0.2.0 |
| Statut | Corrigée et vérifiée |
