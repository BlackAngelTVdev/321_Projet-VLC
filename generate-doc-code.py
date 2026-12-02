"""Regenerate the per-issue technical PDFs of Doc/code/ with groff.

Usage: python3 generate-doc-code.py

Output directory is resolved from this file, so the script can be run from any
working directory. Groff must be installed; the intermediate .ms files are built
in a temporary directory and never written next to the sources.
"""

import pathlib
import subprocess
import tempfile
import textwrap

OUT = pathlib.Path(__file__).resolve().parent / "Doc" / "code"

def esc(text):
    text = text.replace("\\", "\\\\")
    lines = []
    for line in text.splitlines():
        if line[:1] in (".", "'"):
            line = "\\&" + line
        lines.append(line)
    return "\n".join(lines)

class Doc:
    def __init__(self, number, title, subtitle, stack):
        self.b = []
        self.b.append(".TL")
        self.b.append(esc(title))
        self.b.append(".br")
        self.b.append("\\s-2" + esc(subtitle) + "\\s+2")
        self.b.append(".AU")
        self.b.append("Bitruisseau — ProjetVlc")
        self.b.append(".AI")
        self.b.append(esc("Issue #%d" % number))
        self.b.append(".br")
        self.b.append(esc(stack))
        self.b.append(".br")
        self.b.append("2 décembre 2026")
        self.b.append(".AE")
        self.b.append(".nr PS 11")
        self.b.append(".nr VS 14")
        self.b.append(".nr HY 0")

    def h1(self, text):
        self.b.append(".SH")
        self.b.append(esc(text))

    def h2(self, text):
        # groff -ms does not break the running paragraph before .SS: without the
        # explicit .br the heading is glued to the previous line.
        self.b.append(".br")
        self.b.append(".SS")
        self.b.append(esc(text))

    def p(self, text):
        self.b.append(".PP")
        self.b.append(esc(text))

    def items(self, pairs, indent="14"):
        for head, body in pairs:
            self.b.append('.IP "\\fB%s\\fP" %s' % (esc(head), indent))
            self.b.append(esc(body))

    def bullets(self, lines, indent="12"):
        for line in lines:
            self.b.append('.IP "\\(bu" %s' % indent)
            self.b.append(esc(line))

    def code(self, block, caption=None):
        lines = []
        for raw in block.rstrip("\n").splitlines():
            if len(raw) <= 92:
                lines.append(raw)
                continue
            indent = raw[:len(raw) - len(raw.lstrip())]
            lines.extend(textwrap.wrap(raw, width=92, subsequent_indent=indent + "    ",
                                       break_long_words=False, break_on_hyphens=False))

        # Keep a short listing on a single page; groff would otherwise cut it anywhere.
        if len(lines) <= 26:
            self.b.append(".ne %d" % (len(lines) + 4))

        if caption:
            self.b.append('.IP "\\s-2\\fI%s\\fP\\s+2" 10' % esc(caption))
        self.b.append(".nf")
        self.b.append(".ft CW")
        self.b.append(".ps -3")
        for line in lines:
            self.b.append(esc(line))
        self.b.append(".ps +3")
        self.b.append(".ft R")
        self.b.append(".fi")
        self.b.append(".PP")

    def text(self):
        return "\n".join(self.b) + "\n"

def build(doc, name):
    OUT.mkdir(parents=True, exist_ok=True)

    with tempfile.TemporaryDirectory() as tmp:
        ms = pathlib.Path(tmp) / (name + ".ms")
        ms.write_text(doc.text(), encoding="utf-8")
        res = subprocess.run(["groff", "-Tpdf", "-ms", "-Kutf8", str(ms)],
                             capture_output=True)

    if res.returncode != 0:
        raise SystemExit("groff failed for %s: %s" % (name, res.stderr.decode("utf-8", "replace")))

    pdf = OUT / (name + ".pdf")
    pdf.write_bytes(res.stdout)
    print("wrote", pdf, len(res.stdout), "bytes")

# ————————————————————————— #9
d = Doc(9,
        "Documentation technique — Issue #9 (US1)",
        "Dossiers locaux : importer et gérer les emplacements des contenus",
        ".NET 8 — Avalonia 11.3.22 — TagLibSharp 2.3.0 — branche feat/us1-parametres-dossiers")

d.h1("1. Objet du document")
d.p("Ce document décrit le code réellement présent dans le dépôt pour l'issue #9 "
    "(US1, dossiers locaux) : import, écran Paramètres, dossiers introuvables, persistance, "
    "cache de la bibliothèque et progression du scan. Les écarts qui subsistent sont listés au §7.")
d.p("Format des entrées : le code applicatif est du C# (.NET 8) sur une interface Avalonia 11. "
    "L'interface et les textes visibles sont en français ; les identifiants et les commentaires "
    "de code sont en anglais, conformément au §5 de AGENTS.md.")

d.h1("2. Périmètre effectivement livré")
d.items([
 ("A1 — bouton Importer et boîte de dialogue",
  "Implémenté. Le bouton accentué « Importer » est à droite de la barre d'actions, sans défilement, "
  "et ouvre le sélecteur de dossiers du système avec AllowMultiple = true."),
 ("A2 — scan récursif et filtrage des formats",
  "Implémenté. Le parcours est récursif et la liste d'extensions acceptées couvre, voire dépasse, "
  "celle du critère : .mp3, .flac, .ogg, .wav, .m4a, plus .oga, .opus, .aac, .wma, .ape et .aiff. "
  "Un format inconnu est ignoré sans message bloquant."),
 ("A3 — écran Paramètres et gestion des dossiers",
  "Implémenté. L'entrée « Paramètres » de la barre latérale ouvre une vue dédiée qui liste les "
  "dossiers indexés, avec « Ajouter un dossier », « Retirer » et « Corriger ». Chaque changement "
  "relance un scan et met la bibliothèque à jour sans redémarrer. La vue reprend la maquette "
  "Doc/maquettes/parametres.png (seule la section des dossiers, le partage et l'identité "
  "appartiennent aux US réseau)."),
 ("A4 — dossier introuvable et action de correction",
  "Implémenté. À chaque scan, Directory.Exists est revérifié pour chaque dossier mémorisé. Un "
  "dossier disparu est marqué « Dossier introuvable » en orange, avec un bouton « Corriger » qui "
  "ouvre le sélecteur et remplace le chemin. Les autres dossiers sont scannés normalement et le "
  "compteur de la vue bibliothèque ajoute « n dossiers introuvables »."),
 ("A5 — dédoublonnage et persistance",
  "Implémenté. Un fichier atteint par deux dossiers est indexé une fois (chemin absolu normalisé, "
  "casse ignorée). Les dossiers et la bibliothèque analysée sont écrits dans deux JSON du profil "
  "utilisateur : au lancement la liste est affichée depuis le cache, puis seuls les fichiers "
  "nouveaux ou modifiés sont relus."),
 ("A6 — 1000 fichiers sans figer l'interface",
  "Implémenté. Le scan tourne dans Task.Run et MusicLibrary liste d'abord les fichiers pour "
  "connaître le total, puis rapporte tous les 25 fichiers lus : barre de progression en "
  "pourcentage et texte « Analyse : 450 / 1000 fichiers »."),
])

d.h1("3. Fichiers concernés")
d.items([
 ("src/ProjetVlc/MainWindow.axaml",
  "Deux vues dans une fenêtre : « Ma musique » (barre d'actions, cinq colonnes, état vide, "
  "barre de progression, compteurs) et « Paramètres » (liste des dossiers avec Retirer et "
  "Corriger, bouton Ajouter un dossier). La barre latérale contient les deux boutons de "
  "navigation, le motif de la classe nav active et la barre de lecture commune."),
 ("src/ProjetVlc/MainWindow.axaml.cs",
  "Navigation entre les deux vues, chargement et sauvegarde des dossiers, ajout, retrait et "
  "correction d'un dossier, scan complet avec progression, fusion et dédoublonnage, tri, "
  "filtrage par la recherche, mise à jour des textes de résumé et de l'état vide."),
 ("src/ProjetVlc/Services/MusicLibrary.cs",
  "Service statique sans état : parcours récursif, filtrage des extensions, lecture des tags "
  "via TagLibSharp avec repli sur le nom de fichier, réutilisation des entrées en cache et "
  "rapport de progression."),
 ("src/ProjetVlc/Services/LibraryStore.cs",
  "Lecture et écriture de library.json : la bibliothèque analysée (titre, artiste, année, "
  "durée, taille, date de modification) mise en cache dans le profil utilisateur."),
 ("src/ProjetVlc/Models/LibraryEntry.cs",
  "Entrée de cache d'un fichier : les six valeurs de Track plus la taille et la date de "
  "modification qui servent à détecter un changement sans ouvrir le fichier."),
 ("src/ProjetVlc/Services/FolderStore.cs",
  "Lecture et écriture de la liste des dossiers mémorisés dans un JSON du profil utilisateur "
  "(JSON System.Text.Json, écriture indentée)."),
 ("src/ProjetVlc/Models/Track.cs",
  "Enregistrement immuable d'un morceau importé, avec ses propriétés d'affichage dérivées."),
 ("src/ProjetVlc/Models/LibraryFolder.cs",
  "Enregistrement d'un dossier mémorisé : chemin et état (existe ou introuvable), plus le "
  "libellé d'alerte affiché dans les Paramètres."),
 ("src/ProjetVlc/ProjetVlc.csproj",
  "Cible net8.0, Avalonia 11.3.22 et référence TagLibSharp 2.3.0."),
])

d.h1("4. Déroulé d'un import")
d.bullets([
 "Au lancement, LoadFoldersAsync relit le JSON des dossiers, marque ceux qui n'existent plus, "
 "affiche la bibliothèque depuis library.json, puis appelle RescanAsync : seuls les fichiers "
 "nouveaux ou modifiés sont relus, le reste vient du cache.",
 "L'utilisateur clique sur « Importer » (ou « Ajouter un dossier »). PickFoldersAsync ignore le "
 "clic si un sélecteur est déjà ouvert ou si un scan tourne (_pickerOpen, _scanning) : le portail "
 "de bureau refuse deux boîtes de dialogue simultanées.",
 "OpenFolderPickerAsync est appelé avec AllowMultiple = true pour l'import, false pour l'ajout "
 "depuis les Paramètres. Les chemins locaux sont extraits par TryGetLocalPath() ; une sélection "
 "vide arrête le traitement sans rien modifier.",
 "AddFolders ignore les chemins déjà présents (comparaison insensible à la casse), enregistre la "
 "liste dès qu'elle change, et RescanAsync reconstruit toute la bibliothèque.",
 "Pendant le scan, SummaryText affiche « Analyse des dossiers… », puis « Analyse : n / total "
 "fichiers » avec un pourcentage dès que le total est connu.",
 "Chaque morceau renvoyé est filtré par _knownFiles (HashSet insensible à la casse sur le chemin "
 "complet) avant d'être ajouté à la liste interne.",
 "La liste est triée par titre, la culture courante et sans tenir compte de la casse.",
 "RefreshView() recalcule le filtre, l'état vide et le texte de résumé ; un changement de dossier "
 "pendant un scan pose _rescanPending pour rejouer le scan à la fin, sans résultat périmé.",
 "En cas d'échec du sélecteur (poste sans portail de bureau sous Linux), l'exception est convertie "
 "en message affiché dans SummaryText au lieu de faire tomber la fenêtre.",
])

d.h1("5. Détail du code")
d.p("Les extraits qui suivent sont ceux du code livré ; les commentaires de code sont omis "
    "pour rester au plus près de la logique.")
d.h2("5.1 Sélection des dossiers")
d.code('''var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
{
    Title = "Choisir un ou plusieurs dossiers de musique",
    AllowMultiple = true,
});

var paths = folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
if (paths.Count == 0) return;''', "MainWindow.axaml.cs, OnImportClick")

d.h2("5.2 Parcours récursif sans récursion")
d.p("MusicLibrary enumère les fichiers avec une pile explicite plutôt qu'avec un appel récursif : "
    "une arborescence très profonde ne peut donc pas provoquer de débordement de pile. Les erreurs "
    "d'accès (IOException, UnauthorizedAccessException) sont attrapées dossier par dossier : un "
    "sous-dossier illisible est sauté, le reste de l'import continue.")
d.code('''private static IEnumerable<string> EnumerateFiles(string root)
{
    var pending = new Stack<string>();
    pending.Push(root);

    while (pending.Count > 0)
    {
        var current = pending.Pop();

        string[] files;
        try { files = Directory.GetFiles(current); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

        foreach (var file in files) yield return file;

        string[] children;
        try { children = Directory.GetDirectories(current); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

        foreach (var child in children) pending.Push(child);
    }
}''', "MusicLibrary.cs, EnumerateFiles")

d.h2("5.3 Lecture des tags et repli")
d.p("ReadTrack tente d'ouvrir le fichier avec TagLib. Si le fichier est corrompu, d'un format non "
    "supporté ou illisible, l'exception est avalée et le morceau est tout de même ajouté : titre = "
    "nom du fichier sans extension, artiste vide, année et durée inconnues. La règle est qu'un "
    "fichier douteux ne doit pas faire échouer l'import des autres.")
d.code('''using var tagged = TagLibFile.Create(file);

if (!string.IsNullOrWhiteSpace(tagged.Tag.Title)) title = tagged.Tag.Title;
artist = tagged.Tag.FirstPerformer ?? string.Empty;
if (tagged.Tag.Year > 0) year = (int)tagged.Tag.Year;

if (tagged.Properties is { Duration.Ticks: > 0 } properties) duration = properties.Duration;''',
       "MusicLibrary.cs, ReadTrack")

d.h2("5.4 Dédoublonnage")
d.p("Deux protections empilées évitent les doublons. Dans MusicLibrary, un HashSet des chemins "
    "absolus (Path.GetFullPath) empêche de reparcourir un dossier choisi deux fois. Dans la fenêtre, "
    "_knownFiles conserve les chemins déjà ajoutés avec StringComparer.OrdinalIgnoreCase : réimporter "
    "le même fichier ne crée pas de seconde ligne. Deux copies distinctes du même contenu restent "
    "deux morceaux : le critère autorise le hash, l'implémentation retient le chemin normalisé.")
d.code('''var visited = new HashSet<string>(StringComparer.Ordinal);

foreach (var folder in folders)
{
    if (!visited.Add(Path.GetFullPath(folder))) continue;
    ...
}''', "MusicLibrary.cs, Scan")

d.h2("5.5 Recherche insensible aux accents")
d.p("Le filtre décompose la saisie en Unicode FormD puis retire les marques non constituantes : "
    "« annees » retrouve « Années ». La recherche porte sur le titre, l'artiste et l'année. La "
    "bibliothèque interne n'est jamais modifiée : RefreshView reconstruit seulement la collection "
    "affichée.")
d.code('''var decomposed = value.Normalize(NormalizationForm.FormD);
var builder = new StringBuilder(decomposed.Length);

foreach (var character in decomposed)
{
    if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
        builder.Append(character);
}''', "MainWindow.axaml.cs, Normalize")

d.h2("5.6 Dossiers et bibliothèque mémorisés")
d.p("Deux fichiers du profil utilisateur, dans $XDG_CONFIG_HOME/BitRuisseau/ sous Linux "
    "(%APPDATA%/BitRuisseau/ sous Windows) : folders.json contient les chemins des dossiers, "
    "library.json contient la bibliothèque analysée (titre, artiste, année, durée, taille et date "
    "de modification). Au lancement, library.json est affiché immédiatement : aucun fichier audio "
    "n'est ouvert. Le scan qui suit ne relit un tag que si la taille ou la date de modification a "
    "changé, sinon l'entrée est reprise telle quelle.")
d.code('''private static bool IsUnchanged(LibraryEntry entry, FileInfo info) =>
    entry.SizeBytes == info.Length && entry.LastWriteUtcTicks == info.LastWriteTimeUtc.Ticks;

var info = new FileInfo(files[index]);
if (!cached.TryGetValue(info.FullName, out var entry) || !IsUnchanged(entry, info))
    entry = ReadEntry(info);''', "MusicLibrary.cs, Refresh")

d.h2("5.7 Écran Paramètres et navigation")
d.p("La fenêtre contient deux vues superposées, LibraryView et SettingsView, dont la visibilité "
    "est pilotée par ShowSection. La barre de recherche et le bouton Importer sont masqués sur "
    "les Paramètres, où l'ajout passe par le bouton « Ajouter un dossier ».")
d.code('''private void ShowSection(bool settings)
{
    LibraryView.IsVisible = !settings;
    SettingsView.IsVisible = settings;
    ActionBar.IsVisible = !settings;
    LibraryNav.Classes.Set("active", !settings);
    SettingsNav.Classes.Set("active", settings);
}''', "MainWindow.axaml.cs")
d.p("La liste des dossiers est un ItemsControl lié à FolderList dont le modèle est LibraryFolder. "
    "Les boutons « Corriger » et « Retirer » retrouvent leur dossier par DataContext, ce qui évite "
    "tout index à tenir à jour.")

d.h2("5.8 Progression du scan")
d.p("MusicLibrary.Refresh liste d'abord tous les fichiers audio des dossiers, puis compare "
    "chaque fichier au cache (taille et date) avant de lire ses tags : le total est donc connu "
    "avant la partie lente et le pourcentage est exact. Le "
    "rapport est throttlé à un envoi tous les 25 fichiers, sinon mille fichiers produiraient mille "
    "allers-retours vers le thread d'interface. Progress<T> capture le contexte de l'appel, donc "
    "le callback s'exécute bien sur le thread UI.")
d.code('''var entries = new List<LibraryEntry>(files.Count);
for (var index = 0; index < files.Count; index++)
{
    var info = new FileInfo(files[index]);
    if (!cached.TryGetValue(info.FullName, out var entry) || !IsUnchanged(entry, info))
        entry = ReadEntry(info);

    entries.Add(entry);

    if (progress is not null && ((index + 1) % 25 == 0 || index + 1 == files.Count))
        progress.Report(new ScanProgress(index + 1, files.Count));
}''', "MusicLibrary.cs, Refresh")

d.h1("6. Décisions et compromis")
d.bullets([
 "Track est un record immuable : la liste est reconstruite à chaque scan ou recherche, donc "
 "aucune notification de changement n'est nécessaire et le code reste simple.",
 "Tout changement de dossier relance un scan complet plutôt qu'une mise à jour incrémentale : "
 "moins de code, un état toujours cohérent, et le cache évite de relire les fichiers inchangés.",
 "Le cache est validé par la taille et la date de modification plutôt que par un hash : aucune "
 "lecture du fichier au lancement, au prix d'un angle mort sur un fichier réécrit à l'identique "
 "en taille et en date.",
 "Les erreurs de fichier sont silencieuses par conception, pour que l'import aboutisse même sur "
 "une collection partiellement abîmée ; la contrepartie est qu'un fichier ignoré ne laisse aucune trace.",
 "FolderStore attrape les erreurs d'écriture et de lecture : une préférence perdue ne doit pas "
 "empêcher l'application de démarrer ni de fonctionner.",
 "Le sélecteur est protégé par deux drapeaux (_pickerOpen, _scanning) car le portail de bureau "
 "refuse une seconde boîte de dialogue.",
 "Un changement de dossier pendant un scan est mémorisé (_rescanPending) et rejoué à la fin : "
 "l'interface ne montre jamais l'index d'un dossier déjà retiré.",
])

d.h1("7. Écarts restants")
d.bullets([
 "A5 : le dédoublonnage se fait sur le chemin normalisé, pas sur un hash de contenu. Deux copies "
 "du même fichier dans deux dossiers restent deux entrées ; le critère autorise explicitement "
 "cette variante.",
 "A5 : la validité du cache repose sur la taille et la date de modification. Un fichier réécrit "
 "sans changer ni l'une ni l'autre garderait ses anciennes métadonnées jusqu'à la prochaine "
 "modification réelle ; le cas est rare et un rescan complet reste possible en supprimant "
 "library.json.",
 "La page Paramètres n'implémente que la section « Dossiers de musique » de la maquette : le "
 "partage et l'identité appartiennent aux US réseau (#12 à #16).",
 "Le dossier introuvable est signalé dans les Paramètres et dans le compteur, sans fenêtre "
 "modale au lancement : le critère A4 ne demande pas de dialogue bloquant.",
])
d.h1("8. Comment vérifier")
d.bullets([
 "Compilation : dotnet build ProjetVlc.sln depuis la racine (ou ./run.sh).",
 "Lancement : dotnet run --project src/ProjetVlc.",
 "Scénario de recette de l'issue : créer un dossier Test contenant a.mp3, note.txt, sous/b.flac et "
 "sous/deep/c.m4a, cliquer sur Importer et choisir Test ; la liste doit contenir trois morceaux et "
 "ignorer note.txt.",
 "A3 : Paramètres puis « Ajouter un dossier » ; la liste de la vue bibliothèque se met à jour sans "
 "redémarrage. « Retirer » fait disparaître les morceaux du dossier.",
 "A4 : ajouter un dossier, le renommer hors de l'application, relancer ; la ligne passe en "
 "« Dossier introuvable » avec « Corriger » et les autres dossiers restent indexés.",
 "A5 : relancer l'application ; la bibliothèque et la liste des dossiers sont identiques, et un "
 "fichier atteint par deux dossiers n'apparaît qu'une fois.",
 "Cache : au premier lancement library.json est créé dans le profil utilisateur ; aux lancements "
 "suivants la liste s'affiche sans ouvrir aucun fichier audio.",
 "Invalidation : modifier un fichier (touch) puis relancer ; seul ce fichier est réanalysé.",
 "A6 : importer un dossier d'environ 1000 fichiers ; la fenêtre reste manipulable et le texte "
 "passe de « Analyse : 25 / 1000 fichiers » à 100 %.",
 "Dédoublonnage : réimporter le même dossier ; le compteur de morceaux ne doit pas augmenter.",
 "Recherche : saisir un titre sans accent ; les morceaux accentués correspondants doivent rester affichés.",
])

d.h1("9. Références")
d.bullets([
 "Issue : https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/9",
 "Maquettes : Doc/maquettes/bibliotheque.png et Doc/maquettes/parametres.png",
 "Conventions : AGENTS.md, sections 4 (maquettes) et 5 (code).",
])

build(d, "09-import-dossiers")

# ————————————————————————-- #10
d = Doc(10,
        "Documentation technique — Issue #10 (US2)",
        "Bibliothèque : consulter les contenus locaux avec les attributs du CdC",
        ".NET 8 — Avalonia 11.3.22 — TagLibSharp 2.3.0 — branche develop, commit cb3cf7d")

d.h1("1. Objet du document")
d.p("Ce document décrit la façon dont l'écran « Ma musique » expose les attributs d'un morceau "
    "(titre, artiste, année, durée, taille), les formats employés, les états d'affichage et le "
    "filtrage. Les critères B1 à B5 de l'issue sont repris au §7 avec leur état réel.")

d.h1("2. Modèle de données")
d.p("Un morceau importé est représenté par l'enregistrement immuable Track. Les six valeurs brutes "
    "viennent du scan ; les quatre propriétés d'affichage sont calculées à la lecture et ne sont "
    "jamais stockées, ce qui évite tout risque d'incohérence entre la donnée et son rendu.")
d.code('''public sealed record Track(
    string FilePath,
    string Title,
    string Artist,
    int? Year,
    TimeSpan? Duration,
    long SizeBytes)
{
    public string ArtistText => string.IsNullOrWhiteSpace(Artist) ? "—" : Artist;
    public string YearText => Year is > 0 ? Year.Value.ToString() : "—";

    public string DurationText => Duration switch
    {
        null or { Ticks: 0 } => "—",
        { TotalHours: >= 1 } value => value.ToString(@"h\\:mm\\:ss"),
        { } value => value.ToString(@"m\\:ss"),
    };

    public string SizeText => SizeBytes switch
    {
        >= 1024 * 1024 => $"{SizeBytes / 1024.0 / 1024.0:0.#} Mo",
        _ => $"{Math.Max(1, SizeBytes / 1024)} Ko",
    };
}''', "Models/Track.cs")

d.h1("3. Colonnes de la liste")
d.items([
 ("TITRE (3*)",
  "Binding Title, texte tronqué avec ellipse si la place manque. Si aucun tag de titre n'existe, "
  "le nom du fichier sans extension est utilisé."),
 ("ARTISTE (2*)",
  "Binding ArtistText : FirstPerformer du tag, ou un tiret cadratin quand le champ est vide."),
 ("ANNÉE (1*)",
  "Binding YearText : année du tag si elle est strictement positive, sinon un tiret cadratin."),
 ("DURÉE (1*)",
  "Binding DurationText : m:ss en dessous d'une heure, h:mm:ss au-delà, tiret si la durée est "
  "inconnue ou nulle."),
 ("TAILLE (1*)",
  "Binding SizeText : mégaoctets avec une décimale facultative au-delà de 1 Mo, kilooctets en "
  "dessous avec un minimum de 1 Ko."),
])
d.p("Les en-têtes et les lignes partagent la même définition de colonnes (3*, 2*, 1*, 1*, 1*), "
    "ce qui garantit l'alignement vertical sans DataGrid ni colonnes redimensionnables. La liste "
    "est un ItemsControl dans un ScrollViewer : le défilement est vertical uniquement.")

d.h1("4. Formats et culture")
d.p("Les tailles et les durées sont formatées avec la culture courante du système. Sur un poste "
    "configuré en français, 10,3 Mo s'écrit avec une virgule ; sur un poste configuré en anglais, "
    "avec un point. La durée n'est jamais arrondie à la seconde : TimeSpan.ToString affiche les "
    "secondes entières telles quelles.")
d.p("Point d'attention : le critère B2 demande un format mm:ss (07:09). Le code produit m:ss "
    "(7:09). L'écart est cosmétique mais réel et se corrige avec un format à deux chiffres ou un "
    "TimeSpan personnalisé.")

d.h1("5. États de la vue")
d.items([
 ("Bibliothèque vide",
  "EmptyState devient visible avec le titre « Aucun morceau pour l'instant » et l'indication "
  "« Cliquez sur « Importer » pour choisir un dossier de musique. ». Le composant contient deux "
  "TextBlock, pas de bouton : le bouton Importer reste celui de la barre d'actions."),
 ("Analyse en cours",
  "SummaryText affiche « Analyse des dossiers… » pendant le scan, sans pourcentage ni barre de "
  "progression."),
 ("Recherche sans résultat",
  "Le titre devient « Aucun résultat » et l'indication cite la saisie : « Aucun morceau ne "
  "correspond à « zzz ». »."),
 ("Fichier illisible",
  "Il n'existe pas d'état dédié. Un fichier corrompu reste ajouté, avec des tirets dans les "
  "colonnes concernées."),
])

d.h1("6. Recherche et compteurs")
d.p("Chaque frappe dans SearchBox déclenche RefreshView. La saisie est normalisée (FormD, marques "
    "retirées) puis comparée au titre, à l'artiste et au texte de l'année. Le résumé s'adapte : "
    "« Aucun morceau importé », « 3 résultats sur 12 morceaux » pendant une recherche, sinon "
    "« 12 morceaux · 2 dossiers analysés ». Les pluriels sont gérés par la fonction Count.")
d.code('''SummaryText.Text = _library.Count switch
{
    0 => "Aucun morceau importé",
    _ when needle.Length > 0 => $"{Count(_tracks.Count, "résultat", "résultats")} sur " +
                                $"{Count(_library.Count, "morceau", "morceaux")}",
    _ => $"{Count(_library.Count, "morceau", "morceaux")} · " +
         $"{Count(_folderCount, "dossier analysé", "dossiers analysés")}",
};''', "MainWindow.axaml.cs, RefreshView")

d.h1("7. Écarts avec les critères B1 à B5")
d.items([
 ("B1 — cinq colonnes visibles",
  "Conforme : TITRE, ARTISTE, ANNÉE, DURÉE, TAILLE dans cet ordre, sans défilement horizontal "
  "(MinWidth 900). La fenêtre démarre toutefois agrandie (WindowState = Maximized)."),
 ("B2 — formats mm:ss et Mo/Ko",
  "Partiel : les unités et les seuils sont respectés, mais la durée s'écrit m:ss et non mm:ss."),
 ("B3 — tags absents remplacés",
  "Partiel : le titre retombe sur le nom de fichier et l'année sur un tiret, mais l'artiste absent "
  "affiche un tiret au lieu de « Artiste inconnu »."),
 ("B4 — tri par en-tête et recherche",
  "Partiel : la recherche combinée fonctionne (titre, artiste, année) ; le tri par clic sur un "
  "en-tête n'existe pas. Le seul tri est alphabétique par titre, appliqué à l'import."),
 ("B5 — quatre états dédiés",
  "Partiel : trois états sur quatre ont un affichage propre (vide, analyse, sans résultat), "
  "l'état « fichier illisible » est absent."),
])

d.h1("8. Comment vérifier")
d.bullets([
 "Compilation : dotnet build ProjetVlc.sln.",
 "Lancement : dotnet run --project src/ProjetVlc, puis import d'un dossier contenant des tags "
 "complets, des tags partiels et un fichier corrompu.",
 "Colonnes : vérifier l'alignement des cinq en-têtes avec les lignes et l'absence de défilement "
 "horizontal à 1200 pixels de large.",
 "Formats : comparer la durée et la taille affichées avec celles du fichier (lecteur audio et "
 "gestionnaire de fichiers).",
 "Recherche : saisir « annees » pour retrouver « Années », puis une chaîne absente pour voir "
 "l'état « Aucun résultat ».",
])

d.h1("9. Références")
d.bullets([
 "Issue : https://github.com/BlackAngelTVdev/321_Projet-VLC/issues/10",
 "Maquette : Doc/maquettes/bibliotheque.png",
 "Code : src/ProjetVlc/Models/Track.cs, src/ProjetVlc/MainWindow.axaml et .axaml.cs",
 "Conventions : AGENTS.md, section 5 (code) et section 7 (documentation technique).",
])

build(d, "10-bibliotheque")
