# Échantillon RGAA

Évaluation de l'accessibilité de HomeOps (spec §16, REQ-ACC01 à REQ-ACC08, REC32) sur l'échantillon minimal de la
spécification, version 0.4.0, le 2026-12-07. Référence : RGAA 4.1, critères ciblés par la spec (3.1, 3.2, 7.1, 7.3,
10.7, 10.11, 11.1, 11.10, 13.8), plus le critère 3.3 et la structure de page.

## Méthode

- **Environnement** : instance jetable de la branche `l4/pwa` (ARB-R43), états des services et énergie simulée insérés en
  base, compte et secret kiosque de test.
- **Navigateurs** : navigateur intégré (Chromium) et Microsoft Edge sans interface, piloté par le protocole DevTools
  (ARB-R46).
- **Mesures écrites pour l'occasion**, sans outil d'audit téléchargé (un scanner ne suffit pas, §16) :
  - contraste WCAG calculé sur les couleurs rendues, fonds superposés compris, dans les trois thèmes ;
  - parcours au clavier par de vraies touches Tab, avec contrôle du focus visible à chaque arrêt ;
  - arbre d'accessibilité du navigateur : régions, titres, zones annoncées, éléments sans nom ;
  - largeur de page et éléments débordants à 320 et 640 px ;
  - éléments encore animés.
- **Captures** à 320 px examinées par l'assistant qui a mené les mesures.

## Échantillon

Initialisation, connexion, profil, vue d'ensemble, création et édition de service, fiche de service, incident, confirmation
Docker, réglages (énergie, kiosque), détail énergie, kiosque, page hors ligne. L'initialisation n'est pas rejouée :
l'instance est déjà initialisée. Elle partage le gabarit et les champs de la connexion.

## Résultats

| Critère | Vérification | Résultat |
|---|---|---|
| 3.1 Information par la couleur | Statuts, badges et thème actif | Chaque statut porte un libellé ; le thème actif est signalé par `aria-pressed` ; le thème rouge ne change aucun libellé (REQ-U08) |
| 3.2 Contraste du texte | Tout texte visible des pages de l'échantillon, thèmes clair, sombre et rouge | Aucun texte sous 4,5:1 (3:1 pour le grand texte), états de panne du thème rouge compris |
| 3.3 Contraste des composants | Bordure des champs, focus, couleurs d'état, bouton principal | Bordure 3,02, 3,3 et 3,56:1 selon le thème ; focus 5,94:1 au moins ; états 4,3:1 au moins ; bouton principal 4,61:1 au moins |
| 7.1, 7.3 Scripts au clavier | Tab réels sur la vue d'ensemble (17 arrêts), l'édition de service (16), le kiosque (3) et 7 autres pages | Tout est atteint au clavier : pause, choix du thème, affichage d'un secret, formulaires Docker repliés une fois ouverts. Aucun `tabindex` positif, aucune commande ni contenu révélé au seul survol (REQ-U01) |
| 10.7 Focus visible | Contour ou ombre à chaque arrêt, élément dans la fenêtre | Aucun arrêt sans focus visible |
| 10.11 Redistribution | Neuf pages d'administration, kiosque, page hors ligne, à 320 et 640 px (zoom 200 % d'une fenêtre de 1 280 px) | Largeur de page égale à la fenêtre, aucun élément débordant, aucun texte tronqué |
| 11.1 Étiquettes | Tous les champs de l'échantillon | Chaque champ a son étiquette ; consignes liées par `aria-describedby` |
| 11.10 Contrôle de saisie | Création de service vide, connexion refusée | Champs obligatoires en `required`. Après l'échec : `aria-invalid`, erreur liée au champ et focus sur le premier champ en erreur ; refus de connexion en `role="alert"`, focalisé |
| 13.8 Mouvement | Préférence système « réduire les animations », réglage d'instance | Animations limitées à l'apparition de la page et aux transitions des champs, aucune permanente ; toutes supprimées par la préférence système et par le réglage « réduites » (REQ-ACC07). L'actualisation automatique a sa pause, et seuls ses changements de comptes et d'avertissements sont annoncés (REQ-ACC06) |
| Structure | Arbre d'accessibilité | Langue `fr`, titre propre à chaque page, un seul `h1`, titres hiérarchisés ; régions bannière, navigation nommée, principale et sections nommées ; lien d'évitement en premier arrêt ; aucun bouton, lien ou champ sans nom |

Il n'y a aucune modale : les confirmations s'affichent dans la page (REQ-ACC02, sans objet).

**Défaut trouvé** par la revue indépendante : la page hors ligne n'avait pas de lien d'évitement, et son animation
ignorait le réglage de mouvement (ANO-112). Corrigé, puis revérifié : lien d'évitement, contraste dans les trois thèmes,
animation désactivée.

## Limites

Restent à faire par l'utilisateur (REC32, REC25) :
- **Lecteur d'écran réel** (NVDA, VoiceOver) : seuls l'arbre d'accessibilité et les zones annoncées ont été vérifiés,
  pas l'écoute.
- **Téléphone réel** via le VPN : installation de la PWA et parcours sur iPhone.
- **Écran réel du kiosque** : tailles de lecture (REQ-ACC08).

Le zoom du texte seul n'existe pas dans Chromium : le zoom à 200 % a été vérifié en zoom de page.
