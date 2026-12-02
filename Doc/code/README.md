# Documentation technique : `Doc/code/`

Un document technique par issue, au format JSON, rendu en PDF par
`generate-doc-code.py` à la racine du dépôt.

| Fichier | Suivi par Git | Rôle |
| --- | --- | --- |
| `Doc/code/<nom>.json` | **oui** | la source : tout le texte du document |
| `Doc/code/<nom>.pdf` | non (`Doc/code/*.pdf`) | le rendu, généré localement |

Le PDF porte le même nom que son JSON : `09-import-dossiers.json` produit
`09-import-dossiers.pdf`. Un `.json` sans PDF, ou l'inverse, est une erreur.

## Ajouter un document

1. Créer `Doc/code/<numéro-issue>-<sujet>.json` (ex. `11-lecteur-local.json`).
2. Remplir l'en-tête et les blocs (schéma ci-dessous).
3. Depuis la racine du dépôt :

   ```bash
   python3 generate-doc-code.py
   ```

   Le script rend **tous** les JSON du dossier ; il faut `groff` installé
   (`groff -Tpdf -ms`). Il fonctionne depuis n'importe quel répertoire.
4. Ouvrir le PDF produit pour vérifier la mise en page, puis committer le JSON.
   Le PDF n'est jamais commité.

Règles de contenu (voir `AGENTS.md` §7) : ce qui a été ajouté, où (fichiers,
classes, méthodes), comment ça fonctionne, les décisions et compromis, et
comment le vérifier. Un document par issue au minimum.

## Schéma

```json
{
  "issue": 9,
  "title": "Documentation technique — Issue #9 (US1)",
  "subtitle": "Dossiers locaux : importer et gérer les emplacements",
  "author": "Bitruisseau — ProjetVlc",
  "stack": ".NET 8 — Avalonia 11.3.22 — branche develop",
  "date": "2 décembre 2026",
  "blocks": [
    { "type": "h1", "text": "1. Objet du document" },
    { "type": "p", "text": "Premier paragraphe." },
    { "type": "h2", "text": "5.1 Sélection des dossiers" },
    { "type": "items", "items": [["A1 — titre", "Corps du critère."]] },
    { "type": "bullets", "items": ["Premier point.", "Second point."] },
    { "type": "code", "text": "var x = 1;", "caption": "Fichier.cs, Méthode" },
    { "type": "code", "text": "var y = 2;" }
  ]
}
```

### En-tête

| Clé | Requis | Rendu |
| --- | --- | --- |
| `title` | **oui** | titre du document |
| `blocks` | **oui** | corps, dans l'ordre |
| `issue` | non | « Issue #9 » dans le bloc de titre |
| `subtitle` | non | sous-titre, en petit sous le titre |
| `author` | non | défaut : `Bitruisseau — ProjetVlc` |
| `stack` | non | ligne technique (framework, branche) |
| `date` | non | date affichée sous la pile technique |

### Blocs

| `type` | Clés | Rendu |
| --- | --- | --- |
| `h1` | `text` | titre de section (`.SH`), commence une nouvelle section numérotée |
| `h2` | `text` | sous-titre (`.SS`), référencé comme `5.1` dans le texte |
| `p` | `text` | paragraphe ; les lignes sont réenroulées automatiquement |
| `items` | `items` : liste de paires `[titre, corps]` | bloc à étiquette grasse (critères d'acceptation) |
| `bullets` | `items` : liste de chaînes | liste à puces |
| `code` | `text`, `caption` (optionnel) | bloc monospace, lignes coupées à 92 colonnes, jamais scindé entre deux pages quand il fait moins de 26 lignes |

Un `type` inconnu arrête le script avec le nom du document fautif.

### Détails de rendu

- Les caractères `.` et `'` en début de ligne sont échappés : le texte peut
  contenir du code sans casser les macros groff.
- Pas de césure (`.nr HY 0`) ; les titres `h2` forcent un retour à la ligne
  avant le sous-titre, sinon groff le colle au paragraphe précédent.
- Le rendu ne gère pas les images : une capture se décrit en texte ou renvoie
  vers `Doc/maquettes/`.

## Régénérer après une modification

Modifier le JSON, relancer `python3 generate-doc-code.py`, vérifier le PDF,
committer uniquement le JSON. Un PDF modifié n'apparaît pas dans `git status` :
c'est voulu.
