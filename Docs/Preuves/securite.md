# Sécurité : grille de REC28 et synthèse OWASP

Campagne REC28 de la version en cours (spec §15, §20.2). `SecurityTests` découvre les routes et les champs des formulaires
dans l'application elle-même : une route ou un champ ajouté y entre seul ; un champ sans valeur d'essai, ou d'un type inconnu,
fait échouer la campagne.

## Exigences et preuves

| Exigence | Contrôle | Preuve |
|---|---|---|
| REQ-SEC01 Rôle, session, CSRF, version | Toute route hors liste close refuse le visiteur et le kiosque ; la session administrateur n'ouvre pas le kiosque ; chaque écriture refuse l'absence de jeton, un jeton forgé et celui d'une autre session, base inchangée | `SecurityTests` ; versions : `InventoryTests`, `SettingsTests`, `AssociationTests` |
| REQ-SEC02 Sorties, requêtes, shell | Chaque page avec des données hostiles, chaque champ de chaque formulaire et chaque paramètre d'adresse avec 19 valeurs invalides ; constructions dangereuses absentes du code ; compte de la base sans commande, ni fichier, ni autre rôle | `SecurityTests`, `RoleTests`, CodeQL |
| REQ-SEC03 Secrets | Absents des pages, adresses, journaux (échec d'écriture compris) et en clair de la base, sur un parcours qui les emploie tous ; absents des journaux, de la configuration et des images finales (contenu et historique) du lab | `SecurityTests`, `deploy/lab-check.sh smoke`, push protection (REC30) |
| REQ-SEC04 Cibles | Politique appliquée à l'adresse jointe, aucune redirection suivie | `TargetTests`, `ProbeRunnerTests` (REC06) |
| REQ-SEC05 En-têtes, HTTPS | CSP, `frame-ancestors`, `nosniff`, `Referrer-Policy` sur chaque réponse, erreur comprise ; hôte reçu jamais repris ; pages jamais conservées | `SecurityTests`, `HealthTests`, smoke du lab |
| REQ-SEC06 Audit | Suite complète : initialisation, kiosque, connexion, verrouillage, mot de passe, inventaire, réglages, commande refusée, déconnexion ; restauration et levée d'un verrou | `SecurityTests`, `InterventionTests`, `lab-check.sh restore` |
| REQ-SEC07 Nomenclature, vulnérabilités | Une nomenclature CycloneDX par image (artefact `sbom` de la CI) ; Grype bloquant, exceptions motivées | CI, REC30 |
| REQ-SEC08 Lab et réel séparés | Projets, réseaux, secrets distincts | `deploy/real-check.sh` (REC31) |
| REQ-API01 Erreurs | Problem Details sous `/api` ; ailleurs, une erreur interne ne montre qu'une référence, retrouvée dans les journaux ; 503 si la base ne répond pas ; corps de 64 Kio au plus | `SecurityTests`, smoke du lab |
| REQ-API02 Lecture sans effet | Toutes les lectures, et toute autre méthode sur les adresses de formulaire : base identique avant et après, hors date d'activité de la session (une fois par minute) | `SecurityTests` |

## OWASP Top 10:2025

| Famille | Mesures dans HomeOps | Preuves |
|---|---|---|
| A01 Contrôle d'accès | Administrateur exigé par défaut, liste close de routes ouvertes, session kiosque distincte et en lecture ; connecteur limité à une liste de conteneurs | `SecurityTests`, `KioskTests`, `ConnectorTests` |
| A02 Configuration | En-têtes stricts, secrets en fichiers, base non publiée, lab et réel séparés, erreurs sans détail | `SecurityTests`, `real-check.sh`, smoke du lab |
| A03 Chaîne logicielle | Paquets verrouillés, images et actions figées, audit NuGet, Grype et CodeQL bloquants, nomenclature par image | CI, REC30 |
| A04 Cryptographie | Mots de passe hachés (`PasswordHasher`), mot de passe de la prise chiffré par Data Protection, mTLS avec le connecteur, sauvegardes chiffrées | `SecurityTests`, `ConnectorTests`, `lab-check.sh restore` |
| A05 Injection | Sorties échappées, CSP sans script en ligne, requêtes paramétrées, aucun shell | `SecurityTests`, `RoleTests`, CodeQL |
| A06 Conception | Commandes confirmées, protégées et idempotentes ; issue incertaine jamais rejouée ; cibles filtrées (SSRF) | `InterventionTests`, `TargetTests` |
| A07 Authentification | Secret d'initialisation à usage unique, verrouillage, limite par adresse, sessions révocables | `SetupTests`, `LoginTests`, `SessionTests` (REC01 à REC04) |
| A08 Intégrité | Révisions et contraintes en base, jetons CSRF, migration et restauration éprouvées | `SchemaParityTests`, `lab-check.sh` (REC26, REC29, REC31) |
| A09 Journalisation | Audit corrélé par `traceId`, sans secret ; alertes par courriel | `SecurityTests`, `SmtpTests` |
| A10 Exceptions | Base, relais, prise, worker ou connecteur en panne : état dégradé affiché, jamais un faux succès | `SecurityTests`, `HealthTests`, `EnergyTests`, `SmtpTests` |

## Limites connues

- Les refus techniques (CSRF, session absente, limite de débit) ne sont pas écrits dans l'audit : un visiteur pourrait le
  remplir (ARB-R64).
- Le compte de l'application peut supprimer des lignes d'audit, pour la rétention ; l'audit n'est en ajout seul que par le code.
- Le remplacement d'un secret fourni en fichier (initialisation, kiosque, base) se fait sur l'hôte, hors de l'audit.
- Un formulaire de plus de 64 Kio une fois encodé est refusé (400) et la saisie perdue : des notes de 10 000 caractères y
  arrivent avec des symboles (« € »), non avec des lettres accentuées.
- La recherche de secrets du lab ne voit ni les couches intermédiaires des images, ni les journaux d'un conteneur recréé.
- Le secret scanning de GitHub ne reconnaît que les formats de fournisseurs connus.
