# Cahier de recette : exécution

Pièces P11 et P13 du dossier de certification (C2.3.1). Les 36 scénarios et leurs résultats attendus sont ceux de la
spécification v1.7 (§20.2) ; ce document relie chacun aux tests qui le prouvent et donne son état par version. Les
tests tournent à chaque pull request dans la CI (compilation, tests, lab, smoke test et restauration) : une recette
« verte » l'est sur le commit de la version indiquée.

**États** : *vert* (automatisé et passé) · *partiel* (couvert en partie, complément indiqué) · *à venir* (lot cité).

| REC | Scénario (spec §20.2, résumé) | Preuves | État à 0.2.0 |
|---|---|---|---|
| REC01 | Initialisation : secret faux, création normale, deux créations simultanées, nouvel appel | `SetupTests` (4) | vert |
| REC02 | Verrouillage après 5 échecs, débit limité, message générique, hash seul en base | `LoginTests` (6) | vert |
| REC03 | Expiration, déconnexion, changement de mot de passe à deux sessions, récupération locale | `SessionTests` (6) | vert |
| REC04 | Kiosque : appels admin refusés, rotation du secret, DTO minimal | `KioskTests` (4) | vert |
| REC05 | Limites (20 services, 3 sondes), unicité, éditions concurrentes, remplacement de cible avec incident | `InventoryTests`, `ProbeSchedulerTests.A_result_keeps_the_revision…` | vert |
| REC06 | Identifiants dans l'URL, redirection interdite, DNS, IPv6 hors liste, notes XSS | `TargetTests`, `InventoryTests`, `ProbeRunnerTests` | vert |
| REC07 | Suppression avec ou sans opération Docker en cours, cascades, audit | `InventoryTests` | partiel : conteneur intact vérifié en L3 |
| REC08 | HTTP 200/500/302, HTTPS invalide, TCP fermé, DNS faux, réponse lente | `ProbeRunnerTests` (13) | vert |
| REC09 | Certificat au-dessus, sous le seuil, expiré, renouvelé : une alerte par épisode | `ObservationTests` (épisodes), `ProbeRunnerTests` | vert |
| REC10 | Double contrôle, résultat dupliqué, changement en vol, plus de 5 cibles lentes | `ProbeSchedulerTests`, `ProbeCheckTests`, `ObservationTests` | vert |
| REC11 | Arrêt du worker et de la base, reprise : pas de rafale ni d'incident inventé | `ProbeSchedulerTests` (reprise étalée, erreur interne) | partiel : essai manuel de 10 min sur le lab à consigner |
| REC12 | FAIL FAIL PASS FAIL FAIL FAIL puis PASS FAIL PASS PASS | `ObservationTests.An_incident_opens_at_the_third…` | vert |
| REC13 | Prise en charge répétée, notes, prise en charge après rétablissement | `IncidentTests` | vert |
| REC14 | Panne en maintenance, rétablissement, contrôle en suspension, échéance pendant un arrêt | `ObservationTests`, `IncidentTests` | vert |
| REC15 | Résultat absent, ancien PASS, FAIL sous seuil, incident périmé | `ObservationTests.The_displayed_availability…` | partiel : « Docker running, HTTP en panne » en L3 |
| REC16 | SMTP coupé puis repris, coupure après acceptation, maintenance avant envoi, test répété | `SmtpTests`, `SettingsTests`, `ObservationTests`, smoke test du lab | vert |
| REC17 | Association autorisée, interdite ou de HomeOps ; route non permise ; certificat inconnu | — | à venir (L3) |
| REC18 | Start et restart confirmés, ancienne association, commandes concurrentes | — | à venir (L3) |
| REC19 | Stop sans ou avec protection, échec Docker puis start | — | à venir (L3) |
| REC20 | Double clé, contenu différent, crash avant ou après envoi, réponse perdue | — | à venir (L3) |
| REC21 | Sans prise, prise simulée, prise réelle, aucune commande de coupure | — | à venir (L4) |
| REC22 | Deltas du compteur, compteur négatif, JSON incomplet | — | à venir (L4) |
| REC23 | Silence, passage de minuit, changement d'heure | — | à venir (L4) |
| REC24 | Tarif absent, nul, modifié | — | à venir (L4) |
| REC25 | Mobile, PWA, perte réseau, trois thèmes | `AppearanceTests` (thèmes) | partiel : mobile et PWA en L4 |
| REC26 | Contraintes de la base sous concurrence, liaisons, notifications | `SchemaParityTests`, `InventoryTests` (limites concurrentes), `ObservationTests` | partiel : liaisons Docker et énergie en L3 et L4 |
| REC27 | Historique à 29, 30 et 31 jours, résultat purgé | `RetentionTests` | partiel : résumé d'un incident ancien à vérifier |
| REC28 | Accès direct, CSRF, XSS, validation, journaux, rôles, en-têtes | `HealthTests`, `RoleTests`, `InventoryTests`, `KioskTests` | partiel : campagne complète en L5 |
| REC29 | Restauration isolée avec opérations et courriels en attente | `deploy/lab-check.sh restore` (CI, environ 20 s) | partiel : opérations et courriels en attente en L3 et L5 |
| REC30 | Secret factice et dépendance vulnérable : blocage par la chaîne | CI (Grype bloquant), secret scanning et push protection | partiel : scénario à exécuter sur une branche de test |
| REC31 | Lab vierge, configuration distincte, migration échouée, retour arrière | — | à venir (L5) |
| REC32 | Échantillon RGAA, trois thèmes, clavier, lecteur d'écran, 320 px | contrastes vérifiés (socle visuel) | à venir (L4–L5) |
| REC33 | Jeu de charge et base de 30 jours | — | à venir (L5) |
| REC34 | Trafic, stockage, mesure d'énergie comparative | — | à venir (L5) |
| REC35 | Arrêt du Web, du worker, de l'alimentation : alerte extérieure | — | à venir (L5) |
| REC36 | Installation et diagnostic par procédure écrite | — | à venir (L5, manuels) |

**Bilan 0.2.0** : 13 recettes vertes, 9 partielles, 14 à venir ; 110 méthodes de test (147 cas), toutes vertes.
