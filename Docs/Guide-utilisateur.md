# Guide utilisateur HomeOps

Ce guide s'adresse à la personne qui utilise HomeOps au quotidien : elle surveille ses services, suit les incidents,
pilote des conteneurs et lit la consommation d'une prise. Il décrit l'interface telle qu'elle s'affiche. Les tâches
d'exploitation (réseau, certificats, sauvegarde, restauration, mises à jour) sont dans le
[guide d'exploitation](Guide-exploitation.md), citées par leur numéro de section.

Le menu du haut donne cinq pages : Vue d'ensemble, Services, Incidents, Réglages, Mon compte. L'écran Énergie
s'ouvre par « Voir le détail » sur la vue d'ensemble.

## 1. Première installation

La mise en service des conteneurs est faite par l'exploitant : guide d'exploitation §9 (« Mise en service »). Elle
fournit l'adresse de HomeOps et le code d'installation, fichier `bootstrap_secret` de `deploy/secrets/` (lab) ou de
`deploy/real/secrets/` (réel). Lab : https://localhost:8443 (README, « Développer »).

Créer le compte administrateur, une seule fois :

1. Ouvrir l'adresse de HomeOps suivie de `/setup`. Page « Bienvenue dans HomeOps ».
2. Renseigner :
   - « Code d'installation » : celui défini au déploiement ;
   - « Identifiant » : de 1 à 80 caractères ;
   - « Mot de passe » : 15 à 128 caractères, espaces acceptés ;
   - « Confirmation du mot de passe ».
3. Cliquer sur « Créer mon compte administrateur », puis sur « Se connecter ».

« Code d'installation incorrect. » : le code saisi n'est pas celui du serveur. Le bandeau « Le code d'installation
n'est pas configuré sur le serveur » renvoie à l'exploitant. Ensuite, `/setup` affiche « Instance déjà
initialisée » : l'initialisation ne se rouvre pas.

Ensuite, la page « Se connecter à HomeOps » demande « Identifiant » et « Mot de passe ». Mon compte offre
« Se déconnecter » et « Modifier le mot de passe » : toutes les sessions sont alors fermées.

### Activer le kiosque

Le kiosque est un affichage permanent en lecture seule, sans droit d'administration (écran fixe, tablette).

1. Sur l'appareil du kiosque, ouvrir l'adresse de HomeOps suivie de `/kiosk/activate`.
2. Saisir le « Secret kiosque » (donné par l'exploitant, fichier `kiosk_secret`) et cliquer sur « Activer ».
3. L'écran « Kiosque » s'affiche et se rafraîchit seul.

Le kiosque n'affiche jamais d'adresse, de note, de commande ni de lien vers l'administration. Un secret erroné
donne « Secret kiosque incorrect. ». Si l'exploitant change le secret, il faut réactiver (guide d'exploitation §2).

## 2. Ajouter un service

Un service est un équipement ou une application à surveiller. Ses sondes en mesurent la disponibilité. HomeOps
accepte 20 services et 3 sondes par service.

1. Page Services, bouton « Ajouter un service » (ou depuis la vue d'ensemble vide).
2. Page « Nouveau service » :
   - « Nom » : unique, visible aussi au kiosque ;
   - « Adresse » : obligatoire, affichée seulement ; les sondes ont leur propre cible ;
   - « Description » et « Notes de dépannage » : facultatives ; les notes ne sont visibles que de l'administrateur.
3. Cliquer sur « Créer le service ». La fiche s'ouvre.

Sans sonde, le service reste « Inconnu » avec la raison « Aucune sonde de disponibilité ». Ajouter au moins une
sonde :

1. Fiche du service, onglet « Sondes », bouton « Ajouter une sonde ».
2. Donner un « Nom » (obligatoire) et choisir le « Type » :
   - « HTTP(S) : statut d'une URL » : cible = URL complète ; « Statut HTTP attendu » vide = 200 ;
   - « TCP : ouverture de connexion » : cible = nom d'hôte ou adresse IP, et « Port » ;
   - « TLS : expiration du certificat » : même cible, « Port », « Nom SNI (facultatif) ».
3. Les champs « Intervalle », « Délai maximal », « Échecs avant incident » et « Réussites avant rétablissement »
   peuvent rester vides : les valeurs par défaut de Réglages s'appliquent (à l'installation : 60 s, 5 s, 3 et 2),
   sauf l'intervalle d'une sonde TLS : un jour. Bornes de l'intervalle : HTTP et TCP de 30 à 3 600 s, TLS de 3 600 à
   86 400 s.
4. Cliquer sur « Ajouter la sonde ». Le bouton « Contrôler » de la sonde lance un contrôle immédiat.

La cible doit respecter la politique réseau du déploiement ; sinon le formulaire la refuse. Dans le lab, seules les
adresses du réseau des cibles `172.30.90.0/24`, ports 80 et 443, sont admises, et aucun nom : par exemple TCP
`172.30.90.10` port 443 (le proxy) ou HTTP `http://172.30.90.20/rpc/Shelly.GetDeviceInfo` (la prise simulée). « Modifier » change une
sonde. Pour la retirer, cocher la case puis « Retirer la sonde » : elle ne s'exécute plus, son historique reste.
Si la sonde a un incident actif, changer sa cible ou son type demande une case de confirmation : l'incident est
alors terminé (« Configuration remplacée »), sans courriel de rétablissement.

« Modifier » sur la fiche change le nom, l'adresse et les notes. « Supprimer le service » demande de saisir son nom ;
la suppression est définitive (sondes, résultats, incidents, notes, maintenances, historique des commandes) et sans
effet sur le conteneur Docker.

## 3. Lire les états

### Disponibilité

Chaque service porte un badge de disponibilité et une raison (survol du badge, ou aperçu du service).

| Badge | Sens | Raisons affichées |
|---|---|---|
| Disponible | Les sondes répondent | « Toutes les sondes répondent » |
| Indisponible | Un incident est actif | « Incident en cours », « 2 incidents en cours » |
| Inconnu | HomeOps ne peut pas conclure | voir ci-dessous |

« Inconnu » n'est pas une panne. Raisons possibles : « Aucune sonde de disponibilité », « En attente d'une
observation » (sonde toute neuve), « Échec à confirmer » (un échec, sous le seuil « Échecs avant incident »),
« Données périmées » (le dernier contrôle est trop ancien pour être fiable) et « Panne confirmée pendant la
maintenance, sans incident ». « Dernière panne confirmée, données périmées » est un incident dont l'état n'est
plus rafraîchi. La sonde TLS ne change pas la disponibilité : elle ajoute le badge « Certificat jusqu'au … » ou
« Certificat expiré ».

La vue d'ensemble compte Disponibles, Indisponibles, Inconnus, et se rafraîchit toutes les 15 secondes (« Pause »
l'arrête). Le bandeau « Collecte interrompue » signale que le worker est muet depuis plus de 90 secondes : les états
affichés peuvent être périmés.

### Modes de surveillance

Le mode se règle dans la section « Surveillance » de la fiche du service.

- Normal : contrôles périodiques, incidents et alertes courriel.
- Maintenance (badge « Maintenance ») : « Démarrer une maintenance », avec une « Durée » (5 minutes à 7 jours) et un
  « Motif (facultatif) ». Les contrôles continuent, mais aucun incident ne s'ouvre et aucun courriel ne part ; un
  incident déjà ouvert peut se rétablir. À l'échéance, la maintenance se termine seule. « Terminer la maintenance »
  la clôt avant.
- Suspendu (badge « Suspendu ») : « Suspendre la surveillance ». Plus aucun contrôle périodique ; les incidents
  ouverts restent ouverts. Un contrôle immédiat (« Contrôler ») reste possible, sans effet sur eux.
  « Reprendre la surveillance » revient au mode normal.

### Incidents

Un incident s'ouvre quand une sonde atteint son seuil d'échecs. Page Incidents, filtres « Tous », « Actifs »,
« Rétablis », « Remplacés », puis par service et par dates (« Filtrer »).

- Actif : panne confirmée. Le bouton « Prendre en charge » le passe à « Pris en charge » : cela marque seulement que
  vous vous en occupez.
- Rétabli : confirmé par les sondes elles-mêmes (le nombre de « Réussites avant rétablissement »). Aucun bouton ne
  rétablit un incident, et une commande réussie ne le fait pas non plus.
- Configuration remplacée : terminé parce que la sonde a changé de cible ou de type.

La chronologie liste les étapes et les notes. « Ajouter une note » enregistre un diagnostic horodaté.
« Ouvrir le service » mène à la fiche.

## 4. Commander un conteneur

Le service peut piloter un conteneur Docker (démarrer, arrêter, redémarrer) par un connecteur. Seuls les conteneurs
autorisés par le connecteur sont acceptés ; ceux de HomeOps sont toujours refusés.

### Associer un conteneur

1. Sur la fiche, section « Conteneur associé », ouvrir « Associer un conteneur » (ou « Changer de conteneur »).
2. Saisir l'« Identifiant complet du conteneur » : 64 caractères hexadécimaux, obtenus avec
   `docker inspect --format '{{.Id}}' <nom du conteneur>`.
3. Cliquer sur « Vérifier et associer ». Le connecteur vérifie le conteneur et peut le refuser (hors liste autorisée,
   introuvable, ou faisant partie de HomeOps).

Sans association, la section indique « Aucun conteneur associé : équipement physique ou service hors Docker ».
L'état est relevé toutes les 30 secondes : « En marche », « Arrêté », « En pause », « Redémarrage », « Hors d'usage »,
« Créé, jamais démarré », « Suppression en cours » ou « Inconnu ». « Inconnu » signifie que le connecteur n'a pas
répondu ; « Relevé interrompu » que la dernière valeur n'est plus actuelle.

### Lancer une commande

1. Cliquer sur « Démarrer », « Arrêter… » ou « Redémarrer… ». Un bouton est grisé quand l'état relevé le rend
   inutile (démarrer un conteneur en marche, par exemple).
2. Un panneau demande confirmation : « Démarrer le conteneur … du service « … » ? ». Cliquer sur « Confirmer »,
   ou sur « Annuler ».
3. Pour « Arrêter », choisir d'abord la protection du service, qui s'applique avant l'envoi et reste quel que soit
   le résultat : « Maintenance pendant » une durée, ou « Suspension de la surveillance ». Cela évite l'incident et
   le courriel que l'arrêt provoquerait. Pour démarrer ou redémarrer, le mode en cours est conservé.

L'intervention apparaît sous la section, avec son état :

| État | Sens |
|---|---|
| En file | Attend le worker, qui l'envoie au connecteur |
| En cours | Envoyée au connecteur |
| Sans réponse | Pas de réponse dans le délai ; l'issue est relue dans le journal du connecteur, sans nouvel envoi |
| Réussie | Docker a exécuté la commande |
| Échouée | Refusée ou en erreur ; le motif est affiché |
| Indéterminée | L'issue n'a pas pu être vérifiée |

« Réussie » ne veut pas dire « rétabli » : seules les sondes déclarent le service rétabli, après leurs contrôles.

### Résultat indéterminé et verrou

Une intervention « Indéterminée » bloque le conteneur : le message « Nouvelle commande impossible tant qu'une
opération Docker est en cours ou indéterminée sur ce conteneur » remplace les boutons. L'interface n'a aucun bouton
pour lever ce verrou, volontairement. Elle affiche la « Référence pour l'exploitant » : la relever et la
transmettre à l'exploitant, qui lève le verrou (guide d'exploitation §5). Après la levée, la mention
« verrou levé par l'exploitant » apparaît et le conteneur accepte de nouveau une commande.

Après une restauration, un bandeau indique « Commandes suspendues depuis la restauration » : l'exploitant doit
d'abord rapprocher les opérations restaurées (guide d'exploitation §4).

## 5. Suivre l'énergie

HomeOps lit une prise Shelly sur le réseau local toutes les 60 secondes. Il ne la commande jamais.

### Configurer la prise

1. Page Réglages, carte « Énergie » (aussi par « Configurer la prise » sur la vue d'ensemble).
2. Cocher « Activer le suivi énergétique » et renseigner :
   - « Adresse de la prise » : nom ou adresse IP, sans `http://` ni port (lab : prise simulée `172.30.90.20`, sans
     mot de passe ; puissance réglée par
     `Invoke-RestMethod -Method Put http://localhost:58081/lab/state -ContentType application/json -Body '{"power":60}'`) ;
   - « Mot de passe de la prise » : seulement si la prise en a un ; il est enregistré et jamais réaffiché
     (« Retirer le mot de passe enregistré » l'efface) ;
   - « Tarif (€/kWh) » : un tarif unique, hors abonnement ; vide, le coût n'est pas estimé ;
   - « Puissance maximale (W) » : celle du matériel.
3. Cliquer sur « Tester la prise » (sans enregistrer), puis « Enregistrer ».

La carte affiche le « Dernier relevé » ou son motif d'échec, par exemple « mot de passe refusé par la prise » ou
« une autre prise répond à cette adresse ». Dans ce dernier cas, enregistrer la nouvelle prise ouvre un nouvel
historique. Voir aussi guide d'exploitation §7 (« Prise énergétique »).

### Lire l'écran Énergie

La vue d'ensemble résume : puissance actuelle, énergie d'« Aujourd'hui », coût estimé. « Voir le détail » ouvre
l'écran Énergie, avec une période (« 24 h », « 7 j », « 30 j ») :

- « Énergie consommée » sur la période ; « Énergie mesurée, partielle » si la collecte a des trous ;
- « Coût estimé » : au tarif actuel, hors abonnement ; il ne remplace pas la facture ;
- « Puissance actuelle », avec l'âge du dernier relevé ;
- « Pic » et « Jour le plus élevé » ;
- un graphique : puissance moyenne par tranche de 5 minutes sur 24 h, consommation par jour sur 7 et 30 jours.
  « Valeurs du graphique » donne le tableau équivalent.

Les périodes sans relevé restent vides, jamais comptées à zéro. L'historique est conservé 30 jours. Les badges
signalent la qualité : « Données simulées » (simulateur du lab), « Mesure périmée » (dernier relevé en échec ou trop
ancien, la dernière valeur reste datée) et « Collecte désactivée ».

## 6. Récupérer son compte

Mot de passe perdu : il n'y a pas de lien « mot de passe oublié ». L'administrateur, ou son exploitant, lance sur
le serveur, depuis la racine du dépôt (réel : l'arbre du réel) :

```powershell
docker compose -f deploy/compose.lab.yaml exec -it web dotnet HomeOps.Web.dll reset-admin-password
```

En réel, remplacer le fichier par `deploy/real/compose.yaml` et lancer depuis l'arbre du réel (guide d'exploitation
§9). La commande est interactive : la lancer dans un terminal. Sans terminal, elle ne lit rien et refuse le mot de
passe vide. Elle demande le nouveau mot de passe (15 à 128 caractères) et sa confirmation ; l'identifiant ne change
pas. Elle ferme toutes les sessions et ne rouvre pas la page d'initialisation. En lab, l'avertissement
« CompromisedPasswordsFile non configuré » est attendu. Se reconnecter ensuite sur la page « Se connecter »
(`/auth/login`).

## 7. Signaler un problème

Relever, avant de contacter l'exploitant :

- la version de HomeOps, que l'interface n'affiche pas : la demander à l'exploitant (guide d'exploitation §7) ;
- la date et l'heure exactes, avec le fuseau ;
- le code ou le message d'erreur affiché ;
- la « Référence » affichée sur la page d'erreur, ou la « Référence pour l'exploitant » d'une commande indéterminée ;
  un refus ordinaire (champ invalide, commande refusée) n'en montre pas : l'heure suffit ;
- les étapes pour reproduire le problème : page, bouton, service concerné.

Ne jamais transmettre de mot de passe, de code d'installation, de secret kiosque, de mot de passe de la prise, d'export
de la base ni de journal non relu. Le
support ne les demande jamais (guide d'exploitation §7).
