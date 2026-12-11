# Écoconception et premier affichage (REC34)

Spec §17.1 et §17.2. Mesures du 2026-12-11 sur le poste de développement, branche de la PR #43 ; ARB-R66 et ARB-R67.

## Méthode

- `deploy/eco-check.mjs` pilote Edge (poste) ou Chrome (CI) sans interface et lit le trafic réel. Joué par la CI à chaque
  pull request, et par le jeu de charge sur la base de 30 jours.
- Ouverture à froid : navigation privée neuve, ni cache ni service worker ; les copies du service worker sont comptées.
- Profil mobile (REQ-PERF03) : 390 × 844, processeur ralenti 4 fois, 4G lente de Lighthouse appliquée par CDP (562,5 ms par
  requête, 1,47 Mbit/s descendant, 0,675 montant). Page utile : la fin du chargement ou le plus grand élément affiché, le
  plus tardif, plus 0,35 s de fondu ; verdict sur la pire de 5 ouvertures.
- Onglet masqué : un autre onglet passe devant, `document.hidden` vérifié.

## Résultats, base de 30 jours et 20 services

| Exigence | Cible | Mesure | Verdict |
|---|---|---|---|
| REQ-ECO01 trafic | < 500 Kio à froid, HomeOps seul, sans média | 237,4 à 241,0 Kio par vue, 15 ou 16 requêtes : page 2,6 à 6,2 Kio, styles 11,1, scripts 3,5, polices 137,6 ; aucune requête hors de HomeOps, aucun média. Avant compression : 315 à 331 Kio (lab) | atteint |
| REQ-ECO02 actualisation | une seule, groupée ; suspendue onglet masqué ; kiosque visible maintenu | 2 requêtes de synthèse en 40 s visible, 0 en 40 s masqué, 1 au retour ; kiosque : 2 en 40 s ; 3,1 Kio par actualisation, 0,7 Mio par heure d'onglet visible | atteint, ANO-172 ouverte |
| REQ-ECO03 courbes et listes | ≤ 300 points, pagination | 289 points au plus (`EnergyPeriodTests`), 30 barres ; incidents par 25 ; 20 services au plus | atteint |
| REQ-ECO03 purge | 30 jours, audit 90 jours | `RetentionTests` ; audit et sessions expirées ajoutés (ANO-168) | atteint |
| REQ-ECO03 stockage | mesuré | base de 732 Mo ; résultats de sondes 699 Mo (282 octets par ligne, 2,6 millions de lignes), énergie 24 Mo | mesuré |
| REQ-ECO03 collecte | mesurée | 60 sondes et une prise, chaque minute : 17,9 Kio/min reçus et 24,7 émis par le worker ; journaux, Web exclu, 0,1 Kio/min | mesuré |
| REQ-PERF03 premier affichage | < 3 s | pire de 5 : connexion 2,54 s, vue d'ensemble 2,52 s, kiosque 2,70 s | atteint |
| Énergie comparative (§17.2) | mesurée ou limite publiée | non mesurée, voir ci-dessous | à faire sur l'hôte réel |

Trois exécutions du jeu de charge ce jour-là, aucune écartée en silence :

1. 2 min de charge et 20 de repos : REQ-PERF01 et REQ-PERF02 en échec (3 requêtes sans réponse, retard de 3 567 s). Le
   journal de Windows montre le poste en veille de 11 h 57 à 12 h 57, batterie vide : mesure invalide, refaite.
2. 5 min et 15 min : tout atteint, sauf une vue d'ensemble restée 40 s sans s'actualiser (ANO-172, cause inconnue, encore
   ouverte). Le stockage et la collecte ci-dessus en viennent.
3. 2 min et 2 min, contrôle complété : tout atteint. Les lignes ECO01, ECO02 et PERF03 en viennent.

## Énergie : limite

Le lab n'a qu'une prise **simulée** : elle rend la puissance qu'on lui donne et ne mesure aucun appareil. Aucun chiffre
d'énergie, de gain ou de CO₂ n'est donc avancé. Seul indice disponible, le processeur : HomeOps et sa base en emploient
2,6 % des 2 vCPU au repos, 60 sondes actives.

Protocole, une fois la prise réelle posée sur l'hôte : HomeOps arrêté puis démarré, deux fenêtres de 24 h chacune,
alternées, même charge ; relever la date, les versions, la température de la pièce et les tâches actives. Le compteur de
la prise se lit à la main, puisque HomeOps arrêté ne relève rien. Si l'écart entre deux fenêtres identiques dépasse
l'écart entre arrêté et démarré, publier que la mesure ne conclut pas.

## Choix, selon le questionnement du RGESN

| Thème | Choix de HomeOps | Reste |
|---|---|---|
| Stratégie | Un seul administrateur, 20 services au plus, aucune télémétrie | — |
| Terminaux | Pages rendues par le serveur, un script de 8 Kio, utilisables sur un mobile lent ; PWA plutôt qu'application | — |
| Contenus | Aucun média ; icônes et décor en SVG ; deux polices locales | Polices : 138 Kio, plus de la moitié d'une ouverture à froid |
| Frontend | Textes compressés ; synthèse fusionnée en place ; animations réductibles | Animations décoratives actives par défaut, gardées à la demande de l'utilisateur (ARB-R57) |
| Backend | Contrôles toutes les 60 s par défaut ; aucun corps de réponse conservé | — |
| Hébergement | Hôte existant du homelab, mêmes images pour le lab et le réel | Énergie à mesurer |
