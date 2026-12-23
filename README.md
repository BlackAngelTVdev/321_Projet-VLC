# 321_Projet-VLC

## Notes personnelles

14h08 -> 14h41
16h11 -> 16h35

Objectif pédagogique
analyse par us
tennu du jnr
livraison bonne
trvailler en équipe
IA

## Informations générales

- **Élève :** Rochat Damien
- **Lieu de travail :** ETML / Avenue de Valmont 28b, 1010 Lausanne
- **Client :** Carrel Xavier — xavier.carrel@eduvaud.ch
- **Dates de réalisation :** 2ème trimestre
- **Temps total :** 24 périodes

## Sujet

**BitRuisseau** — Médiathèque audio/vidéo partagée avec un protocole P2P.

## Objectif produit et pedagogique

### Objectifs produit

- Importer un ou plusieurs dossiers de musique et retrouver les morceaux dans une bibliothèque locale, avec les attributs obligatoires du CdC (Titre, Artiste, Année, Durée, Taille du fichier) — [US1](https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/1).
- Lire ces morceaux dans l'application avec les contrôles de base : lecture/pause, suivant/précédent, volume, barre de progression — [US2](https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/2).
- Découvrir les autres logiciels du réseau et consulter leur catalogue, avec l'état en ligne / hors ligne de chaque pair — [US3](https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/3).
- Partager ma propre bibliothèque pour que les autres puissent la parcourir et télécharger mes morceaux, sans accès possible en dehors du dossier partagé — [US4](https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/4).
- Rechercher un titre chez les pairs et l'importer dans ma bibliothèque locale, afin de pouvoir l'écouter même quand la source est arrêtée — [US5](https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/5).
- Lire un morceau de la même façon qu'il vienne de mon disque ou du réseau, avec la provenance affichée et filtrable — [US6](https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/6).

En une phrase : transformer ma musique locale en une médiathèque partagée en pair-à-pair, où l'on importe, écoute et échange — sans serveur central.

### Objectifs pédagogiques

- **Analyse par US** : découper le besoin en user stories et les suivre en issues + Kanban avant d'écrire le code.
- **Tenue du journal** : tenir un journal de travail à jour, relié aux commits, avec les durées et les imprévus.
- **Livraison** : livrer à temps ce que demande le CdC, en état de marche et démontrable.
- **Travailler en équipe** : faire en sorte que P2P fonctionne avec toutes la classe
- **IA** : utiliser l'IA de manière maîtrisée et déclarée, en comprenant et en vérifiant ce qu'elle produit.

## Analyse fonctionnel

## Bilan User sorty

## IA

## Structure du projet

```
src/ProjetVlc/   application Avalonia (Program.cs, App.axaml, MainWindow.axaml, ProjetVlc.csproj)
ProjetVlc.sln    solution
run.sh           compile puis lance le projet
generate-doc-code.py  régénère les PDF techniques de Doc/code/ (nécessite groff)
AGENTS.md        conventions de travail du dépôt (branches, commits, docs, journal)
Doc/             cahier des charges, journal de travail et spécification du protocole P2P
Doc/protocole-p2p.md  protocole P2P : découverte des pairs, catalogue distant et partage de fichiers (UDP, port 51821)
Doc/maquettes/   maquettes SVG + PNG de chaque écran
Doc/code/        documentation technique par issue : sources JSON versionnées, PDF générés (ignorés par Git)
```

Compilation et lancement : `./run.sh` (ou `DOTNET=/chemin/dotnet ./run.sh` pour imposer un SDK).
`run.sh` utilise en priorité le SDK local `.tools/dotnet/dotnet` s'il existe
(SDK portable, jamais suivi par Git) avant les SDK installés sur la machine.
L'application ouvre une fenêtre de bureau ; un environnement graphique (X11/Wayland) est donc nécessaire.

Documentation technique : modifier `Doc/code/<numéro>-<sujet>.json` puis lancer
`python3 generate-doc-code.py` ; le schéma des blocs est décrit dans `Doc/code/README.md`.
