# Cahier de recette : exécution

Pièces P11 et P13 du dossier de certification (C2.3.1). Les 36 scénarios, leurs préconditions et leurs résultats
attendus sont ceux de la spécification v1.8 (§20.2) ; ce document relie chacun aux tests qui le prouvent et donne son
état par version.

## Exécutions de référence

| Version | Date | Commit | Environnement | Exécution CI (preuve) | Résultat |
|---|---|---|---|---|---|
| 0.1.0 | 2026-12-01 | `c6fe242` | GitHub Actions (Ubuntu), PostgreSQL 17.11 en conteneur, lab Compose | [46671390669](https://github.com/Kapetaine-dev/HomeOps/actions/runs/46671390669) | PASS |
| 0.2.0 | 2026-12-02 | `ba54cc0` | idem, avec relais de capture Mailpit | [46857140225](https://github.com/Kapetaine-dev/HomeOps/actions/runs/46857140225) | PASS |
| 0.3.0 | 2026-12-04 | `4e32385` | idem, avec connecteur Docker 28.0.4 et cible sacrificielle | [47315069670](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47315069670) | PASS |

Chaque exécution comprend la compilation, tous les tests automatisés, CodeQL, la construction et le scan des images,
le smoke test du lab et l'exercice de restauration ; une recette « verte » est PASS dans l'exécution de sa version.

**États** : *vert* (automatisé, PASS) · *partiel* (couvert en partie, complément indiqué) · *à venir* (lot cité).

| REC | Scénario (spec §20.2, résumé) | Preuves | État à 0.3.0 |
|---|---|---|---|
| REC01 | Initialisation : secret faux, création normale, deux créations simultanées, nouvel appel | `SetupTests` (4) | vert |
| REC02 | Verrouillage après 5 échecs, débit limité, message générique, hash seul en base | `LoginTests` (6) ; hash en base : `SetupTests` | vert |
| REC03 | Expiration, déconnexion, changement de mot de passe à deux sessions, récupération locale | `SessionTests` (6) | vert |
| REC04 | Kiosque : appels admin refusés, rotation du secret, DTO minimal | `KioskTests` (4) | vert |
| REC05 | Limites (20 services, 3 sondes), unicité, éditions concurrentes, remplacement de cible avec incident OPEN puis ACKNOWLEDGED, ancien contrôle en vol | `InventoryTests` (remplacement testé pour OPEN et ACKNOWLEDGED), `ProbeSchedulerTests.A_result_keeps_the_revision…` | vert |
| REC06 | Identifiants dans l'URL, redirection interdite, rebinding DNS, IPv6 hors liste, notes XSS | `TargetTests`, `InventoryTests`, `ProbeRunnerTests` | partiel : connexion à l'adresse validée par conception, sans test explicite de rebinding |
| REC07 | Suppression avec ou sans opération Docker en cours, cascades, audit | `InventoryTests` (suppression refusée pendant une opération Docker) | partiel : conteneur intact après la suppression, sans test explicite (le connecteur n'a aucune route de suppression) |
| REC08 | HTTP 200/500/302, HTTPS invalide, TCP fermé, DNS faux, réponse lente | `ProbeRunnerTests` (13) | vert |
| REC09 | Certificat au-dessus, sous le seuil, expiré, renouvelé : une alerte par épisode | `ObservationTests` (épisodes), `ProbeRunnerTests` | vert |
| REC10 | Double contrôle, résultat dupliqué, changement en vol, plus de 5 cibles lentes | `ProbeSchedulerTests`, `ProbeCheckTests`, `ObservationTests` ; résultat dupliqué : `SchemaParityTests` (`MPD-tests.sql`) | vert |
| REC11 | Arrêt du worker et de la base, reprise : pas de rafale ni d'incident inventé | `ProbeSchedulerTests` (reprise étalée, erreur interne) | partiel : essai manuel de 10 min sur le lab à consigner |
| REC12 | FAIL FAIL PASS FAIL FAIL FAIL puis PASS FAIL PASS PASS | `ObservationTests.An_incident_opens_at_the_third…` | vert |
| REC13 | Prise en charge répétée, notes, prise en charge après rétablissement | `IncidentTests` | vert |
| REC14 | Panne en maintenance, rétablissement, contrôle en suspension, échéance pendant un arrêt | `ObservationTests`, `IncidentTests` | vert |
| REC15 | Résultat absent, ancien PASS, FAIL sous seuil, incident périmé | `ObservationTests.The_displayed_availability…` | partiel : « Docker running, HTTP en panne » en L3 |
| REC16 | SMTP coupé puis repris, coupure après acceptation, maintenance avant envoi, test répété | `SmtpTests`, `SettingsTests`, `ObservationTests`, smoke test du lab | vert |
| REC17 | Association autorisée, interdite ou de HomeOps ; route non permise ; certificat inconnu | Connecteur : `ConnectorTests` (identité mTLS, liste, conteneurs HomeOps, routes, DTO sans secret) ; Web : `AssociationTests` (15 : autorisé, hors liste, HomeOps, introuvable, identifiant court, worker ou connecteur muet, conflits, courses, double envoi, sérialisation sans liaison, changement pendant la vérification, historique, état périmé) ; worker : `DockerTests` (9, vrai connecteur en mTLS : réponses, certificat non épinglé ou inconnu, délai, relevé) ; smoke test du lab (association depuis le Web) | vert sur la PR #14 (CI [47172525309](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47172525309) : 198 tests, smoke et restauration) et dans l'exécution de référence 0.3.0 |
| REC18 | Start et restart confirmés, ancienne association, commandes concurrentes | Web : `InterventionTests` (confirmation de l'action et de la cible, mise en file unique, révision périmée, liaison absente, commandes simultanées, clé déjà servie, garde administrateur et anti-CSRF, worker arrêté, suivi et résultats affichés) ; worker : `InterventionTests` (envoi unique au vrai connecteur, refus du connecteur, connecteur injoignable, absent ou changé, incident laissé ouvert) ; smoke test (démarrage confirmé depuis le Web) | vert sur la PR #15 (CI [47298571246](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47298571246) : 230 tests, smoke et restauration) et dans l'exécution de référence 0.3.0 |
| REC19 | Stop sans ou avec protection, échec Docker puis start | Web : `InterventionTests` (arrêt refusé sans protection ou avec une durée hors bornes, maintenance ou suspension persistée avec la mise en file, maintenance en cours prolongée et jamais abrégée, maintenance échue remplacée, démarrage et redémarrage sans levée de protection) ; worker : `InterventionTests` (arrêt protégé refusé par Docker puis démarrage exécuté, protection conservée ; état observé après l'arrêt), `ConnectorClientTests` (refus avant journalisation FAILED, doute sur l'exécution laissé inconnu) ; smoke test (arrêt refusé sans protection, protection enregistrée avec la commande, cible arrêtée puis relancée, protection conservée) | vert sur la PR #15 (CI [47298571246](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47298571246) : 230 tests, smoke et restauration) et dans l'exécution de référence 0.3.0 |
| REC20 | Double clé, contenu différent, crash avant ou après envoi, réponse perdue | Connecteur : `ConnectorTests` (rejeu depuis le journal, envois simultanés, même clé et autre contenu, interruption ou résultat non écrit puis UNKNOWN, délai dépassé), smoke test (redémarrage exécuté une fois, journal conservé au redémarrage du connecteur) ; Web : `InterventionTests` (double envoi d'une même clé, même clé et autre contenu, intervention bloquante) ; worker : `InterventionTests` (réponse perdue relue dans le journal sans seconde exécution, arrêt du worker avant ou après l'envoi, commande expirée en file, opération interrompue relue UNKNOWN après redémarrage du connecteur, simulée par son journal ; journal injoignable puis UNKNOWN bloquant) ; smoke test (double envoi reconnu, une seule exécution). Levée contrôlée du verrou (L3.4) : worker `InterventionTests` (refus worker en marche, opération encore en cours, opérateur ou motif absents ; levée enregistrée et auditée, historique UNKNOWN conservé, connecteur injoignable ; journal du connecteur recréé depuis la demande : UNKNOWN `JOURNAL_RESET`, jamais « non reçue »), `ConnectorTests` (date de création du journal renvoyée avec une opération absente, conservée au redémarrage), Web `InterventionTests` (référence affichée, levée affichée, commande de nouveau acceptée), smoke test (issue indéterminée simulée en base, référence manquante refusée sans démarrer de worker, levée par la procédure locale, journal relu, redémarrage accepté) | vert sur la PR #15 (CI [47298571246](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47298571246) : 230 tests, smoke et restauration), sur la PR #16 (CI [47312824559](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47312824559) : 236 tests, smoke et restauration) et dans l'exécution de référence 0.3.0 |
| REC21 | Sans prise, prise simulée, prise réelle, aucune commande de coupure | — | à venir (L4) |
| REC22 | Deltas du compteur, compteur négatif, JSON incomplet | `EnergyReadingTests` (référence 12 000 Wh puis 0,060 kWh, remise à zéro 12 060 → 5 Wh sans delta puis 0,010 kWh, compteur négatif, champ absent, valeurs non finies ou hors limites, erreur du compteur et délai dépassé sans delta, code d'erreur borné à 64 caractères, valeur actuelle indisponible sans zéro injecté, doublon (même à moins d'une microseconde) ou relevé en retard ignoré, delta impossible écarté, bornes +10 % et 125 s incluses) | partiel sur la PR #18 : calculs ; lecture de la prise et simulateur en L4.2 |
| REC23 | Silence, passage de minuit, changement d'heure | `EnergyPeriodTests` (silence de 10 min : trou de courbe et couverture, total mesuré ; silence commencé avant la fenêtre ; minuit sans trou réparti 0,030 + 0,030 kWh estimés, avec trou non réparti ; trou à cheval sur minuit : jours partiels, période complète ; relevé à minuit ; jours de 23 et 25 h à Paris ; minuit sauté ou répété), `EnergyReadingTests` (exemples de minuit dans le fuseau de l'instance, Tokyo) | partiel sur la PR #18 : calculs ; affichage en L4.3 |
| REC24 | Tarif absent, nul, modifié | `EnergyPeriodTests` (tarif absent, nul, 0,25 €/kWh : 0,015 € affiché 0,02 € ; changement de tarif recalculé au tarif actuel ; bornes 0 à 10 et 4 décimales) | partiel sur la PR #18 : calculs ; saisie en L4.2, affichage en L4.3 |
| REC25 | Mobile, PWA, perte réseau, trois thèmes | `AppearanceTests` (thèmes) | partiel : mobile et PWA en L4 |
| REC26 | Contraintes de la base sous concurrence, liaisons, notifications | `SchemaParityTests` (`MPD-tests.sql`), `ObservationTests` (interblocage), `SmtpTests` (course de l'outbox), `AssociationTests` (associations concurrentes, ANO-049), `InterventionTests` (commandes simultanées), `EnergyReadingTests` (époques d'une seule source, relevés simultanés d'une source, purge qui attend une ingestion en cours (ANO-074), relevé invalide avant référence, historiques simulé et réel séparés, source inactive), `RetentionTests` (purge énergétique sans casser une référence) | partiel : collecteur du worker en L4.2 |
| REC27 | Historique à 29, 30 et 31 jours, résultat purgé | `RetentionTests` | partiel : résumé d'un incident ancien à vérifier |
| REC28 | Accès direct, CSRF, XSS, validation, journaux, rôles, en-têtes | `HealthTests`, `RoleTests`, `InventoryTests`, `KioskTests` | partiel : campagne complète en L5 |
| REC29 | Restauration isolée avec opérations et courriels en attente | `deploy/lab-check.sh restore` dans la CI : commande en file et courriel en attente sauvegardés (worker mis en pause pour les retenir, puis tué : simulation), restauration refusée application connectée, perte de l'hôte HomeOps (conteneurs et volumes supprimés, connecteur et cible intacts), restauration en mode de récupération (rien d'envoyé, nouvelle commande refusée), puis `end-recovery` (rapprochement affiché, opérateur saisi, commande close sans envoi d'après le journal intact, levée attribuée, courriel revérifié puis envoyé, cible jamais redémarrée) ; worker `InterventionTests` (six issues du rapprochement, aucune commande rejouée ; journal recréé ou injoignable, opérateur absent : rien d'écrit ; `--force`), `SmtpTests` (aucun courriel avant la levée) ; Web `InterventionTests` (commandes refusées jusqu'à la levée) | partiel : opérations et courriels en attente couverts en 0.3.0 (CI [47312824559](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47312824559) : restauration en 13 s) ; réseau isolé, RPO et RTO sur le matériel de référence, journal du connecteur dans l'archive en L5 |
| REC30 | Secret factice et dépendance vulnérable : blocage par la chaîne | CI (Grype bloquant : ANO-002), secret scanning et push protection | partiel : scénario complet à exécuter sur une branche de test |
| REC31 | Lab vierge, configuration distincte, migration échouée, retour arrière | — | à venir (L5) |
| REC32 | Échantillon RGAA, trois thèmes, clavier, lecteur d'écran, 320 px | contrastes vérifiés (socle visuel) | à venir (L4–L5) |
| REC33 | Jeu de charge et base de 30 jours | — | à venir (L5) |
| REC34 | Trafic, stockage, mesure d'énergie comparative | — | à venir (L5) |
| REC35 | Arrêt du Web, du worker, de l'alimentation : alerte extérieure | — | à venir (L5) |
| REC36 | Installation et diagnostic par procédure écrite | — | à venir (L5, manuels) |

**Bilan 0.2.0** : 12 recettes vertes, 10 partielles, 14 à venir ; 110 méthodes de test (147 cas), toutes PASS.

**Bilan 0.3.0** : 16 recettes vertes, 10 partielles, 10 à venir ; 168 méthodes de test (236 cas), toutes PASS sous Linux (une ignorée sous Windows seulement).

## Matrice de compatibilité du connecteur

Spec §14.4 : version du moteur Docker, version d'API utilisée et cas exécutés. Les versions sont lues sur la santé du
connecteur par le smoke test (ligne « info connecteur ») ; `ConnectorTests` s'exécute sur un faux moteur, le smoke test
sur le moteur réel.

| Date | Environnement | Moteur | API | Cas exécutés | Résultat |
|---|---|---|---|---|---|
| 2026-12-03 | Poste de développement, Docker Desktop (Windows 11) | 29.4.0 | 1.44 | Smoke test : 11 contrôles du connecteur, puis restauration | PASS |
| 2026-12-03 | GitHub Actions (Ubuntu 24.04), PR #13, exécution [47069411967](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47069411967) | 28.0.4 | 1.44 | `ConnectorTests` (26, aucun ignoré), smoke test : 11 contrôles du connecteur, puis restauration | PASS |
| 2026-12-03 | Poste de développement, Docker Desktop (Windows 11), branche L3.2 | 29.4.0 | 1.44 | `DockerTests` (9, worker et vrai connecteur en mTLS), smoke test : 16 contrôles du connecteur et de l'association, puis restauration | PASS |
| 2026-12-03 | GitHub Actions (Ubuntu 24.04), PR #14, exécution [47172525309](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47172525309) | 28.0.4 | 1.44 | `ConnectorTests` et `DockerTests` (198 tests de la suite, aucun ignoré), smoke test : 16 contrôles du connecteur et de l'association, puis restauration | PASS |
| 2026-12-04 | GitHub Actions (Ubuntu 24.04), PR #16, exécution [47312824559](https://github.com/Kapetaine-dev/HomeOps/actions/runs/47312824559) | 28.0.4 | 1.44 | Suite complète (236 tests, aucun ignoré), smoke test et restauration : interventions, levée d'un verrou, rapprochement (67 contrôles) | PASS |
| 2026-12-04 | Poste de développement, Docker Desktop (Windows 11), branche L3.4 | 29.4.0 | 1.44 | Smoke test : interventions, levée d'un verrou, rejeu ; restauration avec commande et courriel en attente, rapprochement (67 contrôles) | PASS |
