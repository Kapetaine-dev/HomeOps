# Anomalies : processus, registre et fiches

Pièces P13 et P20 du dossier de certification (C2.3.2, C4.2.1, C4.2.2). Les anomalies ci-dessous sont **réelles** :
pour le lot L1, présentes sur `main` (développement direct, avant le processus par pull request) et corrigées par un
commit suivant ; à partir du lot L2, trouvées sur la branche de l'étape et corrigées avant fusion. Les revues
indépendantes ne sont pas enregistrées comme revues GitHub : leur trace est le commit de correction cité.

## Processus de collecte et de consignation

1. **Collecte** : une anomalie vient d'une revue indépendante avant fusion (règle du projet), d'un test automatisé ou de
   la CI, d'un essai dans le navigateur, de la supervision de HomeOps (readiness, heartbeat du worker, courriels en
   difficulté) ou d'un utilisateur, par le modèle de ticket GitHub « Anomalie »
   ([.github/ISSUE_TEMPLATE/anomalie.yml](../../.github/ISSUE_TEMPLATE/anomalie.yml)).
2. **Consignation** : une ligne dans le registre ci-dessous (identifiant ANO-nnn, version, source, impact) ; une fiche
   détaillée pour toute anomalie de sécurité ou d'intégrité.
3. **Qualification** : catégories d'impact du dossier (§3.6) : *sécurité*, *intégrité des données*, *blocage d'usage*,
   *dégradation*, *défaut mineur* ; échelle de priorité propre au projet : P1 (sécurité, intégrité, blocage : la fusion
   attend le correctif), P2 (dégradation : corrigée avant fusion ou dans la version suivante), P3 (mineur : planifiée).
4. **Traitement** : reproduction, si possible par un test qui échoue ; analyse de la cause ; correctif sur la branche ;
   test de non-régression vérifié en échec sans le correctif quand c'est possible ; revue ; pull request avec CI verte ;
   mention dans le [journal des versions](../../CHANGELOG.md).

## Registre

« Introduit » : commit qui contenait le défaut sur `main` (L1) ; à partir de L2, le défaut n'a jamais atteint `main`.
« Correctif » : commit sur `main` pour L1 ; pull request et commit de correction de sa branche à partir de L2.

| ID | Version | Source | Impact (priorité) | Anomalie | Introduit | Correctif |
|---|---|---|---|---|---|---|
| ANO-001 | 0.1.0 | Revue, avant commit | Sécurité (P1) | Sans proxy de confiance déclaré, les en-têtes X-Forwarded auraient été crus de tout client ; corrigé avant le premier commit des en-têtes transmis | — | `a9c3387` |
| ANO-002 | 0.1.0 | CI (Grype) | Sécurité (P1) | Image backup : vulnérabilités critiques de la bibliothèque standard Go embarquée par l'outil age du paquet Debian ; scan bloquant | `54082ae` | `a2d0bd6` (age compilé avec un Go à jour) |
| ANO-003 | 0.1.0 | CI (PR Dependabot #1) | Dégradation (P2) | Dependabot proposait PostgreSQL 18.6, contraire à DEC01 ; CI en échec | `48956c9` | `ff7ccd0` (versions majeures ignorées) |
| ANO-004 | 0.1.0 | Revue | Intégrité (P1) | Restauration non atomique : une erreur laissait une base partielle | `54082ae` | `3c1ff94` |
| ANO-005 | 0.1.0 | Revue | Dégradation (P2) | `lab-check.sh` non rejouable sur un lab déjà initialisé | `54082ae` | `3c1ff94` |
| ANO-006 | 0.1.0 | Revue | Dégradation (P2) | Fichier temporaire d'archive, déjà chiffré, laissé après une sauvegarde interrompue | `54082ae` | `3c1ff94` |
| ANO-007 | 0.1.0 | Revue | Blocage d'usage (P1) | Après un échec de formulaire, le focus n'allait pas à l'erreur (accessibilité, REQ-ACC03) | `d6f9bbd` | `f97ea02` |
| ANO-008 | 0.1.0 | Revue | Blocage d'usage (P1) | Changement de thème depuis une page issue d'un POST : erreur 405 | `d6f9bbd` | `f97ea02` |
| ANO-009 | 0.1.0 | CI (smoke test) | Dégradation (P2) | Le formulaire de thème ajoutait un second jeton anti-CSRF : initialisation du smoke test en 400 au lieu de 201 | `d6f9bbd` | `f97ea02` |
| ANO-010 | 0.2.0 | Revue, navigateur | Blocage d'usage (P1) | Champ de sonde masqué mais invalide : envoi bloqué sans message | — | #4 (`9438bc9`) |
| ANO-011 | 0.2.0 | Revue | Défaut mineur (P3) | Port refusé par la politique signalé sous la cible au lieu du port | — | #4 (`9438bc9`) |
| ANO-012 | 0.2.0 | Revue | Dégradation (P2) | Suppression d'un service supprimé entre-temps : erreur 500 | — | #4 (`9438bc9`) |
| ANO-013 | 0.2.0 | Revue | Dégradation (P2) | Politique réseau invalide détectée seulement à l'usage (500) au lieu du démarrage | — | #4 (`9438bc9`) |
| ANO-014 | 0.2.0 | Tests | Défaut mineur (P3) | Accents servis en entités HTML (`&#xE9;`) | — | #4 (`aa77adb`) |
| ANO-015 | 0.2.0 | Tests | Défaut mineur (P3) | Attribut `hidden` écrasé par le style des champs : champs masqués visibles | — | #4 (`aa77adb`) |
| ANO-016 | 0.2.0 | Revue | **Sécurité (P1)** | Vérification de certificat : téléchargement de l'émetteur hors politique réseau (SSRF), délai au-delà de celui de la sonde — [fiche](#ano-016) | — | #7 (`09ff2e5`) |
| ANO-017 | 0.2.0 | Revue | Dégradation (P2) | Statut HTTP hors 100–599 : sonde relancée chaque seconde, aucun résultat | — | #7 (`09ff2e5`) |
| ANO-018 | 0.2.0 | Revue | Dégradation (P2) | Purge par lots de 5 000 lignes, au-delà de REQ-B02 (1 000) | — | #7 (`09ff2e5`) |
| ANO-019 | 0.2.0 | Revue | Dégradation (P2) | Test instable pouvant faire échouer la CI sans défaut du produit | — | #7 (`09ff2e5`) |
| ANO-020 | 0.2.0 | Revue | Défaut mineur (P3) | README affirmant une prise en charge inexistante de l'autorité privée (REQ-P02) | — | #7 (`09ff2e5`) |
| ANO-021 | 0.2.0 | Revue | **Intégrité (P1)** | Interblocage PostgreSQL (40P01) entre un changement de mode et la modification d'une sonde — [fiche](#ano-021) | — | #9 (`a996611`) |
| ANO-022 | 0.2.0 | Revue | Dégradation (P2) | Filtre de date au 31/12/9999 : erreur 500 | — | #9 (`a996611`) |
| ANO-023 | 0.2.0 | Revue | Dégradation (P2) | Filtre d'état non ASCII recopié dans l'en-tête Location : 500 après une prise en charge enregistrée | — | #9 (`a996611`) |
| ANO-024 | 0.2.0 | Revue | Dégradation (P2) | Contrôle en vol écrasant la replanification après un changement de mode : observation retardée jusqu'à 1 h | — | #9 (`a996611`) |
| ANO-025 | 0.2.0 | Revue | Défaut mineur (P3) | Contrôle immédiat en suspension sans mention de son absence d'effet (§8.4) | — | #9 (`a996611`) |
| ANO-026 | 0.2.0 | Navigateur | Défaut mineur (P3) | Filtres d'incidents et formulaire de maintenance mal disposés (règle `main form` en colonne) | — | #9 (`bf71332`) |
| ANO-027 | 0.2.0 | Revue | **Intégrité (P1)** | Course entre l'envoi d'une ouverture et le rétablissement : courriel « Rétabli » perdu — [fiche](#ano-027) | — | #10 (`f7e0be6`) |
| ANO-028 | 0.2.0 | Revue | Dégradation (P2) | Avertissement de certificat effacé par une négociation TLS ratée (REQ-I09, REQ-N05) | — | #10 (`f7e0be6`) |
| ANO-029 | 0.2.0 | Revue | Dégradation (P2) | Secret SMTP non validé ; fichier illisible : relance toutes les 5 s au lieu de 1 et 5 min | — | #10 (`f7e0be6`) |
| ANO-030 | 0.2.0 | Navigateur, revue | Défaut mineur (P3) | Barre de navigation débordant entre 721 et 1 180 px | — | #10 (`f7e0be6`) |
| ANO-031 | 0.2.0 | Revue | Intégrité (P1) | Courriel peut-être parti marqué annulé ou en échec dans trois cas : rétablissement non annoncé | — | #11 (`468e1c1`) |
| ANO-032 | 0.2.0 | Revue | Dégradation (P2) | Smoke test : faux positifs (demande refusée acceptée, doublon non détecté) | — | #11 (`468e1c1`) |
| ANO-033 | 0.3.0 | Revue | **Intégrité (P1)** | Connecteur : deux envois simultanés d'une même opération, le second répondu 409 `CONTAINER_BUSY` pendant que le premier exécutait la commande — [fiche](#ano-033) | — | #13 (`d837a30`) |
| ANO-034 | 0.3.0 | Revue | Dégradation (P2) | Connecteur : résultat non écrit dans le journal, opération RUNNING et conteneur bloqués jusqu'au redémarrage du connecteur | — | #13 (`d837a30`) |
| ANO-035 | 0.3.0 | Revue | Dégradation (P2) | Connecteur : arrêt et redémarrage envoyés avec `t=10`, qui écrasait le délai d'arrêt propre du conteneur | — | #13 (`d837a30`) |
| ANO-036 | 0.3.0 | Revue | Défaut mineur (P3) | Connecteur : délais des inspections et de la commande cumulés au-delà des 30 s du worker | — | #13 (`d837a30`) |
| ANO-037 | 0.3.0 | Revue | Défaut mineur (P3) | Connecteur : erreur imprévue (journal illisible) répondue 500 sans corps ni code | — | #13 (`d837a30`) |
| ANO-038 | 0.3.0 | Revue | Défaut mineur (P3) | Connecteur : identifiant ou empreinte suivis d'un saut de ligne acceptés (`$` au lieu de `\z`) | — | #13 (`d837a30`) |
| ANO-039 | 0.3.0 | Revue | Défaut mineur (P3) | Smoke test : contrôles du connecteur trop larges (code 000 pour toute erreur de connexion, 403 sans motif) | — | #13 (`d837a30`) |
| ANO-040 | 0.3.0 | Revue | Défaut mineur (P3) | Étiquette `homeops.component` posée par le seul compose du lab : protection des conteneurs HomeOps liée au déploiement | — | #13 (`d837a30`) |
| ANO-041 | 0.3.0 | Relecture du rendu | Défaut mineur (P3) | Spécification : en-tête des pages resté à « V1.1 » depuis la version 1.1 | — | #14 (`db2a53f`) |
| ANO-042 | 0.3.0 | Revue | Dégradation (P2) | Conteneur associé : sans relevé (worker arrêté), le dernier état restait affiché comme actuel, contrairement à la règle de fraîcheur (§7.4) | — | #14 (`db2a53f`) |
| ANO-043 | 0.3.0 | Revue | Défaut mineur (P3) | Association : un double envoi répondait 409 « changé entre-temps » ou « déjà associé à un autre service », alors que le conteneur était associé | — | #14 (`db2a53f`) |
| ANO-044 | 0.3.0 | Revue | Défaut mineur (P3) | Association : longueur maximale de 64 caractères tronquant un identifiant collé avec une espace, refusé ensuite | — | #14 (`db2a53f`) |
| ANO-045 | 0.3.0 | Revue | Défaut mineur (P3) | Client du connecteur sans désactivation du proxy d'environnement ni des redirections, contrairement aux sondes | — | #14 (`db2a53f`) |
| ANO-046 | 0.3.0 | Revue | Défaut mineur (P3) | Association : vérification expirée annoncée comme un silence du connecteur, au lieu du worker ; code « non configuré » dupliqué | — | #14 (`db2a53f`) |
| ANO-047 | 0.3.0 | Revue | Défaut mineur (P3) | Tests : refus pour opération bloquante sur le nouveau conteneur, double envoi et changement pendant la vérification non couverts | — | #14 (`db2a53f`) |
| ANO-048 | 0.3.0 | Revue | Défaut mineur (P3) | Recette : REC17 déclarée verte sur la pull request avant toute exécution de sa CI | — | #14 (`db2a53f`) |
| ANO-049 | 0.3.0 | CI (test) | Intégrité (P1) | Association : pour un service sans liaison, rien n'était verrouillé ; une transaction concurrente pouvait remplacer la liaison créée sans voir sa révision (fiche) | — | #14 (`e5edf37`) |
| ANO-050 | 0.3.0 | Test | Défaut mineur (P3) | Suivi d'une intervention : une fois l'issue connue, la fiche gardait un attribut `data-intervention` vide (Razor conserve un attribut `data-*` nul) et le script interrogeait la fiche elle-même toutes les 2 s pendant 10 min | — | #15 (`2764679`) |
| ANO-051 | 0.3.0 | Revue | Dégradation (P2) | Arrêt avec maintenance : une maintenance en cours plus courte que la durée choisie, ou échue sans être close, était conservée ; le service repassait en surveillance normale, conteneur arrêté, avec de fausses alertes | — | #15 (`2764679`) |
| ANO-052 | 0.3.0 | Revue | Dégradation (P2) | Commande refusée par le connecteur avant journalisation (503, Docker ou journal illisible) lue comme une issue inconnue : conteneur bloqué jusqu'au délai de non-réception ; classement des réponses sans test (mutants survivants) | — | #15 (`2764679`) |
| ANO-053 | 0.3.0 | Revue | Défaut mineur (P3) | Clé d'idempotence déjà servie sur un autre service, même action et même révision : reconnue comme un double envoi, « commande enregistrée » annoncée sans rien mettre en file pour ce service | — | #15 (`2764679`) |
| ANO-054 | 0.3.0 | Revue | Défaut mineur (P3) | Recette : REC19 « échec Docker puis start » déclarée sans test qui enchaîne les deux ; libellé du smoke test affirmant un ordre (« suspendu avant l'envoi ») non vérifié | — | #15 (`2764679`) |
| ANO-055 | 0.3.0 | Revue | Défaut mineur (P3) | Suivi : « Sans réponse » jamais affiché sans recharger la fiche, le script ne comparant que l'état, resté RUNNING | — | #15 (`2764679`) |
| ANO-056 | 0.3.0 | Revue | Défaut mineur (P3) | Refus `STOP_TIMEOUT_TOO_LONG`, `REQUEST_INVALID` et `IDEMPOTENCY_CONFLICT` affichés avec le message générique du connecteur | — | #15 (`2764679`) |
| ANO-057 | 0.3.0 | Revue | Défaut mineur (P3) | Attente en file (60 s) plus courte que l'âge maximal du heartbeat (90 s) : une commande acceptée par un worker réputé vivant pouvait expirer sans envoi | — | #15 (`2764679`) |
| ANO-058 | 0.3.0 | Revue (contrôle des exigences) | Sécurité (P1) | Audit des interventions incomplet : refus non audités, changement de mode fait par un arrêt protégé absent du journal d'audit (fiche) | — | #15 (`2764679`) |
| ANO-059 | 0.3.0 | Navigateur | Défaut mineur (P3) | Boutons de commande du conteneur empilés à droite, un par ligne : la règle `main form` (colonne) l'emportait sur la rangée de `.mode-actions` posée sur un formulaire | — | #15 (`2764679`) |
| ANO-060 | 0.3.0 | Revue | Intégrité (P1) | Absente d'un journal du connecteur recréé (volume perdu), une commande était déclarée non reçue ou close sans envoi, conteneur débloqué, alors qu'elle avait pu être exécutée ; la restauration du lab effaçait ce journal à chaque exercice (fiche) | `c9cdbe0` (limite connue, ARB-R21) | #16 (`2fbcbb2`) |
| ANO-061 | 0.3.0 | Revue | Dégradation (P2) | Procédure de l'exploitant : un argument manquant ou inconnu (`release-intervention` sans référence) démarrait un worker complet, qui reprenait les commandes pendant une levée de verrou | — | #16 (`2fbcbb2`) |
| ANO-062 | 0.3.0 | Revue | Dégradation (P2) | Guide d'exploitation : restaurer « sans connecteur joignable » jusqu'au rapprochement rendait le journal illisible ; toutes les interventions restaurées devenaient UNKNOWN, conteneurs bloqués | — | #16 (`2fbcbb2`) |
| ANO-063 | 0.3.0 | Revue | Dégradation (P2) | `end-recovery` levait le mode même connecteur injoignable : une panne passagère rendait UNKNOWN des interventions rapprochables, sans nouvelle tentative possible | — | #16 (`2fbcbb2`) |
| ANO-064 | 0.3.0 | Revue | Défaut mineur (P3) | Rapprochement : l'état du conteneur lu dans le journal, peut-être vieux de plusieurs jours, était écrit comme relevé à l'instant (§7.4) | — | #16 (`2fbcbb2`) |
| ANO-065 | 0.3.0 | Revue | Dégradation (P2) | Restauration acceptée Web ou worker encore connecté : un worker actif pouvait envoyer, avant de lire le mode de récupération, une commande ou un courriel restauré | — | #16 (`2fbcbb2`) |
| ANO-066 | 0.3.0 | Revue | Défaut mineur (P3) | Fin de restauration : commande `end-recovery` sans `--no-deps` et sans l'étape de vérification, contrairement au guide | — | #16 (`2fbcbb2`) |
| ANO-067 | 0.3.0 | Revue | Défaut mineur (P3) | Restauration : message de refus ambigu (« version 0.3.0 »), et même message pour une archive illisible | — | #16 (`2fbcbb2`) |
| ANO-068 | 0.3.0 | Revue | Sécurité (P1) | Fin du mode de récupération auditée sans opérateur : on ne savait pas qui l'avait levé (fiche) | — | #16 (`2fbcbb2`) |
| ANO-069 | 0.3.0 | Revue | Défaut mineur (P3) | Recette : l'exercice de restauration ne prouvait pas « close sans envoi » : journal du connecteur effacé, worker réveillé par l'arrêt de la pile, aucune comparaison du démarrage de la cible | — | #16 (`2fbcbb2`) |
| ANO-070 | 0.3.0 | Revue | Défaut mineur (P3) | Messages et preuves inexacts : journal d'un autre connecteur dit « injoignable » ; règle des 30 jours mal bornée dans le guide ; ARB-R26 justifiait la conservation des courriels restaurés par un cas propre au lab | — | #16 (`2fbcbb2`) |
| ANO-071 | 0.4.0 | Test | Défaut mineur (P3) | Relevé ou instant de calcul daté avec un décalage non nul refusé à l'écriture (Npgsql n'écrit en timestamptz que l'UTC) : ingestion et calculs normalisent en UTC | — | #18 (`9b8b5de`) |
| ANO-072 | 0.4.0 | Revue | Dégradation (P2) | Total de 7 ou 30 jours calculé comme la somme des jours : période couverte dite incomplète dès qu'un trou est à cheval sur minuit, part estimée gonflée par les minuits intérieurs. Deux assertions figeaient ce défaut ; corrigées selon le §11.3 (un intervalle contenu dans la période lui appartient en entier), non pour verdir le test | — | #18 (`9b8b5de`) |
| ANO-073 | 0.4.0 | Revue | Défaut mineur (P3) | Relevé de référence cherché sans filtre sur la source : parcours séquentiel des relevés à chaque ingestion (EXPLAIN : 43 200 lignes, 7,3 ms, contre 0,026 ms par l'index source et date) | — | #18 (`9b8b5de`) |
| ANO-074 | 0.4.0 | Revue | Dégradation (P2) | Purge concurrente d'une ingestion après 30 jours de silence : la référence lue était supprimée avant l'écriture de l'intervalle, relevé perdu sur une violation de clé étrangère ; chaque lot énergétique verrouille désormais les sources, comme l'ingestion | — | #18 (`9b8b5de`) |
| ANO-075 | 0.4.0 | Revue | Défaut mineur (P3) | Courbe de 24 h : un trou commencé avant la limite de chargement ne vidait pas la tranche de reprise, moyenne affichée sur une collecte interrompue | — | #18 (`9b8b5de`) |
| ANO-076 | 0.4.0 | Revue | Défaut mineur (P3) | Doublon à moins d'une microseconde (précision de timestamptz) : violation d'unicité au lieu d'un relevé ignoré | — | #18 (`9b8b5de`) |
| ANO-077 | 0.4.0 | Revue | Défaut mineur (P3) | Code d'erreur de la prise non borné : au-delà de 64 caractères, relevé en erreur perdu sur une erreur d'écriture ; tronqué désormais | — | #18 (`9b8b5de`) |
| ANO-078 | 0.4.0 | Revue | Défaut mineur (P3) | Tests en deçà de leur titre : fuseau de l'instance jamais autre que Paris, bornes de plausibilité (+10 %) et de continuité (125 s) non figées, aucune période couverte avec un trou à cheval sur minuit, concurrence non testée | — | #18 (`9b8b5de`) |
| ANO-079 | 0.4.0 | Test | Défaut mineur (P3) | Lab : contrôle de la prise interrompu (`$2: unbound variable`) par un appel sans second argument sous `set -u` | — | #19 (`d3dcb78`) |
| ANO-080 | 0.4.0 | Revue | Intégrité (P1) | Retour à une prise déjà connue : la page affichait l'autre prise, désactivée, alors que la première était relevée ; enregistrer ce formulaire visait la mauvaise source (fiche) | — | #19 (`d3dcb78`) |
| ANO-081 | 0.4.0 | Revue | Sécurité (P1) | Mot de passe de la prise présenté à un appareil non vérifié : Digest envoyé à toute prise répondant à l'adresse, et ancien mot de passe envoyé à une nouvelle adresse (fiche) | — | #19 (`d3dcb78`) |
| ANO-082 | 0.4.0 | Revue | Dégradation (P2) | « Tester la prise » vidait le mot de passe sans le dire : enregistrer ensuite gardait l'ancien ou échouait sur « mot de passe demandé » | — | #19 (`d3dcb78`) |
| ANO-083 | 0.4.0 | Revue | Défaut mineur (P3) | Désactivation : tarif saisi et retrait du mot de passe ignorés | — | #19 (`d3dcb78`) |
| ANO-084 | 0.4.0 | Revue | Défaut mineur (P3) | Réponse inattendue de la prise (types JSON, clés en double, challenge Digest mal formé) classée `INTERNAL` au lieu d'un code de la prise | — | #19 (`d3dcb78`) |
| ANO-085 | 0.4.0 | Revue | Défaut mineur (P3) | Seul le premier challenge Digest était examiné : une prise offrant MD5 avant SHA-256 était refusée | — | #19 (`d3dcb78`) |
| ANO-086 | 0.4.0 | Revue | Défaut mineur (P3) | Tarif ou puissance maximale non modifiables prise hors ligne : chaque enregistrement exigeait un test | — | #19 (`d3dcb78`) |
| ANO-087 | 0.4.0 | Revue | Défaut mineur (P3) | Aucune contrainte en base : une source active sans adresse ni puissance maximale restait possible (`ck_energy_source_enabled`) | — | #19 (`d3dcb78`) |
| ANO-088 | 0.4.0 | Revue | Défaut mineur (P3) | Tests en deçà : retrait du mot de passe testé en échec seulement, simulateur sans contrôle du nonce ni de l'algorithme, contrôle du lab toujours vrai (« aucun delta sur un relevé écarté ») | — | #19 (`d3dcb78`) |
| ANO-089 | 0.4.0 | Relecture, lab, revue | Blocage d'usage (P1) | Détail énergie en erreur 500 quand l'énergie est connue sans aucune tranche ni aucun jour à tracer : premières minutes après l'activation, collecte manquée à minuit (§11.4), prise en échec un relevé sur deux. Total gardé, graphique remplacé par un message | — | #20 (`aeec426`) |
| ANO-090 | 0.4.0 | Relecture, revue | Défaut mineur (P3) | `GET /api/energy` hors contrat : dates en `+00:00` au lieu de `Z` (§14.2), erreurs sans corps Problem Details ni code métier (§14.3), réponse sans `no-store` | — | #20 (`aeec426`) |
| ANO-091 | 0.4.0 | Lab | Défaut mineur (P3) | Premières minutes de collecte : le détail 24 h annonçait des relevés « trop interrompus », puis une couverture de « 0 % » à côté d'une courbe | — | #20 (`aeec426`) |
| ANO-092 | 0.4.0 | Revue | Défaut mineur (P3) | Mesure périmée : le dernier trou finissait dans le futur (« de 11:55 à 12:05 » à 12:02) | — | #20 (`aeec426`) |
| ANO-093 | 0.4.0 | Revue | Défaut mineur (P3) | Source tout juste désactivée : « Collecte désactivée » et une puissance actuelle affichées ensemble pendant 125 s au plus | — | #20 (`aeec426`) |
| ANO-094 | 0.4.0 | Revue | Défaut mineur (P3) | Détail 24 h sans alternative tabulaire (REQ-ACC05) : « Valeurs du graphique » ne listait que les trous | — | #20 (`aeec426`) |
| ANO-095 | 0.4.0 | Revue | Défaut mineur (P3) | Jour à relevés sans énergie attribuable affiché « pas de relevé » au lieu de non mesuré (§11.4) ; part du total rattachée à aucun jour non expliquée | — | #20 (`aeec426`) |
| ANO-096 | 0.4.0 | Revue | Défaut mineur (P3) | Contraste forcé : barre partielle affichée pleine (ordre des règles) et pastilles de légende invisibles | — | #20 (`aeec426`) |
| ANO-097 | 0.4.0 | Revue | Défaut mineur (P3) | Tests en deçà : tracé SVG non vérifié (trous tracés à zéro et parts estimées absentes non détectés), assertion redondante ; références de la spec fausses dans trois commentaires | — | #20 (`aeec426`) |
| ANO-098 | 0.4.0 | Navigateur (vérification visuelle) | Défaut mineur (P3) | Axe des jours sur écran étroit : sur 30 jours, dates calées sur le bord gauche de colonnes de 8 px (décalées d'un jour et demi), chevauchées à 320 px, la dernière hors de la carte ; sur 7 jours, « mar.mer. » accolés à 320 px | — | #20 (`99bd52f`) |
| ANO-099 | 0.4.0 | Navigateur (vérification visuelle) | Défaut mineur (P3) | Pic d'une tranche en cours présenté « moyenne sur 5 min, de 00:00 à 00:02 » | — | #20 (`99bd52f`) |
| ANO-100 | 0.4.0 | Navigateur (vérification visuelle) | Défaut mineur (P3) | Tranche relevée isolée entre deux trous invisible sur mobile : segment de 0,7 px sans extrémités | — | #20 (`99bd52f`) |
| ANO-101 | 0.4.0 | Revue | Défaut mineur (P3) | Preuves inexactes : continuité de l'intervalle qui enjambe un relevé en échec (ARB-R41, avant commit), preuve de lisibilité mobile rangée sous REC23, REC25 absent du suivi, registre des arbitrages hors ordre (ARB-R40 avant ARB-R39) | — | #20 (`99bd52f`) |
| ANO-102 | 0.4.0 | Revue | Sécurité (P1) | Kiosque ouvert dans le navigateur de l'administrateur : son actualisation toutes les 15 s repoussait l'inactivité de la session administrateur, qui ne tombait plus qu'à la limite de 12 h (DEC03 contourné) ; fiche ci-dessous | — | #21 (`7d85cb4`) |
| ANO-103 | 0.4.0 | Revue | Dégradation (P2) | Vue d'ensemble : les blocs « Services » et énergie, dont l'âge des relevés change à chaque passage, étaient remplacés toutes les 15 s ; le focus remis sur la copie du lien était réannoncé par le lecteur d'écran, la sélection perdue (REQ-U03, §16) | — | #21 (`7d85cb4`) |
| ANO-104 | 0.4.0 | Revue | Défaut mineur (P3) | Actualisation sans délai maximal : un proxy qui accepte la connexion sans répondre figeait l'actualisation, toujours affichée « automatique » | — | #21 (`7d85cb4`) |
| ANO-105 | 0.4.0 | Revue | Défaut mineur (P3) | Tests en deçà : « 1 incident actif » satisfait par le seul attribut d'annonce ; absences du kiosque non discriminantes sans incident actif (la synthèse administrateur ne montrait pas non plus la sonde) ; smoke « 0 localhost » vrai par construction dans le JSON | — | #21 (`7d85cb4`) |
| ANO-106 | 0.4.0 | Revue | Défaut mineur (P3) | État de l'actualisation en 16 px au lieu de 13 px : règle `.page-head p` plus spécifique | — | #21 (`7d85cb4`) |
| ANO-107 | 0.4.0 | Revue | Défaut mineur (P3) | Commentaire de la période d'actualisation inexact (§16 cité à tort) ; ligne d'en-tête des deux synthèses et extraction du jeton du smoke dupliquées | — | #21 (`7d85cb4`) |
| ANO-108 | 0.4.0 | Revue | Dégradation (P2) | Page hors ligne : rien ne réessayait, un écran sans personne (kiosque redémarré avant le réseau) restait « injoignable » ; « Réessayer » et la marque menaient à `/`, donc le kiosque à la connexion administrateur, et l'adresse demandée était perdue | — | #22 (`2314541`) |
| ANO-109 | 0.4.0 | Revue | Défaut mineur (P3) | Installation du service worker par le cache HTTP du navigateur : une page hors ligne modifiée pouvait être recopiée dans sa version périmée, jamais rafraîchie ensuite | — | #22 (`2314541`) |
| ANO-110 | 0.4.0 | Revue | Défaut mineur (P3) | Nom du cache à changer à la main quand la page hors ligne change, sans contrôle : un oubli gardait l'ancienne page indéfiniment | — | #22 (`2314541`) |
| ANO-111 | 0.4.0 | Revue | Défaut mineur (P3) | Tests du service worker contournables : une écriture en cache sous un autre nom ou dans la branche des navigations, ou une synchronisation écrite autrement, restait verte | — | #22 (`2314541`) |
| ANO-112 | 0.4.0 | Revue | Défaut mineur (P3) | Page hors ligne sans lien d'évitement et animée quel que soit le réglage de mouvement (REQ-ACC07), contrairement à ce qu'affirmait l'échantillon RGAA | — | #22 (`2314541`) |
| ANO-113 | 0.4.0 | Revue | Défaut mineur (P3) | Preuves inexactes ou incomplètes : installabilité et HTTPS affirmés sans contrôle, acceptation du certificat par Edge non décrite, captures dites relues par un humain, édition de service absente de l'échantillon, critère 3.3 présenté comme ciblé par la spec, écran du kiosque omis du journal des versions, contrôle PWA absent de l'en-tête du smoke | — | #22 (`2314541`) |
| ANO-114 | 0.4.0 | Relecture | Défaut mineur (P3) | Preuve inexacte : REC25 annonçait cinq fichiers en cache, six depuis l'ajout du script de la page hors ligne (ANO-108) | #22 (`7dc5b2f`) | #23 (`4b17b91`) |
| ANO-115 | Non publié | Test | Défaut mineur (P3) | Contrôle du certificat du lab en échec sous Windows : Schannel, pile TLS du curl de Git Bash, exige une liste de révocation que l'autorité locale ne publie pas (curl, code 60) ; `--ssl-no-revoke`, sans effet avec OpenSSL, et contre-épreuve par une autre autorité refusée | — | #24 (`c00cac0`) |
| ANO-116 | Non publié | Revue | Sécurité (P1) | Guide : la règle de pare-feu « sous-réseau local, profil privé » présentée comme la limite d'exposition, alors que la règle « Docker Desktop Backend » laisse tout entrer en profil public : lab ouvert à tout le Wi-Fi d'un réseau public | — | #24 (`c00cac0`) |
| ANO-117 | Non publié | Revue | Défaut mineur (P3) | Guide : fermeture mêlant la session administrateur (règle de pare-feu) et celle de `docker compose` (variable) ; dans l'une, accès refusé, dans l'autre, variable gardée qui rouvre le lab au prochain `up` | — | #24 (`c00cac0`) |
| ANO-118 | Non publié | Revue | Défaut mineur (P3) | Preuves incohérentes : REC25 attendait encore le téléphone « via le VPN », l'écart du Wi-Fi annoncé par le guide n'était pas dans la recette, REC32 citée sans mise à jour | — | #24 (`c00cac0`) |
| ANO-119 | Non publié | Revue | Défaut mineur (P3) | `deploy/lab-check.sh` lancé avec `HOMEOPS_LAB_ADDRESS` encore définie : proxy recréé sur la seule adresse du réseau local, contrôles par la boucle locale en échec | — | #24 (`c00cac0`) |
| ANO-120 | Non publié | Revue | Défaut mineur (P3) | Accord de l'utilisateur pour télécharger l'image `tailscale/tailscale` non consigné, alors que la CI la tire dès le premier push (règle des téléchargements) | — | #25 (`c57fe87`) |
| ANO-121 | Non publié | Revue | Défaut mineur (P3) | Recette depuis l'iPhone (guide §8) incomplète pour REC25 : ni page masquée, ni thème choisi avant connexion (local, sans écriture serveur) distingué du thème persisté de l'administrateur | — | #25 (`c57fe87`) |
| ANO-122 | Non publié | Revue | Défaut mineur (P3) | Guide et preuves inexacts : certificat dit `*.ts.net` (Tailscale certifie le seul nom du nœud), smoke dit vérifier toutes les règles de l'accès distant, NordVPN dit sans effet sans essai, `ts_authkey` absente du tableau des secrets alors que le script « crée ceux qui manquent » | — | #25 (`c57fe87`) |
| ANO-123 | Non publié | Revue | Défaut mineur (P3) | Smoke : conteneur tailscale démarré, `vpn-check` réclame la même adresse fixe et le premier contrôle échoue sans explication (valeur vide) | — | #25 (`c57fe87`) |
| ANO-124 | 0.4.0 | Recette (iPhone) | Dégradation (P2) | App installée sur l'iPhone : formulaire envoyé hors réseau (confirmation d'un redémarrage, Tailscale coupé), page d'erreur de Safari sans bouton pour recharger, app à fermer ; le service worker ne prenait que les navigations en lecture. Aucune commande partie (vérifié en base) | #22 (`7dc5b2f`) | #25 (`c726f83`) |
| ANO-125 | Non publié | Revue | Dégradation (P2) | Correctif d'ANO-124 : page réaffichée après un refus à l'adresse d'un formulaire réservée au POST (intervention, association Docker, note d'incident, sonde, mot de passe, réglages) ; un formulaire suivant envoyé hors réseau y ramenait, et sa relecture au retour du réseau donnait un 405 sans contenu : app de nouveau bloquée | — | #25 (`c726f83`) |
| ANO-126 | Non publié | Revue | Défaut mineur (P3) | `PwaTests` restait vert avec le filtre des lectures remonté en tête du service worker (état d'ANO-124) ; référent d'une autre origine suivi ; preuve de REC25 surévaluée (le test lit le service worker, n'envoie aucun formulaire) ; commentaire ambigu | — | #25 (`c726f83`) |
| ANO-127 | Non publié | Revue | Dégradation (P2) | Guide §9, étape 3 : image de sauvegarde ni construite (profil `ops` absent) ni essayée ; `tag-release.ps1` figeait les images `:lab` du moment, même plus récentes que celles du lab essayé (constaté : Web du lab sur une image antérieure à `homeops-web:lab`). L'image déployée pouvait ne pas être celle essayée (REQ-DEP01) | — | #31 (`1288414`) |
| ANO-128 | Non publié | Revue | Dégradation (P2) | Réel lancé depuis l'arbre de travail du dépôt : un changement de branche modifiait son fichier Compose et son Caddyfile au démarrage suivant, sans rapport avec ses images figées | — | #31 (`1288414`) |
| ANO-129 | Non publié | Revue | Sécurité (P1) | Lab (`localhost:8443`) et réel (`localhost:9443`) sous le même nom : le navigateur leur envoie les mêmes cookies `__Host-HomeOps-*`, si bien que le lab, qui fait tourner des branches en essai, reçoit la session du réel ; fiche | — | #31 (`1288414`) |
| ANO-130 | Non publié | Revue | Intégrité des données (P1) | Guide §9 : `down -v` dit réparable par une sauvegarde, alors que l'archive ne contient ni le journal du connecteur, ni l'état du nœud Tailscale, ni l'autorité locale du proxy ; restauration du §4 écrite pour le seul lab (clé privée sous `deploy/secrets/`) ; fiche | — | #31 (`1288414`) |
| ANO-131 | Non publié | Revue | Sécurité (P1) | Secrets d'essai du réel, dont la clé privée de sauvegarde sans phrase de passe, gardés par `new-secrets.ps1 -Real` et donc repris par un réel installé dans le même dépôt : clé privée sur l'hôte, à côté des archives ; fiche | — | #31 (`1288414`) |
| ANO-132 | Non publié | Revue | Intégrité des données (P1) | `HOMEOPS_BACKUP_DIR` exportée dans une session menait aussi les archives du lab sur le disque du réel, où leur rotation effaçait celles du réel ; `COMPOSE_PROJECT_NAME` remplaçait le nom des deux projets, scripts de contrôle compris ; fiche | — | #31 (`1288414`) |
| ANO-133 | Non publié | Revue | Défaut mineur (P3) | `real-check.sh` : contrôle de la sauvegarde vert sans nom d'archive (`test -s` sur le dossier) | — | #31 (`1288414`) |
| ANO-134 | Non publié | Revue | Défaut mineur (P3) | `.env.example` : adresse publique d'exemple (`https://homeops.<tailnet>.ts.net`), invalide telle quelle, refusée au démarrage du Web et du worker | — | #31 (`1288414`) |
| ANO-135 | Non publié | Revue | Dégradation (P2) | Tâche planifiée de sauvegarde muette en échec : `docker` cherché dans le chemin de la tâche, exécution manquée (PC éteint à 3 h) jamais rattrapée, résultat jamais contrôlé | — | #31 (`1288414`) |
| ANO-136 | Non publié | Navigateur | Dégradation (P2) | Design Organique : interrupteur coché illisible dans le thème sombre, pastille blanche sur l'accent presque blanc (1,18:1, WCAG 1.4.11) ; pastille à la couleur d'encre de l'accent, `HighlightText` en contraste forcé | — | design Organique |
| ANO-137 | Non publié | Navigateur | Défaut mineur (P3) | Design Organique : pouls des services, réussites et échecs confondus dans le thème rouge (barres rouges sur rouge) ; noms coupés en plein mot dans la liste à 320 px. Réussites en teinte neutre dans ce thème ; barres de la liste masquées sous 420 px, gardées dans les cartes et la fiche | — | #32 |
| ANO-138 | Non publié | Revue | Dégradation (P2) | Design Organique : le pouls lisait tous les résultats des 24 h de chaque sonde avant d'en garder 30 (8 sondes à 30 s : près de 23 000 lignes par actualisation de 15 s) et comptait les sondes TLS, hors disponibilité. Jointure latérale limitée à 30 lignes par sonde, sondes TLS exclues ; pouls absent de `/api/kiosk`, qui ne l'expose pas | — | #32 |
| ANO-139 | Non publié | Revue | Dégradation (P2) | Design Organique : en orbite, le motif et la fraîcheur du service étaient masqués (REQ-I09) et un avertissement de certificat débordait de la bulle. Motif sur trois lignes au plus et âge visibles dans la bulle, vignette décorative retirée ; grille dès qu'un service porte un mode ou un avertissement de certificat ; badges longs repliés dans les cartes | — | #32 |
| ANO-140 | Non publié | Revue | Défaut mineur (P3) | Design Organique : contrôle non concluant de même forme qu'une réussite ; graphique sans valeurs accessibles (REQ-ACC05) ; fusion des sondes non testée ; contrastes de l'interrupteur de REC32 mesurés pendant la transition. Non concluant en tiret flottant ; tableau des valeurs (heure, durée, issue) sous le graphique de la fiche ; test de fusion et d'exclusion TLS ; contrastes remesurés sans transition | — | #32 |
| ANO-141 | Non publié | Essai | Défaut mineur (P3) | Jeu de charge : la durée côté client comptait l'échauffement et la poignée TLS (médiane 240 ms pour 18 ms côté serveur). Fenêtre mesurée seule, durée hors poignée TLS | — | #37 |
| ANO-142 | Non publié | Revue | Défaut majeur (P2) | Jeu de charge : REQ-PERF01 calculé sur les seules réponses 200, une synthèse en erreur ou trop lente restait verte. Erreurs comptées côté serveur et côté client, verdict sans erreur exigé | — | #37 |
| ANO-143 | Non publié | Revue | Défaut majeur (P2) | Jeu de charge : latences contrôlées jamais vérifiées, une cible absente (404 immédiat) aurait vidé la charge de REQ-PERF02 sans le faire échouer ; un contrôle bloqué sortait du p95. Chaque sonde vérifiée (PASS à sa latence, délai dépassé au-delà de 5 s), sondes muettes comptées, les deux exigées au verdict ; médiane tolérée 10 ms sous la latence demandée (horloges distinctes, 3 999 ms mesurées pour 4 000 à l'essai) | — | #37 |
| ANO-144 | Non publié | Revue | Défaut mineur (P3) | Jeu de charge : graine moins fidèle que la production (résultats groupés par sonde, table nettoyée, auteur de connexion, cible TCP sans port, statut HTTP absent) ; arrêt de l'essai sur un échec ponctuel de `docker stats`, clients non arrêtés à l'interruption (premier correctif : `kill` sans tâche faisait échouer le piège sous `set -e`, projet laissé en place, vu à l'essai) ; mémoire jugée au seul repos ; preuves inexactes (pannes, version du moteur, rythme des clients, RAM et profil mémoire non consignés). Corrigés | — | #37 |
| ANO-145 | Non publié | Essai | Défaut mineur (P3) | Contrôle de migration : l'empreinte du schéma par `pg_dump` changeait à chaque export (clé `\restrict` aléatoire depuis PostgreSQL 17.6), « schéma intact » aurait toujours échoué ; clé fixée (`--restrict-key`). Premier essai sur la mauvaise table d'historique (schéma `migrations`, colonnes en snake_case) | — | L5.4 |
| ANO-146 | Non publié | Revue | Défaut mineur (P3) | Contrôle de migration : le Web, le worker et le proxy étaient arrêtés par le script avant la migration en échec, ce qui prouvait l'arrêt du script et non celui de Compose ; le guide affirmait le proxy arrêté, alors qu'il reste en place. Cas joué comme une mise à jour (images recréées sans arrêt), Web et worker vérifiés non relancés (vu à l'essai : « Created »), guide corrigé | — | L5.4 |
| ANO-147 | Non publié | Revue | Défaut mineur (P3) | Contrôle de migration : un contrôle en échec laissait l'historique faussé (migration future inscrite ou dernière désinscrite), lab inutilisable sans correction manuelle de la base et relance partie de travers. Historique remis et pile relancée à la sortie en échec ; dernière migration lue hors migration future | — | L5.4 |
| ANO-148 | Non publié | Revue | Défaut mineur (P3) | Guide, commentaire et ARB-R60 : « chaque migration tient dans une transaction », inexact depuis EF Core 9 (une seule transaction pour les migrations en attente). Formulation corrigée | — | L5.4 |
| ANO-149 | Non publié | Revue | Défaut mineur (P3) | Contrôle de migration : la readiness en échec se déduisait aussi du heartbeat absent, faux vert possible si le Web ne vérifiait plus le schéma ; reprise du worker non vérifiée. Cause journalisée par le Web, heartbeat `STOPPING` en base et reprise des interventions exigés ; attente des deux journaux du worker (course) | — | L5.4 |
| ANO-150 | Non publié | Revue | Défaut mineur (P3) | Contrôle de migration : échec de `migrate` admis quelle qu'en soit la cause (authentification, connexion), sans rien prouver du retour arrière. Erreur 42P07 exigée, hypothèse de la preuve écrite en commentaire ; étiquette REQ-DEP03 corrigée en REQ-DEP04 | — | L5.4 |
| ANO-151 | Non publié | Revue | Défaut mineur (P3) | Preuves : REC31 passée au vert sans citer « API incompatible » (spec §20.2) ; affirmations plus larges que les contrôles (heartbeat et interventions « rétablis », cas « sans migration » dit joué). Test du connecteur cité, formulations ramenées aux contrôles | — | L5.4 |
| ANO-152 | Non publié | Essai de l'utilisateur (PC) | Défaut mineur (P3) | Vue d'ensemble en orbite (≥ 1200 px) : vignettes Disponibles, Indisponibles et Inconnus étalées sous la carte Énergie et l'orbite, décalées à droite du cœur. Placées dans la colonne de l'orbite, 560 px au plus, centrées (centres du cœur et des vignettes égaux à 1280, 1440, 1600 et 1920 px) | `77c94a2` | L5 Retouches visuelles |
| ANO-153 | Non publié | Essai de l'utilisateur (iPhone) | Défaut mineur (P3) | Incidents, téléphone : champs « Du » et « Au » sur deux demi-colonnes à 10 px d'écart, trop serrés, « Au » débordant à droite (largeur minimale du sélecteur de date de Safari). Filtres sur une colonne sous 720 px, écart de 12 px | `77c94a2` | L5 Retouches visuelles |
| ANO-154 | Non publié | Essai de l'utilisateur (iPhone) | Défaut mineur (P3) | Correctif d'ANO-153 : champs « Du » et « Au » pleine largeur, date centrée par Safari dans un champ démesuré. Sous 720 px, champs de date de 12 em (168 px), valeur calée à gauche (`::-webkit-date-and-time-value`) | `e17d78c` | L5 Champs de date |
| ANO-155 | Non publié | Test automatisé (REC28) | Dégradation (P2) | Caractère nul dans un texte reçu (constaté sur la recherche de services) : refusé par PostgreSQL, erreur 500. Filtre global, 400 avant toute action | `1348ce5` | L5 Sécurité |
| ANO-156 | Non publié | Test automatisé (REC28) | Sécurité (P1) | Changement de mot de passe : échecs, verrouillage et refus d'un compte verrouillé absents de l'audit (REQ-SEC06). Fiche ci-dessous | `1348ce5` | L5 Sécurité |
| ANO-157 | Non publié | Test automatisé (REC28) | Sécurité (P1) | Corps d'une requête limité à 30 Mo (défaut de Kestrel) au lieu des 64 Kio de la spec §14.2. Fiche ci-dessous | `1348ce5` | L5 Sécurité |
| ANO-158 | Non publié | Test automatisé (REC28) | Dégradation (P2) | Erreurs sans format : `/api` sans Problem Details (REQ-API01), page vide et sans référence sur une exception, 500 au lieu de 503 base injoignable. Écrivain unique (`Errors`), référence journalisée | `1348ce5` | L5 Sécurité |
| ANO-159 | Non publié | Test automatisé (REC28) | Sécurité (P1) | Page `/kiosk` sans `Cache-Control` : réponse d'une session conservable par le navigateur. Fiche ci-dessous | `1348ce5` | L5 Sécurité |
| ANO-160 | Non publié | CI | Défaut majeur (P2) | Smoke du lab, recherche de secrets : arrêt sans message, `ts_authkey` facultatif lu comme présent ; ni restauration ni migration jouées ensuite. Fichiers présents seulement | `2740202` | L5 Sécurité |
| ANO-161 | Non publié | Revue | Défaut mineur (P3) | Page d'erreur sans `Content-Type` : accents illisibles dans le navigateur. `text/plain; charset=utf-8` | `2740202` | L5 Sécurité |
| ANO-162 | Non publié | Revue | Défaut mineur (P3) | HSTS absent des réponses 500 et 503, la remise à zéro de la réponse l'effaçait. Reposé par le traitement d'erreur | `2740202` | L5 Sécurité |
| ANO-163 | Non publié | Revue | Défaut mineur (P3) | 503 « base indisponible » aussi pour un interblocage ou un conflit, sur une base qui répond. Seulement connexion perdue, serveur arrêté ou saturé | `2740202` | L5 Sécurité |
| ANO-164 | Non publié | Revue | Défaut majeur (P2) | Campagne REC28 trop indulgente : 503 compté comme un succès, worker absent qui arrêtait les envois, mot de passe de la prise jamais enregistré ni cherché en hexadécimal, empreinte d'une écriture refusée non cherchée, refus CSRF confondu avec celui du formulaire, filtres d'adresse non lus, type de champ inconnu ignoré. Contrôles durcis | `2740202` | L5 Sécurité |
| ANO-165 | Non publié | Revue | Défaut majeur (P2) | Recherche de secrets du lab : source vide ou en échec comptée comme saine, image des sauvegardes oubliée, conteneur laissé après un échec ; sous Git Bash, formulaire de 70 000 octets trop long pour la ligne de commande. Contrôles durcis | `2740202` | L5 Sécurité |
| ANO-166 | Non publié | Revue | Défaut mineur (P3) | Preuves et commentaire plus larges que les contrôles (64 Kio et plus long formulaire, REQ-SEC03, REQ-API01, REQ-API02). Précisés ; limites ajoutées | `2740202` | L5 Sécurité |
| ANO-167 | 0.4.0 | Contrôle automatisé (REC34) | Défaut mineur (P3) | Suivi d'une intervention interrogé toutes les 2 s onglet masqué, sonde de la page hors ligne de même (REQ-ECO02). Suspendus | `c9cdbe0` | #43 |
| ANO-168 | 0.4.0 | Revue | Dégradation (P2) | Audit jamais purgé (90 jours, spec §13.3), ni les sessions expirées : base sans borne (REQ-ECO03, REQ-B02). Purge quotidienne ; test rouge avant correctif | `d0b2f96` | #43 |
| ANO-169 | 0.4.0 | Contrôle automatisé (REC34) | Défaut mineur (P3) | Pages, styles et scripts servis sans compression par le proxy. `encode` | `204584c` | #43 |
| ANO-170 | Non publié | Revue | Défaut majeur (P2) | Contrôle REC34 trop indulgent ou instable : latence de 4G sous-estimée, service worker hors de la bride et dans les requêtes comptées, attentes sans délai ; jeu de charge sans compression. Corrigés, mesures refaites | `7758395` | #43 |
| ANO-171 | Non publié | CI | Défaut mineur (P3) | Première navigation refusée par Chrome qui finit de démarrer (`ERR_CERT_VERIFIER_CHANGED`). Reprise de ce seul cas | `7758395` | #43 |
| ANO-172 | Non publié | Contrôle automatisé (REC34) | Défaut mineur (P3) | Une fois, vue d'ensemble ouverte 40 s sans s'actualiser, puis aussitôt au retour de l'onglet. Trace d'un onglet masqué dès l'ouverture, non prouvé ; 0 cas sur 30 essais dédiés. Seuil inchangé ; le contrôle exige désormais l'onglet visible et affiche l'état de la page en échec | `7758395` | ouverte |
| ANO-173 | Non publié | Revue | Défaut mineur (P3) | Purge de l'audit : profil « — » si la connexion précédente a plus de 90 jours, comme s'il n'y en avait jamais eu. Libellé « aucune autre depuis 90 jours » | `827e559` | #43 |
| ANO-174 | Non publié | Revue | Défaut mineur (P3) | Jeu de charge : relevé de collecte illisible, arrêt avant les verdicts | `7758395` | #43 |
| ANO-175 | Non publié | Recette (REC35) | Défaut mineur (P3) | Heartbeat externe : premier tour lancé au démarrage, avant que le Web soit prêt, journalisé en erreur à chaque redémarrage. Premier signal après une période ; test `The_first_signal_waits_one_period`, rouge sur l'ancien code | `f5644db` | #44 |
| ANO-176 | Non publié | Revue | Défaut majeur (P2) | Guide §10 : un seul contrôle pour le lab et le réel ; un lab allumé aurait gardé vert le contrôle d'un réel en panne, sans alerte. Un contrôle par déploiement, pause du contrôle du lab éteint | `4d5c292` | #44 |
| ANO-177 | Non publié | Revue | Défaut majeur (P2) | Mise à jour d'un réel installé avant cette version : secret `heartbeat_url` absent, `docker compose up` en échec. `new-secrets.ps1 -Real` ajouté à la procédure et au CHANGELOG | `4d5c292` | #44 |
| ANO-178 | Non publié | Revue | Défaut mineur (P3) | Contrôle de fuite du lab sans `heartbeat_url` ; guide §10 : worker non recréé après changement d'adresse, presse-papiers non vidé, renvois périmés au §9 et dans l'introduction | `4d5c292` | #44 |
| ANO-179 | Non publié | Revue | Défaut mineur (P3) | Preuves REC35 : état « atteint » hors légende (« partiel »), entrée du CHANGELOG sous « Correctifs », heure du courriel annoncée pour chaque essai mais relevée pour la coupure seule | `4d5c292` | #44 |
| ANO-180 | Non publié | Exploitation (fin de la session REC35) | Défaut mineur (P3) | Guide §10 muet sur l'ordre de fin de session : contrôle « HomeOps lab » mis en pause avant l'arrêt du lab, un dernier signal du worker l'a réactivé, alerte reçue le 2026-12-11 à 23 h 53. Ordre écrit : arrêter le lab, mettre le contrôle en pause, éteindre Docker | `96e7182` | #45 |
| ANO-181 | Non publié | Revue | Défaut mineur (P3) | Service suspendu depuis plus de 30 jours : son dernier résultat purgé, l'état passait de « Données périmées » à « En attente d'une observation » et ses sondes affichaient « première observation à venir ». État établi sans résultat jugé périmé ; « surveillance suspendue ». Tests rouges sans le correctif | `67e5260` | #45 |
| ANO-182 | Non publié | CI (PR #45) | Défaut mineur (P3) | Test du connecteur `A_missing_operation_comes_with_the_creation_date_of_the_journal_kept_across_restarts` : connexion refusée par le connecteur de test tout juste démarré, une fois sous Linux, sur une PR qui ne touche pas au connecteur ; jamais vu auparavant en CI ni en local. Job relancé, test inchangé, cause non établie : à surveiller | — | ouverte |
| ANO-183 | Non publié | Revue | Intégrité des données (P1) | Journal du connecteur archivé trop tôt : une intervention de la base sauvegardée, reçue par le connecteur après la copie (jusqu'à 3 min après sa demande), manquait au journal restauré et aurait été close « non reçue » alors qu'exécutée. Fiche ci-dessous | `454348e` | #46 |
| ANO-184 | Non publié | Revue | Défaut mineur (P3) | REC29 : copie en échec avalée sans trace, sauvegarde muette sur un journal sans copie, test qui ne prouvait pas la copie avant l'appel à Docker, copie non écrite sur disque avant renommage ; guide : journal dit absent des archives, hôte neuf démarré en entier avant restauration ; preuves : RPO réduit à l'écart sauvegarde-perte, recette verte avant la CI | `454348e` | #46 |
| ANO-185 | Non publié | Essai sur clone vierge (REC36) | Défaut mineur (P3) | Documentation : étapes devinées ou fausses à l'essai d'installation depuis un clone vierge : cibles de sonde et prise simulée du lab non indiquées, liste du connecteur vide sans conteneur à autoriser, `--build` qui exige Internet, commandes `docker compose` sans fichier, nouveau mot de passe et page de connexion non décrits, adresse et nom de sonde obligatoires, version absente en lab, refus ordinaires sans ligne de journal | `e3b15c5` | #47 |
| ANO-186 | Non publié | Essai sur clone vierge (REC36) | Processus (P2) | Téléchargement sans accord : la construction des images (`up --build`) du clone vierge, sans cache, a relancé `dotnet restore --locked-mode`, vraisemblablement depuis nuget.org ; interrompue côté client, elle a fini en tâche de fond et réécrit `homeops-web:lab`, `homeops-worker:lab` et `homeops-connector:lab` depuis la branche. Paquets figés par les fichiers de verrouillage (versions et empreintes vérifiées par NuGet) ; signalé à l'utilisateur. Le brief de l'essai a sous-estimé le cache : un essai à blanc se lance désormais sans construction (`--no-build --pull never`) | — | #47 |
| ANO-187 | Non publié | Revue | Défaut mineur (P3) | REC36, guide d'exploitation §7 : levées de verrou, restauration et fin de récupération dites trouvables par la référence alors que leur `correlation_id` est vide ou porte l'archive ; « traceId » confondu avec le `TraceId` W3C des journaux ; journaux du connecteur dits écrits pour chaque issue ; dossier de lancement incohérent ; version du lab tirée de l'arbre courant ; test qui ne vérifiait pas le formateur de la console | `20881b4` | #47 |
| ANO-188 | Non publié | Essai sur clone vierge (REC36) | Défaut mineur (P3) | Documentation, second essai : intervalle par défaut d'une sonde TLS (un jour) dit pris dans Réglages et valeurs par défaut non données ; récupération du compte non dite interactive (sans terminal, saisie vide refusée) ; audit d'une action sans référence à l'écran (réussite, refus ordinaire) cherché seulement par la référence ; revue : bornes de l'intervalle TLS, issue `SUCCESS` écrite `Success`, heure UTC de l'audit | `42c5cf7`, `d65489d` | #49 |

## Fiches détaillées

### ANO-016

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-01, revue indépendante de la branche `l2/sondes` avant fusion |
| Environnement | Image du worker (Linux), essai dans un conteneur sans réseau ; poste Windows 11 pour les tests |
| Symptôme | Une sonde TLS ou HTTPS dont le certificat indique l'adresse de son émetteur (champ AIA) provoque un `GET` vers cette adresse, par exemple `127.0.0.1`, pourtant toujours refusée par la politique ; si l'adresse ne répond pas, la sonde dure 15 s au lieu des 2 s de son délai |
| Reproduction | Certificat feuille signé par une autorité absente du serveur, AIA vers un serveur local ; lancer la sonde ; compter les connexions reçues par ce serveur |
| Qualification | Sécurité (SSRF, spec §15.1) et dégradation (une des 5 places bloquée) ; P1, fusion suspendue |
| Cause | La construction de chaîne de .NET télécharge par défaut les certificats manquants et interroge la révocation, hors du chemin qui applique la politique réseau |
| Correctif | Politique de chaîne explicite : `DisableCertificateDownloads = true`, `RevocationMode = NoCheck` ; un serveur doit envoyer ses intermédiaires (documenté) |
| Non-régression | `ProbeRunnerTests.The_certificate_chain_policy_downloads_nothing` : aucune connexion avec la politique du worker. Un essai exploratoire, non conservé, a montré une connexion sans cette politique |
| Livraison | PR #7, commit de correction `09ff2e5`, fusion `d0b2f96`, CI verte ; version 0.2.0 |
| Statut | Corrigée et vérifiée |

### ANO-021

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-01, revue indépendante de la branche `l2/incidents` ; reproduit deux fois sur deux |
| Environnement | PostgreSQL 17.11 (Testcontainers), deux sessions concurrentes |
| Symptôme | `40P01 deadlock detected` : erreur 500 côté Web ; côté worker, la fin automatique d'une maintenance pouvait échouer et relancer l'ordonnancement |
| Reproduction | Session A : `SELECT … FROM probe … FOR UPDATE` (modification d'une sonde) ; session B : changement de mode du service ; A met à jour `probe_state` |
| Qualification | Intégrité et blocage d'usage ; P1 |
| Cause | Ordre des verrous inversé : le changement de mode écrivait `probe_state` avant `probe`, la modification d'une sonde verrouillait `probe` avant `probe_state` |
| Correctif | `ServiceModes.ChangeAsync` met à jour les sondes avant leur état ; ordre unique service → sonde → état → incident, documenté dans `Observations` |
| Non-régression | `ObservationTests.A_mode_change_waits_for_a_probe_edit_instead_of_deadlocking`, vérifié en échec (40P01) avec l'ancien ordre |
| Livraison | PR #9, commit de correction `a996611`, fusion `ccfebc1`, CI verte ; version 0.2.0 |
| Statut | Corrigée et vérifiée |

### ANO-027

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-02, revue indépendante de la branche `l2/notifications` ; reproduit par un test jetable |
| Environnement | Worker et faux relais SMTP local ; PostgreSQL 17.11 |
| Symptôme | L'administrateur reçoit « Incident ouvert » mais jamais « Rétabli » |
| Reproduction | Pendant la session SMTP du courriel d'ouverture (après `DATA`, avant l'accusé), l'incident se rétablit ; le rétablissement voit l'ouverture encore en attente et l'annule ; l'expéditeur écrit ensuite « envoyé » et écrase l'annulation |
| Qualification | Intégrité des alertes (§9 : ouverture envoyée ⇒ rétablissement éligible) ; P1 |
| Cause | Écriture concurrente sans verrou ni condition d'état sur la ligne de l'outbox |
| Correctif | L'expéditeur verrouille la ligne pendant toute la tentative et la relit ; le rétablissement lit les ouvertures avec `FOR UPDATE` et attend l'issue de l'envoi |
| Non-régression | `SmtpTests.A_recovery_during_the_opening_send_waits_for_it_and_still_announces_the_recovery`, vérifié en échec (ouverture annulée, pas de rétablissement) sans le verrou |
| Livraison | PR #10, commit de correction `f7e0be6`, fusion `64fdd43`, CI verte ; version 0.2.0 |
| Statut | Corrigée et vérifiée |

### ANO-033

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-03, revue indépendante de la branche `l3/connecteur` |
| Environnement | Connecteur Docker, journal SQLite (Microsoft.Data.Sqlite 10.0.15), faux moteur Docker des tests |
| Symptôme | Le second de deux envois simultanés d'une même opération recevait 409 `CONTAINER_BUSY` alors que le premier exécutait la commande |
| Reproduction | Deux `POST /v1/operations` de même `operation_id`, inspection ralentie de 300 ms : les deux demandes passent la relecture du journal avant l'écriture |
| Qualification | Intégrité ; P1 : le worker aurait consigné un refus pour une commande exécutée |
| Cause | L'insertion viole à la fois la clé primaire et l'index des opérations en cours ; SQLite peut signaler l'index d'abord, et seul le code de la clé primaire (1555) menait au rejeu |
| Correctif | `Journal.TryStart` relit le journal après toute violation de contrainte : identifiant connu, rejeu ; sinon, conteneur occupé |
| Non-régression | `ConnectorTests.Two_simultaneous_submissions_of_one_operation_execute_it_once`, vérifié en échec avec l'ancien code |
| Livraison | PR #13, commit `d837a30` ; version 0.3.0 |
| Statut | Corrigée et vérifiée |

### ANO-049

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-03, CI de la PR #14 (GitHub Actions, Ubuntu 24.04) : `AssociationTests.A_double_submit_associates_the_container_once` en échec, les deux envois répondus « associé » |
| Environnement | Web et PostgreSQL 17.11 (Testcontainers), worker simulé |
| Symptôme | Deux envois simultanés pour un service encore sans liaison : le second remplaçait la liaison que le premier venait de créer, révision 2, au lieu de répondre « déjà associé » |
| Reproduction | Première association enregistrée et non validée ; une seconde association du même service ne l'attend pas et lit l'état d'avant. Course rare : non reproduite en local, même avec 15 paires simultanées |
| Qualification | Intégrité ; P1 : la révision affichée ne protégeait plus d'un changement concurrent, une liaison pouvait être remplacée par un formulaire périmé |
| Cause | Le verrou `FOR UPDATE` portait sur les liaisons du service : sans liaison, aucune ligne verrouillée, et le contrôle de révision n'était plus atomique avec l'écriture (lecture avant la validation de l'autre transaction, désactivation après) |
| Correctif | La ligne du service, qui existe toujours, est verrouillée avant ses liaisons, dans l'association comme dans la suppression du service (même ordre, sans interblocage) ; MPD.md mis à jour |
| Non-régression | `AssociationTests.A_second_association_waits_for_the_first_even_without_a_link_to_lock`, déterministe, vérifié en échec avec l'ancien code ; test du double envoi porté à 5 services simultanés |
| Livraison | PR #14, commit `e5edf37` ; version 0.3.0 |
| Statut | Corrigée et vérifiée |

### ANO-058

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-03, contrôle des exigences de la spec mené avec la revue indépendante de la branche `l3/interventions` |
| Environnement | Web et PostgreSQL 17.11 (Testcontainers), worker simulé |
| Symptôme | Une commande refusée (non confirmée, sans protection, durée hors bornes, worker arrêté, liaison périmée, conteneur occupé, clé déjà servie) ne laissait aucun événement d'audit ; le passage en maintenance ou en suspension fait par un arrêt protégé n'apparaissait pas, alors qu'un changement manuel est audité ; le succès était rattaché au service, pas à l'intervention |
| Reproduction | Envoyer une commande refusée, puis lire `audit_event` : aucune ligne `docker.intervention` |
| Qualification | Sécurité (traçabilité, REQ-SEC06 : commandes et refus audités ; RM17) ; P1, fusion suspendue |
| Cause | Seule la mise en file réussie était auditée ; le changement de mode passait par `ServiceModes.ChangeAsync` sans l'audit que le contrôleur des modes ajoute |
| Correctif | Chaque refus audité `DENIED` sur le service ; `service.mode` audité dans la transaction de la mise en file quand l'arrêt change le mode, pas quand la protection en place est conservée ; succès rattaché à l'intervention |
| Non-régression | `InterventionTests` (Web) : refus comptés par service, changements de mode comptés, succès rattaché à l'intervention ; vérifiés en échec (5 tests sur 9) sans le correctif |
| Livraison | PR #15, commit `2764679` ; version 0.3.0 |
| Statut | Corrigée et vérifiée sur la branche |

### ANO-060

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-04, revue indépendante de la branche `l3/recuperation` |
| Environnement | Worker, connecteur et PostgreSQL 17.11 (tests) ; lab Compose |
| Symptôme | Le journal du connecteur supprimé ou recréé (volume perdu, `down -v` du lab), une opération absente était lue comme jamais reçue : `FAILED OPERATION_NOT_RECEIVED` pour une commande en cours, `FAILED RESTORED_NOT_SENT` au rapprochement après restauration, conteneur débloqué, alors que la commande avait pu être exécutée avant la perte. La spec demande l'issue UNKNOWN quand le rapprochement est impossible (§19.1) |
| Reproduction | Commande en cours, journal du connecteur recréé, puis relecture par le worker ou `end-recovery` : FAILED au lieu d'UNKNOWN |
| Qualification | Intégrité (historique des commandes faux, verrou du conteneur levé à tort) ; P1. Limite connue depuis L3.3 (ARB-R21), rendue systématique par l'exercice de restauration |
| Cause | La réponse « absente » du connecteur ne disait pas depuis quand le journal existait : rien ne distinguait un journal intact d'un journal recréé |
| Correctif | Le journal du connecteur garde sa date de création, renvoyée avec une opération absente (`journalSince`) ; le worker ne conclut à la non-réception que si le journal est antérieur à la demande, sinon UNKNOWN `JOURNAL_RESET`. L'exercice du lab conserve le journal de l'hôte piloté |
| Non-régression | `ConnectorTests.A_missing_operation_comes_with_the_creation_date…` ; worker : `InterventionTests.After_a_worker_stop_the_journal_decides…` (relecture) et `Ending_recovery_needs_an_operator…` (rapprochement), vérifiés en échec (2 tests sur 9) sans le correctif |
| Livraison | PR #16, commit `2fbcbb2` ; version 0.3.0 |
| Statut | Corrigée et vérifiée sur la branche |

### ANO-068

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-04, revue indépendante de la branche `l3/recuperation` |
| Environnement | Worker (procédure `end-recovery`) et PostgreSQL 17.11 (tests) |
| Symptôme | L'événement `recovery.end` n'avait pas d'`actor_id`, contrairement à `docker.lock_release` : la levée explicite exigée par REQ-OPS04 n'était attribuée à personne |
| Reproduction | `end-recovery`, puis lire `audit_event` : `actor_id` nul |
| Qualification | Sécurité (traçabilité, REQ-OPS04 et REQ-SEC06) ; P1, fusion suspendue |
| Cause | Seule la levée d'un verrou demandait l'opérateur |
| Correctif | `end-recovery` affiche le rapprochement, demande l'opérateur et n'écrit rien sans lui ; rapprochement, levée et audit avec l'opérateur dans une même transaction |
| Non-régression | `InterventionTests.During_recovery_nothing_is_sent…` (audit attribué à l'opérateur) et `Ending_recovery_needs_an_operator…` (rien d'écrit sans opérateur) ; smoke test du lab (`recovery.end` attribué) |
| Livraison | PR #16, commit `2fbcbb2` ; version 0.3.0 |
| Statut | Corrigée et vérifiée sur la branche |

### ANO-080

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-05, revue indépendante de la branche `l4/source-releves` |
| Environnement | Web (Réglages) et PostgreSQL 17.11 (tests) |
| Symptôme | Prise A, puis prise B, puis retour à A : A redevenait active et relevée, mais la page affichait B « désactivée ». Enregistrer le formulaire affiché s'appliquait à B : l'administrateur croyait le suivi désactivé alors que A restait relevée |
| Reproduction | Enregistrer A, B, puis A ; lire la page : B affichée ; désactiver : A toujours active |
| Qualification | Intégrité (configuration affichée et modifiée autre que la configuration appliquée) ; P1, fusion suspendue |
| Cause | La configuration affichée était la dernière configurée ; la réactivation de A et la désactivation de B portaient la même date, départagées par l'identifiant au profit de B |
| Correctif | La configuration affichée et verrouillée à l'enregistrement est la source active, sinon la dernière configurée (`Sources.Latest`) |
| Non-régression | `EnergySourceTests.Enabling_a_previous_plug_again_shows_it_and_keeps_it_active` ; Web : `EnergySettingsTests.Returning_to_a_previous_plug_shows_it_and_keeps_it_active` |
| Livraison | PR #19, commit `d3dcb78` ; version 0.4.0 |
| Statut | Corrigée et vérifiée sur la branche |

### ANO-081

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-05, revue indépendante de la branche `l4/source-releves` |
| Environnement | Worker (client Shelly), Web (Réglages), simulateur PM1 (tests) |
| Symptôme | Le relevé répondait au challenge Digest de tout appareil joint à l'adresse de la source, avant d'avoir vérifié son identité ; une adresse changée dans les Réglages recevait le mot de passe enregistré pour l'ancienne prise. Un appareil du réseau local pouvait ainsi recueillir un Digest du mot de passe et le soumettre à une attaque hors ligne |
| Reproduction | Autre prise à l'adresse de la source, ou nouvelle adresse enregistrée sans ressaisir le mot de passe : la requête reçue porte `Authorization: Digest` |
| Qualification | Sécurité (identifiants de la prise, §15.1) ; P1, fusion suspendue |
| Cause | Le Digest était calculé pour tout challenge reçu ; le mot de passe gardé ne dépendait pas de l'adresse |
| Correctif | Le Digest ne part que vers la prise attendue : realm égal à son identité (Shelly prend l'identifiant de l'appareil), identité vérifiée avant `PM1.GetStatus` ; sinon `IDENTITY_CHANGED` sans mot de passe. Une nouvelle adresse exige de ressaisir ou de retirer le mot de passe (400). Risque résiduel accepté : un appareil qui annonce l'identité attendue obtient encore un Digest, limite du Digest sur HTTP local (§11.2) |
| Non-régression | Worker : `EnergyTests.Another_plug_never_receives_the_password_nor_the_status_request`, `A_tested_plug_whose_realm_is_not_its_identity_never_receives_the_status_digest`, test du collecteur ; Web : `EnergySettingsTests.The_password_is_removed_and_a_new_address_never_receives_the_saved_one` |
| Livraison | PR #19, commit `d3dcb78` ; version 0.4.0 |
| Statut | Corrigée et vérifiée sur la branche |

### ANO-102

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-07, revue indépendante de la branche `l4/kiosque` |
| Environnement | Web (sessions, kiosque) et PostgreSQL 17.11 (tests) |
| Symptôme | Un navigateur qui porte à la fois le cookie administrateur et le cookie kiosque (exploitant qui contrôle l'écran du kiosque, poste mural où l'administrateur s'est connecté) : l'onglet kiosque interrogeait `GET /kiosk/summary` toutes les 15 s et repoussait l'inactivité de la session administrateur, qui ne tombait plus qu'à la limite absolue de 12 h |
| Reproduction | Connexion administrateur, activation du kiosque dans le même navigateur, `GET /kiosk/summary` 20 min plus tard : expiration administrateur à +50 min au lieu de +30 min |
| Qualification | Sécurité (expiration d'inactivité de la session administrateur, REQ-A05, DEC03) ; P1, fusion suspendue |
| Cause | L'authentification par défaut, celle de l'administrateur, s'exécute à chaque requête ; seules les routes marquées `[BackgroundRefresh]` ne comptent pas comme activité, et les routes interrogées du kiosque ne l'étaient pas |
| Correctif | `[BackgroundRefresh]` sur `GET /kiosk/summary` et `GET /api/kiosk` |
| Non-régression | `SessionTests.A_kiosk_refreshing_in_the_admin_browser_does_not_extend_the_admin_session`, vérifié en échec sans le correctif (09:50 au lieu de 09:30) |
| Livraison | PR #21, commit `7d85cb4` ; version 0.4.0 |
| Statut | Corrigée et vérifiée sur la branche |

### ANO-116

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-08, revue indépendante de la branche `lab/reseau-local` |
| Environnement | Poste Windows 11 du lab, Docker Desktop 29.4.0, Wi-Fi classé « Public » |
| Symptôme | Le guide limitait l'exposition du lab ouvert au réseau local par une règle « sous-réseau local, profil privé ». Or la règle « Docker Desktop Backend » autorise `com.docker.backend.exe`, qui publie le port, en entrée sur tous les ports en profil public : sur un réseau public, la règle du guide reste inactive et le lab est joignable par tout le Wi-Fi, ce que l'essai sur l'iPhone ferait passer pour la restriction attendue |
| Reproduction | `Get-NetFirewallApplicationFilter -Program '*com.docker.backend.exe' \| Get-NetFirewallRule` : deux règles « Docker Desktop Backend », profil Public, Allow ; `Get-NetConnectionProfile` : Wi-Fi en Public |
| Qualification | Sécurité (exposition du lab, ARB-R48) ; P1, fusion suspendue |
| Cause | L'exposition réelle est l'union des règles d'autorisation : celles de Docker Desktop n'étaient pas comptées ; l'essai par l'interface de WSL ne passait pas par le Wi-Fi |
| Correctif | Guide, §2 : jamais d'ouverture sur un réseau public, commande qui liste les règles de Docker Desktop, réseau de la maison passé en privé au besoin puis remis ; publication sur la seule adresse du poste, jamais `0.0.0.0` ; ARB-R48 corrigée |
| Non-régression | Procédure relue ; par défaut le lab reste publié sur la seule boucle locale (smoke test du lab) |
| Livraison | PR #24, commit `c00cac0` |
| Statut | Corrigée sur la branche |

### ANO-129

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-10, revue indépendante de la branche `l5/deploiement-reel` |
| Environnement | Poste Windows 11, Docker Desktop, lab et réel d'essai démarrés côte à côte |
| Symptôme | Les cookies ne sont pas isolés par port (RFC 6265, §8.5) : `__Host-HomeOps-Admin`, `__Host-HomeOps-Kiosk` et `__Host-HomeOps-Csrf`, posés par `https://localhost:9443` (réel), partent aussi vers `https://localhost:8443` (lab), et inversement. Le lab, qui fait tourner des branches en essai, reçoit la session d'administration du réel ; une connexion à l'un écrase les cookies de l'autre (déconnexion, jeton anti-falsification refusé) |
| Reproduction | Noms des cookies (`Sessions.cs`, `Program.cs`) ; proxy du réel publié sous le nom `localhost`, comme celui du lab |
| Qualification | Sécurité (un environnement d'essai reçoit les jetons du réel) ; P1, fusion suspendue |
| Cause | Le port distinct ne sépare pas les cookies, seul le nom d'hôte le fait |
| Correctif | Réel servi sous `https://homeops.localhost:9443` (`HOMEOPS_LOCAL_HOST`, Caddyfile commun) : autre hôte, autres cookies. Le nom `localhost` n'a pas de certificat sur le port du réel : la poignée de main TLS échoue. Guide §9, README (ARB-R55) |
| Non-régression | `deploy/real-check.sh`, en local et en CI : initialisation servie sous `homeops.localhost`, nom `localhost` refusé sur le port du réel |
| Livraison | PR #31, commit `1288414` |
| Statut | Corrigée sur la branche |

### ANO-130

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-10, revue indépendante de la branche `l5/deploiement-reel` |
| Environnement | Guide d'exploitation, §3, §4 et §9 |
| Symptôme | Le guide présentait `down -v` sur le réel comme réparable par une sauvegarde. L'archive ne contient que la base, les clés Data Protection et un manifeste : le journal du connecteur (rapprochement après restauration, sinon `JOURNAL_RESET`), l'état du nœud Tailscale et l'autorité locale du proxy seraient perdus. La restauration du §4 montait la clé privée depuis `deploy/secrets/`, chemin du lab, alors que celle du réel reste hors de l'hôte |
| Reproduction | Contenu de l'archive (`deploy/backup/homeops-backup.sh`) comparé aux volumes du projet `homeops` |
| Qualification | Intégrité des données (perte non restaurable en suivant le guide) ; P1, fusion suspendue |
| Cause | Formule reprise du lab, dont ces volumes sont jetables |
| Correctif | Guide §9 : jamais de `down -v` sur le réel, avec la liste de ce qu'aucune archive ne contient ; restauration propre au réel, qui ne supprime que le volume de la base, clé privée apportée sur un support amovible ; renvoi depuis le §4 |
| Non-régression | Commandes du guide jouées sur un réel d'essai, avec une clé d'essai sans phrase de passe : sauvegarde, volume de la base supprimé, restauration (mode de récupération posé), pile relancée saine |
| Livraison | PR #31, commit `1288414` |
| Statut | Corrigée sur la branche |

### ANO-131

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-10, revue indépendante de la branche `l5/deploiement-reel` |
| Environnement | Poste Windows 11, essai local de `deploy/real-check.sh` |
| Symptôme | L'essai du réel demande une clé de sauvegarde générée sur le poste, sans phrase de passe, dans `deploy/real/secrets/`. `new-secrets.ps1 -Real` gardait tout fichier existant : un réel installé ensuite dans le même dépôt reprenait ces secrets d'essai, dont la clé privée, posée sur l'hôte à côté des archives qu'elle déchiffre |
| Reproduction | Après l'essai, `deploy/real/secrets/backup_identity` présente ; `new-secrets.ps1 -Real` relancé ne signalait rien |
| Qualification | Sécurité (confidentialité des sauvegardes, spec §19.2) ; P1, fusion suspendue |
| Cause | Secrets d'essai et secrets du réel au même endroit, sans détection |
| Correctif | `new-secrets.ps1 -Real` refuse tant qu'une clé privée de sauvegarde est présente ; le réel tourne depuis un arbre de travail dédié, aux secrets neufs (ANO-128) ; secrets d'essai supprimés du poste |
| Non-régression | Refus constaté avec la clé d'essai présente ; CI : clé de test générée après `new-secrets.ps1 -Real` |
| Livraison | PR #31, commit `1288414` |
| Statut | Corrigée sur la branche |

### ANO-132

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-10, revue indépendante de la branche `l5/deploiement-reel` |
| Environnement | Lab et réel sur le même poste, variables de session PowerShell ou Git Bash |
| Symptôme | Le lab montait `${HOMEOPS_BACKUP_DIR:-./backups}` : la variable exportée dans une session y menait aussi ses archives, sur le disque du réel, et la rotation (sept archives gardées) y effaçait celles du réel. `COMPOSE_PROJECT_NAME`, prioritaire sur `name:`, remplaçait les noms `homeops` et `homeops-lab` : `lab-check.sh restore`, qui supprime conteneurs et volumes, pouvait viser le réel |
| Reproduction | Volume de `backup` dans `compose.lab.yaml`, rotation de `homeops-backup.sh`, `project=${COMPOSE_PROJECT_NAME:-homeops-lab}` dans `lab-check.sh` |
| Qualification | Intégrité des données (sauvegardes ou données du réel supprimées) ; P1, fusion suspendue |
| Cause | Paramètre du réel lu aussi par le lab ; nom de projet laissé à l'environnement |
| Correctif | Lab : archives toujours dans `deploy/backups` ; `lab-check.sh` refuse le projet `homeops` ; `real-check.sh` ignore les variables Compose de la session ; ligne de session du réel et tâche planifiée fixent le projet `homeops` |
| Non-régression | `COMPOSE_PROJECT_NAME=homeops bash deploy/lab-check.sh smoke` refusé avant toute action ; `real-check.sh` vert à côté du lab |
| Livraison | PR #31, commit `1288414` |
| Statut | Corrigée sur la branche |

### ANO-156

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-11, campagne REC28 (`SecurityTests`) |
| Environnement | `ProfileController.ChangePassword` |
| Symptôme | Cinq mots de passe actuels erronés verrouillent le compte sans aucune ligne d'audit |
| Reproduction | `Sensitive_operations_and_refusals_are_audited`, rouge : aucun `account.password` ni `auth.lockout` |
| Qualification | Sécurité (REQ-SEC06) ; P1 |
| Cause | Seule la réussite était auditée sur cette page ; la connexion, elle, l'était entièrement |
| Correctif | Échec, verrouillage et refus audités, comme à la connexion |
| Non-régression | Le même test, vert |
| Livraison | PR #42 |
| Statut | Corrigée sur la branche |

### ANO-157

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-11, campagne REC28 (`SecurityTests`) |
| Environnement | `Program.cs`, Kestrel |
| Symptôme | Un formulaire de 30 Mo est lu en entier |
| Reproduction | `A_request_body_is_limited_to_64_kib`, rouge : 30 000 000 octets |
| Qualification | Sécurité (consommation de mémoire par un visiteur) ; P1 |
| Cause | Limite de la spec jamais configurée |
| Correctif | `MaxRequestBodySize` à 64 Kio |
| Non-régression | Le même test, vert ; smoke du lab : formulaire de 70 000 octets refusé |
| Livraison | PR #42 |
| Statut | Corrigée sur la branche |

### ANO-159

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-11, campagne REC28 (`SecurityTests`) |
| Environnement | `GET /kiosk` |
| Symptôme | Réponse d'une session kiosque sans `Cache-Control` |
| Reproduction | `Every_page_escapes_hostile_data_and_carries_the_security_headers`, rouge sur `/kiosk` |
| Qualification | Sécurité (confidentialité sur un poste partagé) ; P1 |
| Cause | En-tête posé au cas par cas, ou par l'anti-CSRF sur les seules pages à formulaire |
| Correctif | `no-store` sur toute réponse hors ressources statiques |
| Non-régression | Le même test, vert sur toutes les pages |
| Livraison | PR #42 |
| Statut | Corrigée sur la branche |

### ANO-183

| Rubrique | Contenu |
|---|---|
| Détection | 2026-12-12, revue indépendante de la branche `l5/journal-connecteur` avant fusion, par lecture du code |
| Environnement | Image de sauvegarde (PostgreSQL 17.11), connecteur et worker du lab |
| Symptôme | Après une perte totale de l'hôte et la restauration de la base et du journal, `end-recovery` clôt `FAILED OPERATION_NOT_RECEIVED` (ou `RESTORED_NOT_SENT`) une intervention que le connecteur a exécutée ; l'utilisateur peut la relancer, d'où une seconde action |
| Reproduction | Intervention en file ou envoyée au moment de `pg_dump` ; le connecteur la reçoit après la lecture de la copie (file jusqu'à 2 min, vérification du conteneur avant l'écriture du journal jusqu'à 25 s) ; perte de l'hôte ; restauration de cette archive |
| Qualification | Intégrité des données (historique faux, double action possible) ; P1, fusion suspendue |
| Cause | La copie était prise juste après `pg_dump`, alors qu'une intervention de l'instantané peut encore être reçue jusqu'à 3 min après sa demande ; le journal restauré gardant sa date de création, son absence y vaut « non reçue » |
| Correctif | La sauvegarde attend, avant de prendre la copie, que la plus récente intervention ait plus de 3 min (`NotReceivedAfter`, ARB-R21) |
| Non-régression | `deploy/lab-check.sh restore` en CI : commande en file depuis quelques secondes à la sauvegarde, attente affichée, puis commande close `RESTORED_NOT_SENT` d'après le journal restauré ; `ConnectorTests.The_journal_copy_knows_an_operation_before_docker_runs_it` : la copie connaît l'opération avant l'appel à Docker, vérifié en échec sans la copie à l'écriture |
| Livraison | PR #46, commit de correction `454348e`, fusion `e0d4966`, CI verte (restauration du lab comprise) |
| Statut | Corrigée et vérifiée |
