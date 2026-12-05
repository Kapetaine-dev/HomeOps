# HomeOps — MPD v1.5 (PostgreSQL 17)

Dérivé du [MLD v1.1](MLD.md). Le script [`MPD.sql`](MPD.sql) **fait référence** : la configuration EF Core reprend ses
types et ses noms, et la migration doit produire le même schéma (test de parité sur le catalogue PostgreSQL).
[`MPD-tests.sql`](MPD-tests.sql) vérifie chaque contrainte : 94 cas, 0 échec sur PostgreSQL 17.11 (5 décembre 2026).

## Conventions

| Sujet | Règle |
|---|---|
| Noms | snake_case, tables au singulier ; objets nommés `pk_`, `fk_`, `ak_` (clé alternative), `ix_` (index, unique ou non), `ck_` |
| Identifiants | `uuid` générés par l'application ; singletons en `smallint` fixé à 1 |
| Dates | `timestamptz`, stockage UTC |
| Mesures et montants | `numeric` ; `NaN`, infinis et négatifs refusés par `CHECK` |
| Énumérations | `text` + `CHECK`, valeurs en anglais majuscules ; exception : `docker_association.last_state` reprend les états Docker en minuscules |
| Unicité | index uniques ; contraintes `UNIQUE` réservées aux clés alternatives ciblées par une FK composite |
| Concurrence optimiste | `probe` et `docker_association` : colonne `revision` (contrat §14.1, insensible aux écritures du worker) ; `service` et `instance_settings` : colonne système `xmin` ; autres tables : jeton ajouté seulement si une édition concurrente l'exige |

## Correspondance MLD → tables

| MLD | Table | MLD | Table |
|---|---|---|---|
| PARAMETRES_INSTANCE | `instance_settings` | MAINTENANCE | `maintenance` |
| ADMINISTRATEUR | `admin_account` | LIAISON_DOCKER | `docker_association` |
| SERVICE | `service` | INTERVENTION | `intervention` |
| SONDE | `probe` | SOURCE_ENERGIE | `energy_source` |
| RESULTAT | `probe_result` | EPOQUE_COMPTEUR | `energy_epoch` |
| INCIDENT | `incident` | RELEVE_ENERGIE | `energy_reading` |
| NOTE | `incident_note` | NOTIFICATION | `notification_outbox` |

Tables techniques (spec §13.1) : `auth_session`, `check_request`, `container_check`, `energy_check`, `probe_state`, `energy_interval`,
`audit_event`, `worker_heartbeat`. Le journal du connecteur reste en SQLite local au connecteur, hors de ce schéma.

Valeurs renommées : OUVERTURE → `INCIDENT_OPENED`, RETABLISSEMENT → `INCIDENT_RESOLVED`, TLS → `TLS_WARNING`,
VALIDE → `VALID`, EXPLOITANT → `OPERATOR` ; `ANONYMOUS` trace les tentatives non authentifiées (connexion, initialisation, kiosque). Attributs : noms anglais du §13.1 en snake_case.

## Précisions par rapport au §13.1

- `admin_account` : seul le `PasswordHasher` d'ASP.NET Core Identity est utilisé (REQ-A03), sans ses tables ; verrouillage
  (`failed_login_count`, `lockout_until`, REQ-A04) et sessions (`auth_session`) sont gérés par HomeOps. Pas de `security_stamp` :
  changer le mot de passe révoque les sessions dans `auth_session` (REQ-A06).
- `instance_settings` : pas de `schema_version`, déjà tenue par l'historique des migrations EF Core ; `tls_warning_days` = seuil
  d'alerte TLS (30 j, de 1 à 90, §7.2) ; `recovery_since` (v1.4, ARB-R23) : mode de récupération posé par la restauration
  (§19.2, REQ-OPS04), ni commande ni courriel jusqu'à sa levée explicite par l'exploitant. Attribut technique, hors MCD.
- `auth_session.credential_version` : version du secret kiosque, comparée à chaque requête (§5.1).
- `intervention.idempotency_key` : clé fournie par le client, distincte de l'identifiant d'opération (REQ-D08, §10.2).
- `energy_source.credential_protected` : identifiants chiffrés par Data Protection, jamais renvoyés (§15.1).
- `ck_energy_source_enabled` (v1.5, ARB-R35) : une source active a une adresse et une puissance maximale ; désactivée, elle
  peut n'avoir ni l'une ni l'autre.
- `probe_state.tls_episode_*` : l'épisode TLS est identifié par l'empreinte du certificat (DEC08) ; séries en `integer`.
- `container_check` (v1.3, ARB-R17) : vérification d'un conteneur avant association (SRV-03). Le Web l'insère en `PENDING`,
  le worker, seul client du connecteur, la termine : `DONE` avec l'état observé ou le code de refus du connecteur, `FAILED`
  avec un code sans réponse exploitable. `connector_id` = autorité de l'URL du connecteur, reprise par la liaison.
- `energy_check` (v1.5, ARB-R32) : test d'une prise avant enregistrement (ENE-01), sur le même modèle. Le Web l'insère en
  `PENDING` avec le mot de passe candidat chiffré ; le worker, seul à joindre la prise, la termine : `DONE` avec l'identité
  et la puissance lues, `FAILED` avec le code du lecteur. Le mot de passe est effacé dès la réponse (contrainte
  `ck_energy_check_outcome`). Aucun relevé n'est écrit.
- `energy_epoch.reason` (v1.5, ARB-R36) : `IDENTITY_CHANGED` retiré. Une autre prise ouvre une nouvelle source ; une autre
  prise qui répond à l'adresse d'une source donne un relevé `ERROR` `IDENTITY_CHANGED`, jamais une époque.

## Notes EF Core (Npgsql)

- `UseSnakeCaseNamingConvention`, `ToTable` explicite (tables au singulier), `HasConstraintName` / `HasDatabaseName` pour les noms ci-dessus.
- Index partiels : `HasFilter` ; `CHECK` : `HasCheckConstraint` ; FK composites : `HasPrincipalKey` vers les clés `ak_` (colonnes non nulles).
- Singletons : `ValueGeneratedNever` ; énumérations : convertisseur vers les valeurs majuscules ; dates : `DateTimeOffset` en UTC.
- Jeton `xmin` : `IsRowVersion()` ; `revision` : `IsConcurrencyToken()`. Les écritures du worker passent par `ExecuteUpdate`.
- `OnDelete(Cascade)` explicite sur les deux FK de `notification_outbox`. Aucun SQL brut n'est nécessaire.
- Convention `ForeignKeyIndexConvention` retirée : les index sont exactement ceux du MPD.
- Le test `SchemaParityTests` compare la base créée par la migration à `MPD.sql` (colonnes, contraintes, index)
  et rejoue `MPD-tests.sql` sur cette base.
- Les clés Data Protection sont partagées entre Web et worker : le worker déchiffre les identifiants de la prise.
- L'historique des migrations vit dans le schéma `migrations` : `homeops_app` le lit pour vérifier la version de schéma
  (REQ-DEP02) sans pouvoir l'écrire (REQ-B03, rôles créés par `deploy/db/init-roles.sh`).

## Laissé à l'application
- Limites : ≤ 20 services (verrou `FOR UPDATE` sur `instance_settings`), ≤ 3 sondes non retirées par service (verrou sur `service`).
- REQ-S07 : la suppression d'un service verrouille la ligne du service puis ses liaisons (`FOR UPDATE`) avant de vérifier
  l'absence d'intervention bloquante ; la création d'intervention suit le même ordre, ligne du service puis liaisons
  (§10.2), avant la protection et l'insertion QUEUED. L'association d'un
  conteneur (§10.5) suit le même ordre : service, liaisons, puis révision, conteneur déjà pris et interventions bloquantes
  revérifiés ; le verrou du service sérialise aussi deux premières associations, quand aucune liaison n'existe encore.
- Vérification d'un conteneur ou test d'une prise : une demande en attente plus vieille que 8 s (attente du Web) est close
  sans appel (`EXPIRED`), mot de passe candidat effacé.
- Cohérence d'un intervalle d'énergie : ses deux relevés appartiennent à son époque (vérifié par le worker à la création).
- Cohérence `service.mode` / maintenance active, validité IANA du fuseau, intervalle TLS par défaut (24 h, constante).
- Purges par lots de 1000 (§13.3), par sonde ou par source pour suivre les index : intervalles puis relevés à 30 j, résultats et
  contrôles immédiats, vérifications de conteneur et tests de prise terminés à 30 j, audit à 90 j, file d'envoi terminée à
  30 j, sessions expirées ; source désactivée depuis 30 j sans époque ni relevé, avec sa configuration (ARB-R36).
