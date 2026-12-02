# AGENTS.md — Instructions pour les agents IA

Ce fichier fixe les conventions du dépôt et la façon de travailler attendue.

---

## 1. Périmètre du travail

- Faire **uniquement** ce qui est demandé, **pas plus, pas moins**.
- Une demande concerne **une issue / une user story** à la fois : lire l'issue, ses
  critères d'acceptation et ses commentaires, puis s'y tenir.
- Ne pas ajouter de fonctionnalité, de refactor, de fichier ou de dépendance qui
  n'est pas demandé, même « pour bien faire ».
- **Avant de supprimer des lignes** (code, documentation, corps d'issue, README),
  **demander l'accord de l'utilisateur**. Ajouter ou modifier est permis ;
  supprimer ne l'est pas sans validation.
- En cas de doute sur le périmètre, demander plutôt que deviner.

## 2. Git et branches

- **Ne jamais travailler sur `main`**, à la seule exception de la mise à jour du
  journal décrite au §7 (après 16 h 15).
- Toujours partir de **`develop`** (ou d'une branche dédiée créée depuis `develop`).
- Nommage des branches : `type/description` (ex. `feat/login`, `docs/us1-maquette`,
  `fix/typo`).
- Ne **pas pousser**, fusionner ni publier sans **demande explicite** de l'utilisateur.
- **Après chaque fusion** d'une branche (PR mergée), la supprimer **en local et sur le
  distant** :

  ```bash
  git branch -d <branche>          # suppression sûre : refusée si non fusionnée
  git push origin --delete <branche>
  ```

  Ne jamais supprimer une branche qui n'est pas fusionnée sans accord ; la branche
  par défaut (`main`) n'est jamais supprimée.
- Ne pas laisser de travail non validé par terre : si des modifications doivent être
  mises de côté, les **stasher séparément, une stash par issue/US**
  (`git stash push -u -m "US3 lecteur local …" -- <chemins>`), pour pouvoir les
  reprendre sans refaire le travail.
- Ne pas commit sur `main` pour « ranger » : `main` reste stable ; seul le commit
  `chore(jnr): update jnr` du §7 y est autorisé.

### Commits

- Messages en **anglais**, format **Conventional Commits** : `<type>(<portée>): <description>`.
- Types autorisés : `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`,
  `ci`, `chore`, `revert`.
- Titre court et impératif ; corps uniquement pour expliquer le **pourquoi**.
- Suivre le style du dépôt : suffixe de temps et d'état quand il est utilisé
  (ex. `docs(mockups): add the settings screen mockup for US1 [20min] [DONE]`).
- **Jamais** de mention de l'IA, de l'assistant, de Codebuff ou de l'outil utilisé.
  Pas de co-auteur IA, pas de trailer « Generated with ».

## 3. Issues et user stories

- Une user story = une **issue GitHub**, avec :
  - le format « En tant qu'… je veux… afin de… » ;
  - une référence au CdC quand elle existe ;
  - des **critères d'acceptation vérifiables** (une preuve par critère) ;
  - des **scénarios de recette Gherkin** (Étant donné / Quand / Alors).
- Chaque US cite **ses maquettes** (il peut y en avoir plusieurs par US) et les
  critères décrivent ce que l'on voit sur ces maquettes, pas une intention.
- On **ajoute ou modifie** une issue uniquement pour répondre à ce que demandent
  ses commentaires, **sans plus** ; on **demande avant d'enlever** du contenu.
- Ne pas fermer ni réaffecter une issue sans demande explicite.
- Une PR qui corrige un bug référence l'issue (`Fixes #123`).

## 4. Maquettes

- Dossier : `Doc/maquettes/`.
- Toujours livrer le **SVG source** et son **PNG** rendu.
- Tailles de référence : **1200 × 750** pour un écran, **1000 × 620** pour une
  boîte de dialogue ou un aperçu compact.
- Nommage **kebab-case** : `parametres.svg`, `parametres.png`.
- Charte : fond `#1c1c1f`, barres `#242427` / `#1f1f22`, accent orange `#ff8800`,
  texte `#f2f2f2` / `#cfcfd6` / `#8a8a90`.
- Toute US qui parle d'un écran, d'un état ou d'un parcours visible doit avoir une
  maquette correspondante, intégrée dans l'issue.

## 5. Code

- Stack : **.NET 8**, **Avalonia 11**, **C#**, **TagLibSharp** (tags audio).
- **Interface et textes visibles en français** ; identifiants, noms de fichiers et
  commentaires en **anglais**.
- Fichiers en **kebab-case** ; identifiants (variables, fonctions, classes) en anglais.
- Commentaires style « pourquoi » : pas de commentaire si le code est explicite ;
  documenter les choix, compromis et cas limites.
- Respecter la stack et les conventions existantes **avant** d'ajouter une dépendance.
- Ne pas modifier ni écrire dans les données de l'utilisateur (bibliothèque DJ,
  métadonnées rekordbox) : lecture seule.

## 6. Tests et vérification

- Fichiers de test : `*.test.*` ; `describe` / `it` en anglais.
- Vérifier que la compilation et les tests (et le lint/typecheck quand ils existent)
  passent avant de considérer une tâche terminée.
- Rapporter honnêtement ce qui a été vérifié et ce qui n'a pas pu l'être.

## 7. Documentation et journal

- Cahier des charges : `Doc/cdc-bitruisseau.docx`.
- Journal de travail : `Doc/journal_de_travail.csv` (+ `.xlsx`), tenu à jour, relié
  aux commits, avec durées, succès/échecs et imprévus ; une tâche non finie est
  marquée `[WIP]`, une tâche finie `[DONE]`.
- `main_commit.sh` régénère le journal depuis les commits : garder `Doc/` tel quel.
- Le `README.md` reste à jour (structure, lancement, objectifs produit).

### Documentation technique du code : `Doc/code/`

- **Chaque ajout** (fonctionnalité, correction, refactor, changement de
  comportement) est documenté par un **PDF** déposé dans `Doc/code/`, dans la foulée
  du code, sans attendre de demande.
- Classement **par issue** : nom de fichier ou sous-dossier portant le numéro de
  l'issue (ex. `Doc/code/09-import-dossiers.pdf`, `Doc/code/US3-lecteur/…`).
- **Au minimum un PDF par issue** ; plusieurs si l'issue couvre plusieurs sujets
  techniques.
- Contenu attendu : ce qui a été ajouté, où (fichiers, classes, méthodes), comment
  ça fonctionne, les décisions et compromis, et comment le vérifier.
- Générateur : `generate-doc-code.py` (racine du dépôt, **versionné**) régénère tous
  les PDF d'un coup avec `python3 generate-doc-code.py` (nécessite `groff`). Le
  dossier de sortie est déduit de l'emplacement du script : il peut être lancé
  depuis n'importe quel répertoire.
- Contenu : le texte de chaque document vit dans `Doc/code/<nom>.json`, à côté du
  PDF qu'il produit, **jamais dans le script**. Ces JSON sont **versionnés** : ce
  sont eux la source de la documentation, modifiable en PR.
- Les **PDF** de `Doc/code/` sont ignorés par Git (`Doc/code/*.pdf`) : ils sont
  générés localement et ne sont ni commités ni poussés.

### Mise à jour du journal après chaque push (dès 16 h 15)

- Seuil horaire : **16 h 15, heure locale de la machine physique de l'utilisateur**
  (ni UTC, ni l'heure d'un serveur).
- Dès que ce seuil est passé, **tout `git push`** — peu importe la branche poussée —
  se poursuit **dans la même foulée** par la mise à jour du journal sur `main`,
  **sans attendre de demande** :

  ```bash
  git switch main && git pull && bash ./main_commit.sh && git add . && git commit -m "chore(jnr): update jnr" && git push
  ```

- Ordre imposé : d'abord le `git push` de la branche courante, **ensuite** la chaîne
  ci-dessus. On termine donc sur `main`, journal régénéré, commité et poussé.
- Cette chaîne est la **seule** exception à la règle « ne jamais travailler sur
  `main` » (§2).
- Si `main_commit.sh` ne produit aucune modification, ne pas créer de commit vide :
  s'arrêter après `git add .` (contrôler avec `git diff --cached --quiet`).

## 8. Fichiers sensibles

- Ne **jamais** versionner : `.env*`, données d'assistants (`.freebuff/`),
  PDF générés de `Doc/code/` (leurs sources JSON, elles, sont versionnées),
  artefacts compilés (`bin/`,
  `obj/`, `dist/`, `target/`, `__pycache__/`…), dépendances (`node_modules/`),
  secrets, jetons et identifiants.
- `AGENTS.md` est **versionné** : il reste suivi par Git et ne doit pas figurer
  dans `.gitignore`, pour que ces conventions s'appliquent à tous les agents.
- Un `.gitignore` doit exister à la racine du dépôt.

## 9. Résumé express

1. Je ne touche pas à `main` ; je pars de `develop` ou d'une branche `type/…`.
2. Je ne fais que ce qui est demandé, pour l'issue concernée.
3. Je demande avant de supprimer des lignes.
4. Je fournis les maquettes de chaque écran cité par une US.
5. Je mets de côté le travail non validé en stashes séparés par issue.
6. Je ne pousse rien sans demande.
7. Après 16 h 15, chaque push est suivi de la mise à jour du journal sur `main`
   (§7).
8. Après une fusion, je supprime la branche en local **et** sur le distant (§2).
