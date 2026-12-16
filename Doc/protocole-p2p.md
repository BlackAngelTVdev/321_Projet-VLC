# Protocole pair-à-pair BitRuisseau

Version : **1** — 16 décembre 2026 (issues #12, #13 et #14, US4 à US6).

Ce document spécifie le protocole utilisé par BitRuisseau pour découvrir les
autres logiciels présents sur le réseau local. Il est versionné avec le code :
toute modification incompatible incrémente le numéro de version et se trouve
décrite dans la section 10.

## 1. Transport et port

- Protocole de transport : **UDP sur IPv4**, un datagramme par message.
- Port d'écoute et d'émission : **51821** (port affiché dans la maquette des
  paramètres, `Doc/maquettes/parametres.png`). Le port est fixe pour la version 1.
- Taille maximale d'un message : **1400 octets** (tient sous la MTU Ethernet
  sans fragmentation). Un datagramme plus grand est ignoré.
- Encodage : **JSON UTF-8**, un objet JSON par datagramme.
- Deux instances sur le même poste peuvent écouter le port 51821 en même temps :
  le socket active `SO_REUSEADDR` et les diffusions sont aussi envoyées en
  diffusion de boucle locale (voir section 4).

## 2. Format des messages

Chaque message est un objet JSON avec les champs suivants :

| Champ | Type | Obligatoire | Description |
| --- | --- | --- | --- |
| `protocol` | chaîne | oui | Toujours `bitruisseau-p2p`. |
| `version` | entier | oui | Version du protocole ; `1` pour cette spécification. |
| `type` | chaîne | oui | `announce`, `query`, `bye`, `catalog-request`, `catalog-response`, `file-request`, `file-response`, `chunk-request`, `chunk-response` ou `file-error`. |
| `id` | chaîne | oui | Identifiant de l'instance émettrice (UUID aléatoire généré au démarrage). |
| `name` | chaîne | oui | Nom affiché aux pairs (nom du poste par défaut). |
| `tracks` | entier | oui | Nombre de morceaux partagés ; lu pour `announce`, ignoré sinon. |

Exemple d'annonce :

```json
{
  "protocol": "bitruisseau-p2p",
  "version": 1,
  "type": "announce",
  "id": "4f2c9a71b3de4a1c9b0e7d2a6c8e1f30",
  "name": "Poste de Damien",
  "tracks": 128
}
```

### Types de messages

- **`announce`** : battement de cœur envoyé par diffusion toutes les 2 secondes.
  Il annonce l'identité, le nom et le nombre de morceaux partagés de l'émetteur.
  Le destinataire met à jour le pair (adresse source, nom, compteur, dernière
  date de réception) et le marque en ligne.
- **`query`** : interrogation envoyée en unicast à un pair saisi manuellement
  (IP:port). Le destinataire répond par un `announce` en unicast vers l'adresse
  source. Le champ `tracks` est ignoré.
- **`bye`** : message facultatif envoyé à la fermeture de l'application pour
  marquer le pair hors ligne immédiatement. Le destinataire garde la ligne du
  pair mais la passe hors ligne.
- **`catalog-request`** : demande paginée du catalogue d'un pair précis
  (section 6). Champs ajoutés : `target`, `requestId`, `offset`, `limit`.
- **`catalog-response`** : page de catalogue renvoyée en unicast au demandeur
  (section 6). Champs ajoutés : `requestId`, `offset`, `total`, `items`.
- **`file-request`** : demande d'un fichier partagé par son identifiant de
  catalogue (section 7). Champs ajoutés : `target`, `requestId`, `fileId`.
- **`file-response`** : taille et empreinte SHA-256 du fichier demandé (section 7).
  Champs ajoutés : `requestId`, `fileId`, `size`, `sha256`, `chunkSize`,
  `chunkCount`.
- **`chunk-request`** : demande d'un bloc de 512 octets (section 7). Champs
  ajoutés : `target`, `requestId`, `fileId`, `index`, `chunkSize`.
- **`chunk-response`** : bloc encodé en Base64 (section 7). Champs ajoutés :
  `requestId`, `fileId`, `index`, `data`.
- **`file-error`** : refus ou erreur de transfert (section 7). Champs ajoutés :
  `requestId`, `error`.

## 3. Découverte automatique

- Chaque instance diffuse un message `announce` **immédiatement au démarrage**,
  puis toutes les **2 secondes**.
- Les destinations de diffusion sont :
  - `255.255.255.255` (diffusion limitée) ;
  - l'adresse de diffusion dirigée de chaque interface IPv4 active
    (`adresse | ~masque`) ;
  - `127.255.255.255` (diffusion de boucle locale), pour que deux instances
    lancées sur le même PC se voient.
- Un pair est **en ligne** tant qu'un `announce` a été reçu depuis moins de
  **6 secondes** (trois battements manqués). Au-delà, il est marqué **hors ligne**
  sans bloquer l'interface ni les autres pairs. Le `bye` le passe hors ligne
  immédiatement.
- Un message reçu avec l'identifiant de l'instance elle-même est ignoré.
- Quand une instance redémarre, elle prend un nouvel `id` ; la réception d'un
  `announce` supprime les anciennes entrées hors ligne de même adresse et de même
  nom pour éviter un doublon.

## 4. Saisie manuelle d'un pair (secours)

Quand la diffusion est bloquée (pare-feu, réseau filtré), l'utilisateur saisit
l'adresse d'un pair au format `IP:port` (exemple `192.168.1.24:51821`).

- L'adresse est validée : IPv4 uniquement, port entre 1 et 65535. Si le port est
  absent, le port par défaut 51821 est utilisé.
- L'application envoie un `query` en unicast vers cette adresse immédiatement,
  puis à chaque cycle de 2 secondes, tant que le pair est déclaré manuellement.
- Le pair répond par un `announce` en unicast ; il est alors affiché avec son
  nom, son adresse, son nombre de morceaux et l'état « en ligne ».
- Tant qu'aucune réponse n'est reçue, une ligne « Pair manuel » hors ligne reste
  affichée.

## 5. Affichage d'un pair

Chaque pair affiché porte :

- son **nom** (champ `name` du message) ;
- son **adresse** IPv4 source ;
- son **nombre de morceaux partagés** (`tracks`), affiché « 0 morceau » hors ligne
  et « n morceaux » en ligne (singulier pour 0 et 1) ;
- son **état** « en ligne » / « hors ligne », lisible par le texte **et** par la
  couleur : point vert `#34d058` et texte vert en ligne, point gris `#6b6b72` et
  texte gris hors ligne.

## 6. Catalogue distant

La consultation d'un catalogue (issue #13, US5) réutilise le même en-tête JSON et
le même port UDP 51821. Elle n'échange que des métadonnées (jamais le contenu des
fichiers ni les chemins locaux).

### Requête `catalog-request`

Le demandeur ouvre un socket UDP temporaire (port source éphémère) et envoie la
requête au pair cible, en unicast vers son adresse, avec un repli en diffusion
(comme pour la découverte) afin que deux instances sur le même PC se répondent
sans se voler le datagramme. Le champ `target` identifie le pair qui doit
répondre ; les autres instances ignorent la requête.

| Champ | Type | Obligatoire | Description |
| --- | --- | --- | --- |
| `protocol` / `version` / `type` | — | oui | En-tête commun ; `type` = `catalog-request`. |
| `id` / `name` | chaîne | oui | Identité du demandeur. |
| `target` | chaîne | oui | `id` du pair dont le catalogue est demandé. |
| `requestId` | chaîne | oui | Identifiant unique de la requête (UUID). |
| `offset` | entier | oui | Index du premier morceau demandé (0 pour le début). |
| `limit` | entier | oui | Nombre maximum de morceaux dans la page ; plafonné à 50. |

```json
{
  "protocol": "bitruisseau-p2p",
  "version": 1,
  "type": "catalog-request",
  "id": "4f2c9a71b3de4a1c9b0e7d2a6c8e1f30",
  "name": "Poste de Damien",
  "target": "a1b2c3d4e5f60718293a4b5c6d7e8f90",
  "requestId": "b7d1e2f3a4c5b6d7e8f9a0b1c2d3e4f5",
  "offset": 0,
  "limit": 40
}
```

### Réponse `catalog-response`

Le pair ciblé répond en unicast à l'adresse source de la requête (le port
éphémère du demandeur). Chaque datagramme reste sous la limite de 1400 octets
(le serveur remplit la page au plus à 1300 octets) ; le demandeur répète la
requête avec `offset` augmenté du nombre d'éléments reçus jusqu'à `offset >= total`.

| Champ | Type | Obligatoire | Description |
| --- | --- | --- | --- |
| `protocol` / `version` / `type` | — | oui | En-tête commun ; `type` = `catalog-response`. |
| `id` / `name` | chaîne | oui | Identité du pair qui répond. |
| `requestId` | chaîne | oui | Identifiant de la requête à laquelle la page répond. |
| `offset` | entier | oui | Index du premier élément de la page. |
| `total` | entier | oui | Nombre total de morceaux du catalogue. |
| `items` | tableau | oui | Morceaux de la page (peut être vide si `offset >= total`). |

Chaque élément de `items` contient :

| Champ | Type | Description |
| --- | --- | --- |
| `id` | chaîne | Identifiant stable du morceau chez le pair (16 caractères hexadécimaux). |
| `title` | chaîne | Titre affiché. |
| `artist` | chaîne | Artiste affiché ; vide si inconnu. |
| `format` | chaîne | Format audio déduit de l'extension (`MP3`, `FLAC`, `OGG`, etc.). |
| `sizeBytes` | entier | Taille du fichier en octets. |

```json
{
  "protocol": "bitruisseau-p2p",
  "version": 1,
  "type": "catalog-response",
  "id": "a1b2c3d4e5f60718293a4b5c6d7e8f90",
  "name": "Poste de Léa",
  "requestId": "b7d1e2f3a4c5b6d7e8f9a0b1c2d3e4f5",
  "offset": 0,
  "total": 4,
  "items": [
    {
      "id": "0123456789abcdef",
      "title": "Hey Jude",
      "artist": "The Beatles",
      "format": "MP3",
      "sizeBytes": 4194304
    }
  ]
}
```

### Délais et erreurs

- Chaque page doit arriver en moins de **2 secondes** ; sinon le demandeur
  abandonne et affiche un message clair (« Le pair ne répond plus… »).
- Si le pair est déjà marqué hors ligne avant la requête ou entre deux pages,
  le chargement s'arrête avec le message « Pair hors ligne — le catalogue n'a
  pas pu être chargé. ».
- Une requête dont `target` ne correspond pas à l'instance, dont `requestId` est
  vide ou dont `offset` est négatif est ignorée sans réponse.
- Une réponse dont l'en-tête, le `requestId` ou l'`id` du pair ne correspond pas
  à la requête en cours est ignorée.
- Le catalogue est en **lecture seule** : l'interface ne lit aucun morceau
  distant et ne déclenche aucune lecture tant que le fichier n'est pas importé.
- Les champs `title` et `artist` sont tronqués à 120 caractères et `format` à
  8 caractères côté serveur pour tenir dans un datagramme.

## 7. Partage et transfert de fichiers

Le partage de la bibliothèque (issue #14, US6) permet à un pair de télécharger
un fichier partagé. Le partage s'active et se désactive depuis l'écran
« Réseau » (case « Partager ma bibliothèque »).

- **Désactivé** (état par défaut) : l'instance n'envoie plus d'`announce`, ne
  répond plus à `query`, ignore `catalog-request`, `file-request` et
  `chunk-request`. Au passage de « activé » à « désactivé », un `bye` est diffusé
  pour que les pairs la retirent immédiatement. Elle peut toujours consulter les
  pairs qui partagent.
- **Activé** : l'instance reprend ses annonces immédiatement et sert le catalogue
  et les fichiers de sa bibliothèque locale.

Le transfert réutilise l'en-tête JSON et le port UDP 51821. Le demandeur ouvre
un socket temporaire (port éphémère) comme pour le catalogue ; les requêtes
portent `target` et sont aussi diffusées en repli pour deux instances sur le
même PC. Seuls des morceaux de **512 octets** (encodés en Base64 dans un
datagramme sous 1400 octets) sont échangés ; le demandeur demande les blocs
suivants par fenêtre glissante de 16.

### Requête `file-request`

Champs ajoutés : `target`, `requestId`, `fileId` (identifiant du morceau dans le
catalogue du pair, jamais un chemin).

Le serveur vérifie que le partage est actif, que `target` est son identifiant,
que `fileId` existe dans son catalogue, que le chemin correspondant se trouve
sous un dossier partagé et ne contient aucun lien symbolique. Sinon il répond
`file-error` (message en clair dans `error`) et ne transmet rien.

### Réponse `file-response`

| Champ | Type | Description |
| --- | --- | --- |
| `requestId` | chaîne | Identifiant de la requête. |
| `fileId` | chaîne | Identifiant du morceau demandé. |
| `size` | entier | Taille du fichier en octets. |
| `sha256` | chaîne | Empreinte SHA-256 du fichier complet (64 caractères hexadécimaux). |
| `chunkSize` | entier | Taille d'un bloc en octets (`512`). |
| `chunkCount` | entier | Nombre de blocs (`ceil(size / chunkSize)`). |

Le serveur calcule l'empreinte en lisant le fichier une fois, dans une tâche de
fond pour ne pas bloquer l'écoute des autres requêtes.

### Blocs `chunk-request` / `chunk-response`

- `chunk-request` : champs `requestId`, `fileId`, `index` (numéro de bloc à
  partir de 0) ; le serveur ouvre le fichier, lit le bloc et répond en unicast.
- `chunk-response` : champs `requestId`, `fileId`, `index`, `data` (bloc encodé
  en Base64). Un bloc hors limites ou un fichier refusé produit `file-error`.

Le client écrit les blocs dans un fichier temporaire `<destination>.part`, dans
l'ordre, même s'ils arrivent dans le désordre. Un bloc sans réponse est redemandé
après 800 ms (10 tentatives maximum) ; au-delà le transfert échoue avec un message
clair. À la fin, le client vérifie la taille et le SHA-256 du fichier reçu ; en
cas d'écart il supprime le fichier temporaire et affiche une erreur. Sinon il
renomme le fichier temporaire vers la destination choisie.

Plusieurs téléchargements peuvent tourner en même temps : chaque transfert a son
propre socket temporaire et son propre `requestId`, et le serveur traite chaque
requête dans une tâche de fond. L'interface reste utilisable pendant l'envoi ou
la réception.

### Sécurité des chemins (critère F4)

- Le pair ne transmet jamais de chemin : seulement un `fileId` présent dans le
  catalogue local.
- Le serveur confronte le chemin du morceau aux dossiers partagés
  (`SharedFilePolicy`) : chemin relatif obligatoire, aucun segment `.` ou `..`,
  aucun chemin absolu ou lettre de lecteur, aucun lien symbolique sous la racine,
  et fichier réellement présent sous un dossier partagé. Toute demande hors de
  ces règles est refusée sans contenu.
- La lecture reste en lecture seule : aucun fichier reçu n'est ajouté à la
  bibliothèque locale ici (l'import appartient à l'US7, #15).

### Erreurs de transfert `file-error`

| Champ | Type | Description |
| --- | --- | --- |
| `requestId` | chaîne | Requête concernée. |
| `error` | chaîne | Message en clair affiché tel quel par le demandeur. |

## 8. Erreurs et messages invalides

Un message est ignoré sans réponse et sans erreur visible s'il est :

- plus grand que 1400 octets, vide ou illisible en JSON ;
- sans les champs obligatoires `protocol`, `version`, `type`, `id`, `name` ;
- avec un `protocol` différent de `bitruisseau-p2p` ;
- avec une `version` différente de 1 ;
- avec un `type` inconnu ;
- avec l'identifiant de l'instance locale.

Une erreur de socket (port occupé, interface indisponible, pare-feu) n'arrête pas
l'application : un message la signale dans la vue Réseau et le reste de
l'application continue de fonctionner. Les erreurs de diffusion vers une
interface sont ignorées pour ne pas bloquer les autres interfaces.

## 9. Règles de compatibilité

- Toute instance qui reçoit un `version` différent de celui qu'elle implémente
  ignore le message : pas de conversation entre versions majeures différentes.
- Ajouter un champ à un message existant ne change pas la version : les
  récepteurs ignorent les champs inconnus (JSON tolérant).
- Ajouter un nouveau `type` de message est rétrocompatible : les anciens
  récepteurs ignorent les types inconnus.
- Changer le port, le format, un champ obligatoire ou le sens d'un champ
  existant impose d'incrémenter `version` et de mettre à jour ce document.
- Les versions futures (import, lecture unifiée) utiliseront le même en-tête
  `protocol` / `version` / `type` / `id` et ajouteront leurs propres champs ou
  types sans casser la découverte, le catalogue et le partage décrits ici.

## 10. Limites et sécurité

- Protocole prévu pour un **réseau local de confiance** : aucun chiffrement,
  aucune authentification, aucune signature des messages.
- Les informations reçues (nom, compteur) sont non fiables et ne servent qu'à
  l'affichage ; elles ne déclenchent aucune écriture sur le disque.
- Le catalogue distant (issue #13) est spécifié à la section 6 : seuls le titre,
  l'artiste, le format et la taille des morceaux sont échangés, jamais le contenu
  des fichiers ni les chemins locaux.
- Le partage et le transfert de fichiers (issue #14) sont spécifiés à la
  section 7 : seuls les fichiers demandés par leur identifiant de catalogue et
  situés sous un dossier partagé sont transmis, et uniquement quand le partage
  est activé.
- L'import d'un morceau distant et la lecture unifiée (#15 et #16) restent à
  spécifier dans ce même document.

## 11. Validation

- Critère D1 : cette spécification est versionnée dans `Doc/protocole-p2p.md`.
- Critère D2 : le partage et l'acceptation par une autre équipe restent à faire
  (hors du dépôt, aucune preuve automatisable). Une fois obtenu, ajouter ici la
  date et l'équipe concernée.
- Critères D3 à D6 : vérifiés par l'implémentation décrite dans
  `Doc/code/12-reseau-pairs.json` (découverte, saisie manuelle, affichage,
  délais de 5 s et 10 s, deux instances sur le même PC).
- Critères E1 à E5 : vérifiés par l'implémentation décrite dans
  `Doc/code/13-catalogue-distant.json` (catalogue paginé, chargement
  asynchrone, pair hors ligne, recherche et lecture seule).
- Critères F1 à F6 : vérifiés par l'implémentation décrite dans
  `Doc/code/14-partage-bibliotheque.json` (partage activable, catalogue et
  téléchargement, hash SHA-256, refus des chemins hors dossier partagé,
  téléchargements simultanés, interface non bloquée).
