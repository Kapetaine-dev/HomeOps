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
| ARB-R12 | 2026-12-03 | Identité de l'instance HomeOps auprès du connecteur | Autorité privée, ou certificat épinglé | Épinglage par empreinte SHA-256 : pas d'autorité à protéger, rotation par plusieurs certificats ; ni révocation ni téléchargement d'émetteur (leçon d'ANO-016) | L3.1 |
| ARB-R13 | 2026-12-03 | Exclure les conteneurs de HomeOps | Liste d'identifiants, ou étiquette | Étiquette `homeops.component` : un identifiant change à chaque recréation, l'étiquette suit le déploiement ; refus même si le conteneur est dans la liste | L3.1, lab |
| ARB-R14 | 2026-12-03 | Version de l'API Docker | Négociée à chaque appel, ou figée | Figée à 1.44 (moteur 25 et suivants) ; la santé passe en échec si le moteur ne la sert plus | L3.1 |
| ARB-R15 | 2026-12-03 | Exécution d'une opération | Réponse 202 puis relecture, ou résultat dans la réponse | Résultat dans la réponse, sous le délai du worker ; la commande va à son terme même si le worker raccroche, la relecture du journal reste possible | L3.1 |
| ARB-R16 | 2026-12-03 | Test de bout en bout d'un certificat client inconnu, rouge sous Windows | Adapter le test, ou le garder intact et le limiter à la plateforme livrée | Test intact, exécuté sous Linux (image du connecteur, CI) : sous Windows, SChannel cherche lui-même l'émetteur annoncé malgré la politique de chaîne de .NET (constaté). La politique est testée sur toutes les plateformes ; le connecteur n'est pas pris en charge hors Linux | L3.1 |
| ARB-R17 | 2026-12-03 | Vérifier un conteneur avant de l'associer, alors que seul le worker joint le connecteur (§4.2) | Web client du connecteur ; association enregistrée puis vérifiée ; LISTEN/NOTIFY ; table technique lue par le worker | Table technique `container_check` : le Web l'insère et attend 8 s au plus hors transaction, le worker répond en 1 s environ. Le Web client du connecteur affaiblissait la frontière, l'association différée laissait une faute de frappe remplacer une liaison valide, LISTEN/NOTIFY ajoutait une connexion fragile. Recommandée par un agent neutre consulté, validée par le commanditaire. La vérification valide la saisie ; la sécurité reste au connecteur, qui revérifie à chaque lecture et à chaque commande (§10.3 : autorisations au Web, liste au connecteur). Web et worker partagent l'horloge de leur hôte : l'expiration compare l'heure de la demande à celle du worker, à revoir si le worker est déporté | MPD v1.3, spec v1.8, L3.2 |
| ARB-R18 | 2026-12-03 | Identité du connecteur et état sans réponse | Identifiant déclaré par le connecteur, ou autorité de son URL ; dernier état conservé, ou inconnu | `connector_id` = autorité de l'URL configurée au worker, sans changement d'API : un connecteur déplacé rend ses liaisons inconnues jusqu'à leur réassociation. Sans réponse exploitable, l'état relevé devient `unknown` à la date du relevé ; sans relevé depuis plus de 2 × 30 s + 5 s (worker arrêté), il s'affiche inconnu avec le dernier état et son âge (§7.4) : jamais un ancien état présenté comme actuel | L3.2 |
| ARB-R19 | 2026-12-03 | Codes de réponse de l'association | 422 pour tout refus, ou distinction syntaxe et métier | Identifiant mal formé 400 (syntaxe, §13, comme les autres formulaires), refus du connecteur 422 (validation métier), révision périmée, conteneur pris ou opération bloquante 409, vérification impossible 503 ; un double envoi n'est pas un conflit | L3.2 |
| ARB-R20 | 2026-12-03 | Empreinte d'une intervention (§14.3 : instance, cible, révision, action, protection) | Identifiant d'instance à créer ; liaison comme désignation | SHA-256 de la liaison, du connecteur, du conteneur, de la révision, de l'action et de la protection : la liaison, unique et propre à l'instance, tient lieu d'instance. La durée de maintenance n'en fait pas partie : un double envoi avec une autre durée reste la même intervention. La clé d'idempotence est créée à l'affichage de la confirmation | L3.3 |
| ARB-R21 | 2026-12-03 | Issue d'une commande sans réponse (§10.2 : « un dépassement produit UNKNOWN si l'exécution a pu commencer ») | UNKNOWN dès le délai de 30 s ; relecture du journal d'abord | L'intervention reste RUNNING et son issue est relue dans le journal du connecteur (GET seul, jamais de second POST) : résultat du journal repris tel quel, y compris UNKNOWN ; absente du journal après 3 min, elle n'a pas été reçue (FAILED `OPERATION_NOT_RECEIVED`), le connecteur journalisant avant Docker et en 25 s au plus ; journal illisible pendant 5 min, UNKNOWN `RESULT_UNVERIFIED`. UNKNOWN dès 30 s aurait bloqué jusqu'à une levée manuelle des commandes dont le journal donne l'issue certaine. Une intervention envoyée à un autre connecteur que celui configuré n'est jamais déclarée non reçue. Limite : un connecteur figé plus de 3 min après réception d'une requête pas encore journalisée ferait conclure « non reçue » à tort. Un journal recréé (volume perdu) est reconnu depuis L3.4 à sa date de création : absente d'un journal postérieur à la demande, l'opération est UNKNOWN `JOURNAL_RESET` (ANO-060) | L3.3 ; écart §10.2 |
| ARB-R22 | 2026-12-03 | Commande en file sans worker, et découpage du pilotage | Attente illimitée ; refus si le worker est arrêté ; expiration | Le Web refuse la commande (503) si le heartbeat du worker a plus de 90 s, avant toute protection ; une commande restée plus de 2 min en file, délai supérieur à cet âge, est close sans envoi (FAILED `EXPIRED`), jamais exécutée à retardement : la protection déjà appliquée reste. L3.3 livre la commande, la protection, l'envoi et le rapprochement ; L3.4 la levée contrôlée d'un UNKNOWN (§10.2), le rapprochement après restauration (dispatcher bloqué) et le guide d'exploitation | L3.3, L3.4 |
| ARB-R23 | 2026-12-04 | Mode de récupération après une restauration (§19.2, REQ-OPS04 : « levée explicite ») : où le tenir ? | État tiré de l'audit (restauration sans fin de récupération) ; option de démarrage du worker ; colonne d'état | Colonne `instance_settings.recovery_since` (MPD v1.4, attribut technique hors MCD), posée par la restauration dans la même transaction que la base : le worker n'envoie ni commande ni courriel, le Web refuse les commandes et l'affiche ; seule la procédure locale `end-recovery` la lève. Un état tiré de l'audit dépendrait de sa purge, une option de démarrage s'oublie. Une archive sans cette colonne (antérieure à 0.3.0) est refusée avant toute écriture | MPD v1.4, migration `RecoveryMode`, L3.4 |
| ARB-R24 | 2026-12-04 | Levée d'un UNKNOWN et rapprochement, procédures locales sans bouton (§10.2) : sous quelle forme ? | Commande de l'image web ; requête SQL documentée ; commande de l'image worker | Commandes `release-intervention` et `end-recovery` de l'image du worker, seul client du connecteur (§4.2) : elles relisent son journal (lecture seule) sans jamais renvoyer de commande. La levée est refusée tant que le worker tourne (il se déclare arrêté à l'arrêt propre, une fois ses traitements arrêtés, sinon 90 s après son dernier signal) ou que le connecteur exécute encore l'opération ; opérateur et motif sont saisis et enregistrés dans l'intervention et l'audit (`actor_id`) ; l'intervention reste UNKNOWN. Une requête SQL contournait ces contrôles ; l'image web ne joint pas le connecteur | L3.4 |
| ARB-R25 | 2026-12-04 | Journal du connecteur dans la sauvegarde (REQ-B04), annoncé pour L3 | Copie au lot L3 ; report | Reporté au lot L5 : le journal appartient à l'hôte piloté, souvent distinct ; une copie cohérente d'une base SQLite en WAL demande un outil de plus (sqlite3, à télécharger) ou une fonction du connecteur ; restauré seul, un journal ancien ferait conclure « non reçue » à tort (ARB-R21) | REC29 partielle, L5 |
| ARB-R26 | 2026-12-04 | Règles du rapprochement après restauration ; courriels restaurés (§19.2 : « annulées ou rapprochées avant envoi ») | Annuler tous les courriels restaurés ; les retenir puis appliquer les règles de l'outbox | Interventions : issue du journal reprise telle quelle, sans l'état du conteneur, laissé au relevé suivant ; encore en cours, suivie après la levée ; absente d'un journal antérieur à la demande, FAILED `RESTORED_NOT_SENT` (en file) ou `OPERATION_NOT_RECEIVED` (en cours) ; journal recréé depuis, UNKNOWN `JOURNAL_RESET` ; autre connecteur ou demande de plus de 30 jours (conservation du journal), UNKNOWN `RESULT_UNVERIFIED`. Connecteur injoignable : rien n'est modifié, sauf `--force` (connecteur perdu, UNKNOWN). Le rapprochement est affiché, puis appliqué avec la levée dans une transaction, attribuée à l'opérateur saisi. Courriels retenus jusqu'à la levée, puis règles de l'outbox : contexte revérifié avant envoi, abandon 15 min après la création. Après une restauration réelle (sauvegarde quotidienne, RTO de 60 min), ils sont donc presque tous abandonnés, ce que signale le bandeau des courriels en difficulté ; seule une restauration rapide en envoie, après revérification. Tout annuler n'aurait rien apporté de plus que cette règle commune | L3.4 ; écart §19.2 |
| ARB-R27 | 2026-12-04 | Calculs énergétiques (§11.3, §13.1 : parts « calculées à la lecture, sans modifier le delta brut ») : stockés ou calculés ? | Agrégats journaliers et coûts matérialisés ; calcul à la lecture | Calcul à la lecture dans `HomeOps.Data.Energy`, partagé par le Web et le worker ; seuls relevés, époques et intervalles bruts sont écrits, sans migration. Le coût n'est jamais stocké : un changement de tarif recalcule toutes les périodes « au tarif actuel ». La vue 30 jours lit au plus environ 43 200 intervalles | L4.1 |
| ARB-R28 | 2026-12-04 | Relevés refusés et deltas impossibles (REQ-E03, §11.2) | Ne rien écrire ; écrire avec une qualité | Relevé d'une source inactive ou non postérieur au dernier (doublon, horloge revenue en arrière) : ignoré, sans écriture. Champ absent : INVALID `INCOMPLETE` ; valeur négative, non finie ou hors des colonnes du MPD : INVALID `OUT_OF_RANGE`, valeurs non stockées ; échec de lecture ou erreur du compteur : ERROR avec le code du lecteur. Delta au-delà de la puissance maximale × durée + 10 % : intervalle conservé `IMPLAUSIBLE`, exclu des sommes, période partielle ; l'époque continue, le compteur n'ayant pas baissé | L4.1 |
| ARB-R29 | 2026-12-04 | Complétude des totaux et couverture de la puissance, à exposer séparément (§11.3) | Complétude tirée des relevés ; tirée des intervalles attribués | Un jour est complet s'il est couvert entièrement par des intervalles valides attribués, jusqu'à maintenant − 125 s pour le jour en cours. Un trou mesuré dans une seule journée lui reste attribué (total connu) ; à cheval sur minuit, il compte dans le total de la période, dans aucune barre. Le total de la période est mesuré d'un seul tenant sur ses bornes, non comme la somme des jours : complet si la période est couverte même quand ses jours ne le sont pas, seule sa borne de début pouvant être estimée (ANO-072). Une remise à zéro rend le jour partiel (delta inconnu). La couverture de la puissance est la part des 24 h couverte par une collecte continue, tirée des relevés. Un minuit sauté par un changement d'heure ouvre le jour à la première minute valide ; un minuit répété, à sa première occurrence | L4.1 |
| ARB-R30 | 2026-12-04 | Courbe de 24 h limitée à 300 points (DEC10), sans relier une mesure à travers un trou | Points bruts sous-échantillonnés ; tranches fixes | Tranches de 5 min alignées en UTC (289 au plus), moyenne des relevés valides. Une tranche sans relevé ou touchée par un trou reste vide, jamais à zéro ; un trou peut ainsi paraître élargi d'une tranche de chaque côté, plutôt que masqué | L4.1 |
| ARB-R31 | 2026-12-04 | Ce qui dépend du lecteur de la prise | Tout traiter en L4.1 ; reporter avec le lecteur | Reporté à L4.2 : purge des sources (une source seulement désactivée garde sa configuration, adresse, identifiants et tarif, au-delà de 30 jours) ; usage d'`IDENTITY_CHANGED` (une nouvelle prise ouvre déjà une nouvelle source, ENE-02) ; puissance maximale exigée à l'activation (filtre inactif tant qu'elle est vide) | L4.2 |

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
| 2026-12-02 | Tags et releases `v0.1.0`, `v0.2.0` | Accord en séance | Releases GitHub publiées |
| 2026-12-03 | L3.1 Connecteur Docker | Accord en séance (« Oui, fusionne ») | PR #13 fusionnée |
| 2026-12-03 | Vérification par table technique (ARB-R17), documentation et figures alignées partout | Accord sur la recommandation d'un agent neutre | Spec v1.8, MPD v1.3 |
| 2026-12-03 | L3.2 Association d'un conteneur | Accord en séance (« Fusionne quand la CI est verte ») | PR #14 fusionnée |
| 2026-12-04 | L3.3 Interventions Docker | Accord en séance (« Oui, fusionne ») | PR #15 fusionnée |
| 2026-12-04 | L3.4 Levée d'un UNKNOWN, rapprochement, guide d'exploitation | Accord en séance, sous condition de CI verte (« Si vert, tu as mon accord ») | PR #16 fusionnée après CI verte |
| 2026-12-04 | Découpage du lot L4 en cinq étapes : calculs, source et relevés, consultation, kiosque et actualisation, PWA et accessibilité | Accord sur la proposition (« Oui, lance L4.1 ») | L4.1 démarrée |
| 2026-12-04 | L4.1 Calculs énergétiques | Accord en séance, sous condition de CI verte (« Oui, si CI verte ») | PR #18 fusionnée après CI verte |

## Écarts à reporter dans la spécification et le dossier

- §14.1 : le CRUD passe par des formulaires HTML MVC (routes `/services`, `/probes`, `/incidents`, `/settings`), pas
  par des routes `/api` JSON.
- §7.3 et §8.3 : une sonde TLS suit les épisodes de certificat et n'ouvre pas d'incident de disponibilité.
- §9 : une tentative incertaine est relancée et un courriel qui a pu partir ne finit jamais FAILED (ARB-R07).
- §15.1 : un refus de la politique réseau est « non concluant » (ARB-R05) ; les réseaux de HomeOps sont refusés par
  `HomeOps:Targets:Denied`.
- §12.4 : la maintenance démarre par un formulaire (durée, motif, bouton), sans dialogue de confirmation séparé.
- §14.4 : la santé du connecteur est servie en clair sur un port d'exploitation distinct, l'API seulement en mTLS ;
  une opération rend son résultat final (200), ou 202 si elle est rejouée pendant son exécution ; codes de résultat
  `DOCKER_ERROR`, `DOCKER_UNREACHABLE`, `DOCKER_NO_RESPONSE`, `UNEXPECTED_STATE`, `STATE_UNVERIFIED`,
  `CONNECTOR_INTERRUPTED`, `CONTAINER_NOT_FOUND` ; conteneurs de HomeOps exclus par étiquette (ARB-R13). Une seule
  échéance de 25 s couvre les inspections et la commande, sous les 30 s du worker ; le délai d'arrêt propre du
  conteneur est respecté, et un arrêt qui ne tiendrait pas dans l'échéance est refusé avant toute commande
  (422 `STOP_TIMEOUT_TOO_LONG`) ; journal illisible : 503 `JOURNAL_UNAVAILABLE`, résultat non écrit : 500
  `JOURNAL_UNAVAILABLE`, puis UNKNOWN passé 2 min.
- §13.1 `ConnectorJournal` : état du conteneur observé après l'opération en plus ; dans le connecteur, seule une
  opération RUNNING bloque le conteneur, le blocage d'une opération UNKNOWN étant tenu par PostgreSQL (§10.5).
- §10.2 : une commande sans réponse dans les 30 s reste RUNNING le temps de relire le journal du connecteur, au plus
  5 min, avant UNKNOWN (ARB-R21) ; codes de résultat du worker `CONNECTOR_UNREACHABLE`, `CONNECTOR_NOT_CONFIGURED`,
  `CONNECTOR_MISMATCH`, `OPERATION_NOT_RECEIVED`, `RESULT_UNVERIFIED`, `JOURNAL_MISMATCH`, `EXPIRED` (en file plus
  de 2 min) ; commande refusée (503) si le worker ne répond pas (ARB-R22). Un arrêt protégé par une maintenance
  prolonge une maintenance plus courte, sans jamais l'abréger.
- §14.1 : seule route JSON de l'administration, `GET /api/interventions/{id}` sert l'état d'une intervention au suivi
  à l'écran (401 sans session) ; la commande passe par le formulaire `POST /services/{id}/interventions`.
- §19.2 et §13.1 : le mode de récupération est tenu par `instance_settings.recovery_since` (ARB-R23), levé par
  `end-recovery` après rapprochement (ARB-R26) ; codes `RESTORED_NOT_SENT` et `JOURNAL_RESET` ; les courriels restaurés
  repassent par les règles de l'outbox au lieu d'être annulés en bloc. Une archive antérieure à 0.3.0 n'est pas
  restaurable ; la restauration est refusée tant que le Web ou le worker est connecté à la base.
- §14.4 : une opération absente du journal du connecteur (404 `OPERATION_NOT_FOUND`) est renvoyée avec la date de
  création du journal (`journalSince`), seule preuve qu'une demande antérieure n'a pas été reçue (ANO-060).
- §10.2 : la levée d'un verrou UNKNOWN est la commande `release-intervention` de l'image du worker (ARB-R24) ; §19.1 :
  un arrêt propre du worker le déclare arrêté aussitôt (readiness en défaut sans attendre 90 s).
- §11.2 et §11.3 : relevé non postérieur au dernier ignoré ; codes `INCOMPLETE` et `OUT_OF_RANGE` (ARB-R28). Le jour en
  cours est complet jusqu'à maintenant − 125 s ; un trou mesuré dans une journée lui reste attribué, à cheval sur minuit
  il compte dans le total de la période seulement ; minuit sauté ou répété (ARB-R29) ; courbe en tranches de 5 min
  (ARB-R30). §13.3 : purge des sources énergétiques reportée à L4.2 (ARB-R31).
- Dossier de certification : la référence produit [R3] et la pièce P01 citent la spec v1.7, à porter à la v1.8
  (table technique ContainerCheck, ARB-R17).
