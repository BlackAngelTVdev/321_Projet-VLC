using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ProjetVlc.Models;
using ProjetVlc.Services;

namespace ProjetVlc;

// Main window; the visual layout lives in MainWindow.axaml.
public partial class MainWindow : Window
{
    private readonly List<Track> _library = [];
    private readonly ObservableCollection<Track> _tracks = [];
    private readonly ObservableCollection<LibraryFolder> _folders = [];
    private readonly Dictionary<string, LibraryEntry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ObservableCollection<PeerInfo> _peers = [];
    private readonly ObservableCollection<RemoteTrack> _catalogView = [];
    private readonly PeerNetworkService _network = new();
    private readonly DispatcherTimer _networkTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private IReadOnlyList<RemoteTrack> _remoteCatalog = [];
    private PeerInfo? _selectedPeer;
    private CancellationTokenSource? _catalogLoadCts;
    private bool _catalogLoading;
    private int _activeDownloads;
    private bool _pickerOpen;
    private bool _scanning;
    private bool _rescanPending;
    private string _sortColumn = "Title";
    private bool _sortDescending;

    // InitializeComponent() is generated from the XAML.
    public MainWindow()
    {
        InitializeComponent();
        TrackList.ItemsSource = _tracks;
        FolderList.ItemsSource = _folders;
        PeerList.ItemsSource = _peers;
        CatalogList.ItemsSource = _catalogView;
        RefreshView();
        RefreshFolders();

        _networkTimer.Tick += (_, _) => RefreshNetworkView();

        // The remembered folders are re-read once the window exists, so the
        // first scan can already show its progress.
        Opened += async (_, _) =>
        {
            await LoadFoldersAsync();
            StartNetwork();
        };
        Closed += (_, _) =>
        {
            _networkTimer.Stop();
            _catalogLoadCts?.Cancel();
            _network.Stop();
        };
    }

    // ————————————————————————— Navigation

    private enum Section
    {
        Library,
        Network,
        Settings,
    }

    private void OnLibraryNavClick(object? sender, RoutedEventArgs e) => ShowSection(Section.Library);

    private void OnNetworkNavClick(object? sender, RoutedEventArgs e) => ShowSection(Section.Network);

    private void OnSettingsNavClick(object? sender, RoutedEventArgs e) => ShowSection(Section.Settings);

    private void ShowSection(Section section)
    {
        var library = section == Section.Library;
        var network = section == Section.Network;
        var settings = section == Section.Settings;

        LibraryView.IsVisible = library;
        NetworkView.IsVisible = network;
        SettingsView.IsVisible = settings;
        // Search, import and peer entry belong to their own screen: the
        // settings screen has no action bar.
        ActionBar.IsVisible = !settings;
        LibraryActions.IsVisible = library;
        NetworkActions.IsVisible = network;
        LibraryNav.Classes.Set("active", library);
        NetworkNav.Classes.Set("active", network);
        SettingsNav.Classes.Set("active", settings);

        if (network) RefreshNetworkView();
    }

    // ————————————————————————— Réseau

    private void StartNetwork()
    {
        _network.SetTrackCount(_library.Count);
        if (!_network.Start()) ShowNetworkNotice(_network.Error);
        _network.SetSharing(SharingToggle.IsChecked == true);
        _networkTimer.Start();
        RefreshNetworkView();
    }

    private void OnSharingChanged(object? sender, RoutedEventArgs e)
    {
        _network.SetSharing(SharingToggle.IsChecked == true);
        ShowNetworkNotice(null);
        RefreshNetworkView();
    }

    private async void OnRefreshNetworkClick(object? sender, RoutedEventArgs e)
    {
        _network.RefreshNow();
        RefreshNetworkView();

        if (_selectedPeer is null) return;
        var peer = _network.GetPeers().FirstOrDefault(candidate => candidate.Id == _selectedPeer.Id) ?? _selectedPeer;
        _selectedPeer = peer;
        await LoadCatalogAsync(peer, preserve: true);
    }

    private async void OnPeerClick(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border border || border.DataContext is not PeerInfo peer) return;
        if (!e.GetCurrentPoint(border).Properties.IsLeftButtonPressed) return;

        var live = _network.GetPeers().FirstOrDefault(candidate => candidate.Id == peer.Id) ?? peer;
        _selectedPeer = live;
        CatalogSelectHint.IsVisible = false;
        CatalogPanel.IsVisible = true;
        CatalogTitle.Text = $"Catalogue de « {live.Name} »";
        if (!string.IsNullOrEmpty(CatalogSearchBox.Text)) CatalogSearchBox.Text = string.Empty;

        _remoteCatalog = [];
        _catalogView.Clear();
        ShowCatalogNotice(null);
        await LoadCatalogAsync(live, preserve: false);
    }

    private void OnCatalogSearchChanged(object? sender, TextChangedEventArgs e) => RefreshCatalogView();

    private async void OnDownloadTrackClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not RemoteTrack track) return;
        if (_selectedPeer is null) return;

        var peer = _network.GetPeers().FirstOrDefault(candidate => candidate.Id == _selectedPeer.Id) ?? _selectedPeer;
        if (!peer.IsOnline)
        {
            ShowCatalogNotice("Pair hors ligne — impossible de télécharger.");
            return;
        }

        var extension = track.FormatText is { Length: > 0 } format && format != "—" && format.All(char.IsLetterOrDigit)
            ? format.ToLowerInvariant()
            : "bin";
        var suggested = $"{SanitizeFileName(track.ArtistText)} - {SanitizeFileName(track.TitleText)}.{extension}";

        string? destination;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = $"Enregistrer « {track.TitleText} »",
                SuggestedFileName = suggested,
                DefaultExtension = extension,
            });
            destination = file?.TryGetLocalPath();
        }
        catch (Exception exception)
        {
            ShowCatalogNotice($"Enregistrement impossible : {exception.Message}");
            return;
        }

        if (string.IsNullOrEmpty(destination)) return;

        _selectedPeer = peer;
        ShowCatalogNotice(null);
        _activeDownloads++;
        UpdateDownloadStatus();

        var progress = new Progress<double>(value =>
        {
            if (_activeDownloads <= 1)
                DownloadStatusText.Text = $"Téléchargement de « {track.TitleText} » : {Math.Round(value * 100)} %";
        });

        try
        {
            await _network.DownloadFileAsync(peer, track, destination, progress, CancellationToken.None);
            _activeDownloads--;
            DownloadStatusText.IsVisible = true;
            DownloadStatusText.Text = _activeDownloads > 0
                ? $"{Count(_activeDownloads, "téléchargement", "téléchargements")} en cours…"
                : $"« {track.TitleText} » téléchargé — SHA-256 vérifié.";
        }
        catch (Exception exception) when (exception is PeerUnavailableException or TimeoutException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            _activeDownloads--;
            UpdateDownloadStatus();
            ShowCatalogNotice($"Téléchargement impossible : {exception.Message}");
        }
    }

    private void UpdateDownloadStatus()
    {
        DownloadStatusText.IsVisible = _activeDownloads > 0;
        if (_activeDownloads > 0)
            DownloadStatusText.Text = _activeDownloads == 1
                ? "Téléchargement en cours…"
                : $"{Count(_activeDownloads, "téléchargement", "téléchargements")} en cours…";
    }

    // Titles come from remote tags: never let them pick a path on this disk.
    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Select(ch => invalid.Contains(ch) || ch is '/' or '\\' ? '_' : ch).ToArray()).Trim();
        if (cleaned is "." or ".." || cleaned.Length == 0) return "morceau";
        return cleaned;
    }

    private async Task LoadCatalogAsync(PeerInfo peer, bool preserve)
    {
        _catalogLoadCts?.Cancel();
        _catalogLoadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _catalogLoadCts = cts;
        _catalogLoading = true;

        CatalogLoadingBar.IsVisible = true;
        CatalogStatusText.IsVisible = true;
        CatalogStatusText.Text = "Chargement du catalogue…";
        ShowCatalogNotice(null);
        if (!preserve)
        {
            _remoteCatalog = [];
            _catalogView.Clear();
            CatalogEmptyHint.Text = "Chargement du catalogue…";
            CatalogEmptyHint.IsVisible = true;
        }

        try
        {
            var catalog = await _network.FetchCatalogAsync(peer, cts.Token);
            if (cts.IsCancellationRequested) return;

            _remoteCatalog = catalog;
            _catalogLoading = false;
            CatalogLoadingBar.IsVisible = false;
            RefreshCatalogView();
            if (catalog.Count == 0) ShowCatalogNotice("Ce pair ne partage aucun morceau.");
        }
        catch (OperationCanceledException)
        {
            // Selection changed or the window closed while the request was in flight.
        }
        catch (Exception exception) when (exception is PeerUnavailableException or TimeoutException or InvalidDataException)
        {
            if (cts.IsCancellationRequested) return;
            _catalogLoading = false;
            CatalogLoadingBar.IsVisible = false;
            var offline = !_network.GetPeers().Any(candidate => candidate.Id == peer.Id && candidate.IsOnline);
            ShowCatalogNotice(offline
                ? "Pair hors ligne — le catalogue n'a pas pu être chargé."
                : "Le pair ne répond plus — réessayez avec « Actualiser ».");
            RefreshCatalogView();
        }
        finally
        {
            if (ReferenceEquals(_catalogLoadCts, cts))
            {
                _catalogLoading = false;
                CatalogLoadingBar.IsVisible = false;
            }
        }
    }

    private void RefreshCatalogView()
    {
        var query = (CatalogSearchBox.Text ?? string.Empty).Trim();
        var needle = Normalize(query);

        var visible = new List<RemoteTrack>(_remoteCatalog.Count);
        foreach (var track in _remoteCatalog)
        {
            if (needle.Length > 0
                && !Normalize($"{track.TitleText} {track.ArtistText} {track.FormatText}").Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            visible.Add(track);
        }

        _catalogView.Clear();
        foreach (var track in visible) _catalogView.Add(track);

        if (!_catalogLoading)
        {
            CatalogStatusText.IsVisible = _remoteCatalog.Count > 0 || needle.Length > 0;
            CatalogStatusText.Text = needle.Length > 0
                ? $"{Count(visible.Count, "résultat", "résultats")} sur {Count(_remoteCatalog.Count, "morceau", "morceaux")}"
                : _remoteCatalog.Count > 0 ? Count(_remoteCatalog.Count, "morceau", "morceaux") : string.Empty;
        }

        CatalogEmptyHint.IsVisible = visible.Count == 0;
        if (visible.Count == 0)
        {
            CatalogEmptyHint.Text = _catalogLoading
                ? "Chargement du catalogue…"
                : _selectedPeer is null
                    ? "Sélectionnez une médiathèque pour consulter son catalogue."
                    : _remoteCatalog.Count == 0
                        ? "Aucun morceau à afficher."
                        : $"Aucun morceau ne correspond à « {query} ».";
        }
    }

    private void ShowCatalogNotice(string? message)
    {
        CatalogNotice.Text = message ?? string.Empty;
        CatalogNotice.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void OnAddManualPeerClick(object? sender, RoutedEventArgs e)
    {
        var input = (ManualPeerBox.Text ?? string.Empty).Trim();
        if (input.Length == 0) return;

        if (!_network.AddManualPeer(input, out var error))
        {
            ShowNetworkNotice(error);
            return;
        }

        ManualPeerBox.Text = string.Empty;
        ShowNetworkNotice(null);
        RefreshNetworkView();
    }

    private void ShowNetworkNotice(string? message)
    {
        NetworkNotice.Text = message ?? string.Empty;
        NetworkNotice.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void RefreshNetworkView()
    {
        var peers = _network.GetPeers();
        if (!_peers.SequenceEqual(peers))
        {
            _peers.Clear();
            foreach (var peer in peers) _peers.Add(peer);
        }

        NetworkEmptyHint.IsVisible = _peers.Count == 0;

        if (_selectedPeer is not null)
        {
            var live = _peers.FirstOrDefault(candidate => candidate.Id == _selectedPeer.Id);
            if (live is not null) _selectedPeer = live;
        }
    }

    // ————————————————————————— Dossiers mémorisés

    private async Task LoadFoldersAsync()
    {
        _folders.Clear();
        foreach (var path in FolderStore.Load())
            _folders.Add(new LibraryFolder(path, Directory.Exists(path)));

        RefreshFolders();

        // The cached library is shown first, so the window is usable while the
        // files are checked in the background.
        ShowCachedLibrary();
        await RescanAsync();
    }

    private async void OnImportClick(object? sender, RoutedEventArgs e)
    {
        var paths = await PickFoldersAsync(multiple: true, "Choisir un ou plusieurs dossiers de musique");
        if (paths is null) return;

        if (AddFolders(paths)) await RescanAsync();
    }

    private async void OnAddFolderClick(object? sender, RoutedEventArgs e)
    {
        var paths = await PickFoldersAsync(multiple: false, "Choisir un dossier de musique");
        if (paths is null) return;

        if (AddFolders(paths)) await RescanAsync();
    }

    private async void OnRemoveFolderClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not LibraryFolder folder) return;

        _folders.Remove(folder);
        SaveFolders();
        RefreshFolders();
        await RescanAsync();
    }

    // A missing folder is replaced, not removed: the user keeps the intention of
    // indexing that music, only its location changed.
    private async void OnFixFolderClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not LibraryFolder folder) return;

        var paths = await PickFoldersAsync(multiple: false, $"Remplacer « {folder.Path} »");
        if (paths is null) return;

        var index = _folders.IndexOf(folder);
        if (index < 0) return;

        _folders[index] = new LibraryFolder(Path.GetFullPath(paths[0]), Directory.Exists(paths[0]));
        SaveFolders();
        await RescanAsync();
    }

    // The cache trusts size and date: a tag edited without changing either one
    // stays invisible, so the user needs a way to force the full read.
    private async void OnRebuildCacheClick(object? sender, RoutedEventArgs e)
    {
        _cache.Clear();
        await Task.Run(() => LibraryStore.Save([]));
        await RescanAsync();
    }

    private bool AddFolders(IEnumerable<string> paths)
    {
        var changed = false;

        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            if (_folders.Any(folder => string.Equals(folder.Path, full, StringComparison.OrdinalIgnoreCase))) continue;

            _folders.Add(new LibraryFolder(full, Directory.Exists(full)));
            changed = true;
        }

        if (changed)
        {
            SaveFolders();
            RefreshFolders();
        }

        return changed;
    }

    private void SaveFolders() => FolderStore.Save(_folders.Select(folder => folder.Path));

    private void RefreshFolders() => FolderEmptyHint.IsVisible = _folders.Count == 0;

    private async Task<IReadOnlyList<string>?> PickFoldersAsync(bool multiple, string title)
    {
        // The desktop portal refuses a second dialog while one is open.
        if (_pickerOpen || _scanning) return null;
        _pickerOpen = true;

        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = multiple,
            });

            var paths = folders.Select(folder => folder.TryGetLocalPath()).OfType<string>().ToList();
            return paths.Count == 0 ? null : paths;
        }
        catch (Exception exception)
        {
            // Without a desktop portal the Linux picker cannot open: report it
            // in place of the counter instead of letting the window crash.
            SummaryText.Text = $"Sélection impossible : {exception.Message}";
            return null;
        }
        finally
        {
            _pickerOpen = false;
        }
    }

    // ————————————————————————— Scan

    // Every folder change rebuilds the whole library from the remembered
    // folders: no incremental bookkeeping, and the screen is always the truth.
    private async Task RescanAsync()
    {
        if (_scanning)
        {
            // A folder changed while scanning: replay once the current scan ends,
            // otherwise the list would show tracks of a folder already removed.
            _rescanPending = true;
            return;
        }

        _scanning = true;

        try
        {
            do
            {
                _rescanPending = false;
                RefreshFolderStatus();

                var existing = _folders.Where(folder => folder.Exists).Select(folder => folder.Path).ToList();
                if (existing.Count == 0)
                {
                    ApplyEntries([]);
                    await Task.Run(() => LibraryStore.Save([]));
                }
                else
                {
                    SetScanState(true, "Analyse des dossiers…");

                    // The cache is handed to the scan: unchanged files (same size
                    // and date) are kept without opening them, so a launch costs a
                    // directory walk instead of a tag read per file.
                    var progress = new Progress<ScanProgress>(ShowScanProgress);
                    var cached = _cache;
                    var entries = await Task.Run(() => MusicLibrary.Refresh(existing, cached, progress));

                    await Task.Run(() => LibraryStore.Save(entries));
                    ApplyEntries(entries);
                }

                SetScanState(false, null);
                RefreshView();
            }
            while (_rescanPending);
        }
        finally
        {
            _scanning = false;
        }
    }

    // ————————————————————————— Cache de la bibliothèque

    // Loaded before the disk is touched: on a normal launch the list is on
    // screen immediately and the scan only confirms it.
    private void ShowCachedLibrary()
    {
        ApplyEntries(LibraryStore.Load().Where(entry => IsUnderKnownFolder(entry.FilePath)));
        RefreshView();
    }

    private void ApplyEntries(IEnumerable<LibraryEntry> entries)
    {
        _cache.Clear();
        _library.Clear();

        foreach (var entry in entries)
        {
            // One file reachable from two folders must still be indexed once.
            if (!_cache.TryAdd(entry.FilePath, entry)) continue;
            _library.Add(entry.ToTrack());
        }

        _network.SetTrackCount(_library.Count);
        _network.SetSharedFolders(_folders.Where(folder => folder.Exists).Select(folder => folder.Path));
        _network.SetCatalog(_library.Select(track => new SharedTrack(
            new RemoteTrack(
                CatalogId(track.FilePath),
                track.Title,
                track.Artist,
                CatalogFormat(track.FilePath),
                track.SizeBytes),
            track.FilePath)));
    }

    private static string CatalogId(string filePath) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filePath)))[..16].ToLowerInvariant();

    private static string CatalogFormat(string filePath)
    {
        var extension = Path.GetExtension(filePath).TrimStart('.');
        return extension.Length == 0 ? "—" : extension.ToUpperInvariant();
    }

    private bool IsUnderKnownFolder(string file)
    {
        foreach (var folder in _folders)
        {
            if (!folder.Exists) continue;
            if (file.StartsWith(folder.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    // A folder can disappear while the application runs: re-reading the disk
    // keeps the settings list and the library consistent.
    private void RefreshFolderStatus()
    {
        for (var index = 0; index < _folders.Count; index++)
        {
            var path = _folders[index].Path;
            var exists = Directory.Exists(path);
            if (_folders[index].Exists != exists) _folders[index] = new LibraryFolder(path, exists);
        }
    }

    private void SetScanState(bool scanning, string? message)
    {
        ScanProgress.IsVisible = scanning;
        ScanProgress.IsIndeterminate = scanning;

        if (message is not null) SummaryText.Text = message;
    }

    private void ShowScanProgress(ScanProgress progress)
    {
        ScanProgress.IsVisible = true;
        ScanProgress.IsIndeterminate = false;
        ScanProgress.Value = progress.Total == 0 ? 0 : progress.Done * 100.0 / progress.Total;
        SummaryText.Text = $"Analyse : {progress.Done} / {progress.Total} fichiers";
    }

    // ————————————————————————— Bibliothèque

    // The search box filters the list on every keystroke; the import list itself stays intact.
    private void OnSearchChanged(object? sender, TextChangedEventArgs e) => RefreshView();

    // A click sorts on a column, a second click on the same column reverses it.
    private void OnSortClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not string column) return;

        if (_sortColumn == column)
        {
            _sortDescending = !_sortDescending;
        }
        else
        {
            _sortColumn = column;
            _sortDescending = false;
        }

        RefreshView();
    }

    private void RefreshView()
    {
        var query = (SearchBox.Text ?? string.Empty).Trim();
        var needle = Normalize(query);

        // Search and sort combine: filter first, then order the visible rows.
        var visible = new List<Track>(_library.Count);
        foreach (var track in _library)
        {
            // The criteria ask for title and artist, nothing else.
            if (needle.Length > 0
                && !Normalize($"{track.Title} {track.ArtistText}").Contains(needle, StringComparison.OrdinalIgnoreCase))
                continue;

            visible.Add(track);
        }

        visible.Sort((left, right) => _sortDescending ? Compare(right, left) : Compare(left, right));

        _tracks.Clear();
        foreach (var track in visible) _tracks.Add(track);

        EmptyState.IsVisible = visible.Count == 0;
        if (visible.Count == 0)
        {
            var emptyLibrary = _library.Count == 0;
            EmptyTitle.Text = emptyLibrary ? "Aucun morceau pour l'instant" : "Aucun résultat";
            EmptyHint.Text = emptyLibrary
                ? "Cliquez sur « Importer » pour choisir un dossier de musique."
                : $"Aucun morceau ne correspond à « {query} ».";
        }

        // The import button of the empty state only belongs to an empty library.
        EmptyImportButton.IsVisible = _library.Count == 0;
        UpdateHeaderLabels();

        SummaryText.Text = _library.Count switch
        {
            0 => "Aucun morceau importé",
            _ when needle.Length > 0 => $"{Count(_tracks.Count, "résultat", "résultats")} sur {Count(_library.Count, "morceau", "morceaux")}",
            _ => $"{Count(_library.Count, "morceau", "morceaux")} · {Count(_folders.Count, "dossier", "dossiers")}",
        };

        // A missing folder must stay visible from the library screen too, not
        // only on the settings page.
        var missing = _folders.Count(folder => folder.IsMissing);
        if (missing > 0)
            SummaryText.Text += $" · {Count(missing, "dossier introuvable", "dossiers introuvables")}";
    }

    private int Compare(Track left, Track right) => _sortColumn switch
    {
        "Artist" => string.Compare(left.ArtistText, right.ArtistText, StringComparison.CurrentCultureIgnoreCase),
        "Year" => Nullable.Compare(left.Year, right.Year),
        "Duration" => Nullable.Compare(left.Duration, right.Duration),
        "Size" => left.SizeBytes.CompareTo(right.SizeBytes),
        _ => string.Compare(left.Title, right.Title, StringComparison.CurrentCultureIgnoreCase),
    };

    // The active column carries an arrow, so the current order is visible.
    private void UpdateHeaderLabels()
    {
        Label(TitleHeader, "TITRE", "Title");
        Label(ArtistHeader, "ARTISTE", "Artist");
        Label(YearHeader, "ANNÉE", "Year");
        Label(DurationHeader, "DURÉE", "Duration");
        Label(SizeHeader, "TAILLE", "Size");
    }

    private void Label(Button header, string text, string column) =>
        header.Content = _sortColumn == column ? text + (_sortDescending ? " ▼" : " ▲") : text;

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
