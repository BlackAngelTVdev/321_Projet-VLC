using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using ProjetVlc.Models;
using ProjetVlc.Services;

namespace ProjetVlc;

// Main window; the visual layout lives in MainWindow.axaml.
public partial class MainWindow : Window
{
    private readonly List<Track> _library = [];
    private readonly ObservableCollection<Track> _tracks = [];
    private readonly HashSet<string> _knownFiles = new(StringComparer.OrdinalIgnoreCase);
    private int _folderCount;
    private bool _pickerOpen;
    private bool _importing;

    // InitializeComponent() is generated from the XAML.
    public MainWindow()
    {
        InitializeComponent();
        TrackList.ItemsSource = _tracks;
        RefreshView();
    }

    // Importing is the only way the library grows: the user picks one or more
    // folders and every audio file below them joins the list once.
    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        // The desktop portal refuses a second dialog while one is open.
        if (_pickerOpen || _importing) return;
        _pickerOpen = true;

        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choisir un ou plusieurs dossiers de musique",
                AllowMultiple = true,
            });

            var paths = folders.Select(folder => folder.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count == 0) return;

            _importing = true;
            SummaryText.Text = "Analyse des dossiers…";

            // Tag reading hits the disk, so the scan runs off the UI thread.
            var scanned = await Task.Run(() => MusicLibrary.Scan(paths).ToList());

            foreach (var track in scanned)
            {
                if (!_knownFiles.Add(track.FilePath)) continue;
                _library.Add(track);
            }

            _library.Sort((left, right) => string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase));
            _folderCount += paths.Count;
            RefreshView();
        }
        catch (Exception exception)
        {
            // Without a desktop portal the Linux picker cannot open: report it
            // in place of the counter instead of letting the window crash.
            SummaryText.Text = $"Import impossible : {exception.Message}";
        }
        finally
        {
            _pickerOpen = false;
            _importing = false;
        }
    }

    // The search box filters the list on every keystroke; the import list itself stays intact.
    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => RefreshView();

    private void RefreshView()
    {
        var query = (SearchBox.Text ?? string.Empty).Trim();
        var needle = Normalize(query);

        _tracks.Clear();
        foreach (var track in _library)
        {
            if (needle.Length == 0 || Normalize($"{track.Title} {track.Artist} {track.YearText}").Contains(needle, StringComparison.OrdinalIgnoreCase))
                _tracks.Add(track);
        }

        EmptyState.IsVisible = _tracks.Count == 0;
        if (_tracks.Count == 0)
        {
            var emptyLibrary = _library.Count == 0;
            EmptyTitle.Text = emptyLibrary ? "Aucun morceau pour l'instant" : "Aucun résultat";
            EmptyHint.Text = emptyLibrary
                ? "Cliquez sur « Importer » pour choisir un dossier de musique."
                : $"Aucun morceau ne correspond à « {query} ».";
        }

        SummaryText.Text = _library.Count switch
        {
            0 => "Aucun morceau importé",
            _ when needle.Length > 0 => $"{Count(_tracks.Count, "résultat", "résultats")} sur {Count(_library.Count, "morceau", "morceaux")}",
            _ => $"{Count(_library.Count, "morceau", "morceaux")} · {Count(_folderCount, "dossier analysé", "dossiers analysés")}",
        };
    }

    private static string Count(int count, string singular, string plural) =>
        $"{count} {(count > 1 ? plural : singular)}";

    // Accents and case must not hide a track: "annees" finds "Années".
    private static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        }

        return builder.ToString();
    }
}
