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
