# HomeOps : règles de travail

Projet en français. Code et documents KISS, DRY, propres, sans verbosité. La spécification
(`Docs/HomeOps-SPECIFICATION.docx`) et le MPD (`Conception/BDD/MPD.sql`) font référence ; le front de
référence est le design « HomeOps Organique » (README).

## Git et CI
- `main` reste toujours vert et déployable : aucun commit direct, il est protégé sur GitHub.
- Une branche par étape, nommée `<lot>/<sujet>` (`l2/inventaire`, `ci/…`, `docs/…`), poussée tôt pour passer
  d'un poste à l'autre ; `homeops-sync.ps1` synchronise la branche courante.
- Une branche publiée se met à jour par `git merge main`, jamais par rebase ni push forcé : le squash final
  donne de toute façon un historique propre sur `main`.
- Livraison par pull request vers `main` : CI verte obligatoire (compilation, tests, CodeQL, images, scan, lab,
  restauration) et revue appliquée, puis fusion en un seul commit (squash) avec l'accord de l'utilisateur ;
  la branche est supprimée ensuite.
- Messages courts et synthétiques dans le style du dépôt (« L2 : inventaire des services »), sans signature
  d'assistant ni Co-Authored-By.

## Qualité et sécurité
- Chaque étape : tests automatisés, puis revue par un agent indépendant ; ses défauts vérifiés sont corrigés
  avant la fusion.
- Tout téléchargement (image, outil, paquet, action) : accord explicite de l'utilisateur, version figée
  (digest, SHA ou empreinte), provenance et signature vérifiées quand elles existent.
- Secrets hors dépôt (`deploy/secrets/`), jamais affichés.
- Docker Desktop éteint quand on ne développe plus.

## Preuves de certification
HomeOps sert au titre RNCP39583 (registre : `Docs/Preuves/README.md`). Chaque étape tient ses preuves à jour, dans la
même pull request :
- `CHANGELOG.md` : changements sous « Non publié » ; à la fin d'un lot, version datée, commit, migrations, recettes,
  puis tag `vX.Y.Z` et release GitHub avec l'accord de l'utilisateur.
- `Docs/Preuves/anomalies.md` : chaque défaut vérifié (revue, test, navigateur) devient une ligne ANO-nnn ; fiche
  détaillée pour la sécurité et l'intégrité.
- `Docs/Preuves/recette.md` : état des recettes REC couvertes par l'étape et tests qui les prouvent.
- `Docs/Preuves/decisions.md` : arbitrages, validations de l'utilisateur, écarts à reporter dans la spec.
- `Docs/Preuves/suivi.md` : dates réelles et indicateurs. Rien n'est inventé : un résultat simulé reste signalé comme tel.
