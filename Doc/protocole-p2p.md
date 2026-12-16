# Protocole pair-à-pair BitRuisseau

Version : **1** — 16 décembre 2026 (issue #12, US4).

Ce document spécifie le protocole utilisé par BitRuisseau pour découvrir les
autres logiciels présents sur le réseau local. Il est versionné avec le code :
toute modification incompatible incrémente le numéro de version et se trouve
décrite dans la section 8.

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
| `type` | chaîne | oui | `announce`, `query` ou `bye`. |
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

## 6. Erreurs et messages invalides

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

## 7. Règles de compatibilité

- Toute instance qui reçoit un `version` différent de celui qu'elle implémente
  ignore le message : pas de conversation entre versions majeures différentes.
- Ajouter un champ à un message existant ne change pas la version : les
  récepteurs ignorent les champs inconnus (JSON tolérant).
- Ajouter un nouveau `type` de message est rétrocompatible : les anciens
  récepteurs ignorent les types inconnus.
- Changer le port, le format, un champ obligatoire ou le sens d'un champ
  existant impose d'incrémenter `version` et de mettre à jour ce document.
- Les versions futures (catalogue, partage, import) utiliseront le même en-tête
  `protocol` / `version` / `type` / `id` et ajouteront leurs propres champs ou
  types sans casser la découverte décrite ici.

## 8. Limites et sécurité

- Protocole prévu pour un **réseau local de confiance** : aucun chiffrement,
  aucune authentification, aucune signature des messages.
- Les informations reçues (nom, compteur) sont non fiables et ne servent qu'à
  l'affichage ; elles ne déclenchent aucune écriture sur le disque.
- Aucune donnée utilisateur (bibliothèque, tags) n'est envoyée dans la version 1.
- Les échanges de catalogue et de fichiers appartiennent aux issues suivantes
  (#13 à #16) et devront être spécifiés dans ce même document.

## 9. Validation

- Critère D1 : cette spécification est versionnée dans `Doc/protocole-p2p.md`.
- Critère D2 : le partage et l'acceptation par une autre équipe restent à faire
  (hors du dépôt, aucune preuve automatisable). Une fois obtenu, ajouter ici la
  date et l'équipe concernée.
- Critères D3 à D6 : vérifiés par l'implémentation décrite dans
  `Doc/code/12-reseau-pairs.json` (découverte, saisie manuelle, affichage,
  délais de 5 s et 10 s, deux instances sur le même PC).
