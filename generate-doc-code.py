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
        if caption:
            self.b.append('.IP "\\s-2\\fI%s\\fP\\s+2" 10' % esc(caption))
        self.b.append(".nf")
        self.b.append(".ft CW")
        self.b.append(".ps -3")
        for raw in block.rstrip("\n").splitlines():
            if len(raw) <= 92:
                self.b.append(esc(raw))
                continue
            indent = raw[:len(raw) - len(raw.lstrip())]
            for piece in textwrap.wrap(raw, width=92, subsequent_indent=indent + "    ",
                                       break_long_words=False, break_on_hyphens=False):
                self.b.append(esc(piece))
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
        ".NET 8 — Avalonia 11.3.22 — TagLibSharp 2.3.0 — branche develop, commit cb3cf7d")

d.h1("1. Objet du document")
d.p("Ce document décrit le code réellement présent dans le dépôt pour l'issue #9 "
    "(US1, dossiers locaux). Il ne documente que ce qui est versionné : les parties de "
    "l'issue qui n'ont pas d'implémentation sont listées explicitement au §7 comme écarts, "
    "avec la raison.")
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
  "Non implémenté dans le code. La barre latérale affiche le libellé « Paramètres » sans vue "
  "associée ; seule la maquette Doc/maquettes/parametres.png existe."),
 ("A4 — dossier introuvable et action de correction",
  "Non implémenté. Les dossiers ne sont pas mémorisés, donc aucun dossier ne peut être signalé "
  "comme introuvable au lancement."),
 ("A5 — dédoublonnage et persistance",
  "Partiel. Le dédoublonnage existe par chemin complet normalisé, mais uniquement pendant la "
  "session : la bibliothèque est reconstruite à chaque lancement, donc rien ne persiste."),
 ("A6 — 1000 fichiers sans figer l'interface",
  "Partiel. Le balayage tourne hors du thread d'interface (Task.Run), mais il n'y a pas de barre "
  "de progression chiffrée : seul un texte « Analyse des dossiers… » s'affiche."),
])

d.h1("3. Fichiers concernés")
d.items([
 ("src/ProjetVlc/MainWindow.axaml",
  "Mise en page de l'écran « Ma musique » : barre d'actions (recherche, bouton Importer), "
  "en-têtes des cinq colonnes, liste liée à TrackList, état vide, compteurs, barre de lecture."),
 ("src/ProjetVlc/MainWindow.axaml.cs",
  "Logique de l'écran : gestion du clic sur Importer, fusion et dédoublonnage, tri, filtrage "
  "par la recherche, mise à jour des textes de résumé et de l'état vide."),
 ("src/ProjetVlc/Services/MusicLibrary.cs",
  "Service statique sans état : parcours récursif des dossiers et lecture des tags audio via "
  "TagLibSharp, avec repli sur le nom de fichier."),
 ("src/ProjetVlc/Models/Track.cs",
  "Enregistrement immuable d'un morceau importé, avec ses propriétés d'affichage dérivées."),
 ("src/ProjetVlc/ProjetVlc.csproj",
  "Cible net8.0, Avalonia 11.3.22 et référence TagLibSharp 2.3.0."),
])

d.h1("4. Déroulé d'un import")
d.bullets([
 "L'utilisateur clique sur « Importer ». OnImportClick ignore le clic si un sélecteur est déjà "
 "ouvert ou si un import est en cours (_pickerOpen, _importing) : le portail de bureau refuse "
 "deux boîtes de dialogue simultanées.",
 "OpenFolderPickerAsync est appelé avec AllowMultiple = true. Les chemins locaux sont extraits par "
 "TryGetLocalPath() ; une sélection vide arrête le traitement sans rien modifier.",
 "SummaryText affiche « Analyse des dossiers… », puis MusicLibrary.Scan(paths) est exécuté dans "
 "Task.Run : la lecture des tags fait des entrées/sorties disque et ne doit pas bloquer l'interface.",
 "Chaque morceau renvoyé est filtré par _knownFiles (HashSet insensible à la casse sur le chemin "
 "complet) avant d'être ajouté à la liste interne.",
 "La liste est triée par titre, la culture courante et sans tenir compte de la casse.",
 "_folderCount est incrémenté du nombre de dossiers choisis, puis RefreshView() recalcule le "
 "filtre, l'état vide et le texte de résumé.",
 "En cas d'échec du sélecteur (poste sans portail de bureau sous Linux), l'exception est convertie "
 "en message affiché dans SummaryText au lieu de faire tomber la fenêtre.",
])

d.h1("5. Détail du code")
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
    "le même fichier ne crée pas de seconde ligne.")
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

d.h1("6. Décisions et compromis")
d.bullets([
 "Track est un record immuable : la liste est reconstruite à chaque import ou recherche, donc "
 "aucune notification de changement n'est nécessaire et le code reste simple.",
 "Le balayage quitte le thread d'interface, mais la liste est remplie d'un bloc à la fin : "
 "l'affichage n'est pas incrémental.",
 "Les erreurs de fichier sont silencieuses par conception, pour que l'import aboutisse même sur "
 "une collection partiellement abîmée ; la contrepartie est qu'un fichier ignoré ne laisse aucune trace.",
 "L'état tient en mémoire : pas de base, pas de fichier de configuration, donc rien à migrer, mais "
 "rien ne survit au redémarrage.",
 "Le sélecteur est protégé par deux drapeaux (_pickerOpen, _importing) car le portail de bureau "
 "refuse une seconde boîte de dialogue.",
])

d.h1("7. Écarts connus avec l'issue")
d.bullets([
 "A3 : l'écran Paramètres n'existe pas dans le code (libellé inerte dans la barre latérale). "
 "Ajouter, retirer ou remplacer un dossier n'est donc pas possible ; seule la maquette est livrée.",
 "A4 : sans persistance des dossiers, un dossier renommé ou supprimé n'est jamais détecté.",
 "A5 : la persistance après redémarrage manque ; le dédoublonnage est correct mais limité à la session.",
 "A6 : pas de progression chiffrée, seulement le texte « Analyse des dossiers… ».",
])

d.h1("8. Comment vérifier")
d.bullets([
 "Compilation : dotnet build ProjetVlc.sln depuis la racine.",
 "Lancement : dotnet run --project src/ProjetVlc.",
 "Scénario de recette de l'issue : créer un dossier Test contenant a.mp3, note.txt, sous/b.flac et "
 "sous/deep/c.m4a, cliquer sur Importer et choisir Test ; la liste doit contenir trois morceaux et "
 "ignorer note.txt.",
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
