using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Streams;
using Windows.UI;

namespace CoboltStreamWinUI;

public sealed partial class MainPage : Page
{
    private const string BaseUrl = "https://bmyp389.github.io/CoboltStream/";
    private const string CatalogUrl = BaseUrl + "catalog.json";
    private const string VariousUrl = BaseUrl + "various-artists.json";
    private const string AvatarUrl = BaseUrl + "covers/avatar.jpg";
    private const string FallbackBio = "Original tracks, demos, and releases — hosted and streamed directly.";
    private const string SubmissionInbox = "cobolt.stream.au@gmail.com";
    private const string LatestReleaseUrl = "https://api.github.com/repos/BMYP389/CoboltStream-WinUI/releases/latest";

    // Playlists stay on this PC, outside the app folder, so updates never erase them.
    private static readonly string PlaylistFolder = AppStorage.Folder;
    private static readonly string PlaylistPath = AppStorage.PlaylistsPath;
    private static readonly string SessionPath = AppStorage.SessionPath;

    private const string UpdaterScript = """
param(
    [int]$ProcessId,
    [string]$SourceDir,
    [string]$TargetDir,
    [string]$ExeName,
    [string]$UpdateDir,
    [string]$LogPath
)
$ErrorActionPreference = "Stop"
# Leave the app folder so Windows can move the old app folder aside.
Set-Location -LiteralPath ([System.IO.Path]::GetTempPath())
$backupDir = Join-Path $UpdateDir "backup"
$movedAside = $false
$proc = $null
try {
    $running = Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
    if ($running) { try { $running.WaitForExit(30000) | Out-Null } catch { } }
    Start-Sleep -Milliseconds 1200
    # Keep the old version in a backup folder until the new version starts well.
    if (Test-Path -LiteralPath $backupDir) { Remove-Item -LiteralPath $backupDir -Recurse -Force }
    Move-Item -LiteralPath $TargetDir -Destination $backupDir
    $movedAside = $true
    New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
    Copy-Item -Path (Join-Path $SourceDir "*") -Destination $TargetDir -Recurse -Force
    # Keep the Inno Setup uninstaller files so uninstall still works after an in-app update.
    foreach ($unins in @(Get-ChildItem -LiteralPath $backupDir -Filter "unins*.*" -File -ErrorAction SilentlyContinue)) {
        Copy-Item -LiteralPath $unins.FullName -Destination (Join-Path $TargetDir $unins.Name) -Force
    }
    $proc = Start-Process -FilePath (Join-Path $TargetDir $ExeName) -WorkingDirectory $TargetDir -PassThru
    $ok = $false
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 1000
        if ($proc.HasExited) { break }
        $proc.Refresh()
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.MainWindowTitle.Length -gt 0) { $ok = $true; break }
    }
    if (-not $ok) { throw "The new version did not start correctly." }
    "Copied update from $SourceDir to $TargetDir and restarted $ExeName." | Set-Content -Path $LogPath -Encoding UTF8
    try { Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
} catch {
    $reason = $_.Exception.Message
    try { if ($proc -and -not $proc.HasExited) { $proc.Kill() } } catch { }
    Start-Sleep -Milliseconds 800
    if ($movedAside) {
        try {
            if (Test-Path -LiteralPath $TargetDir) { Remove-Item -LiteralPath $TargetDir -Recurse -Force -ErrorAction SilentlyContinue }
            Move-Item -LiteralPath $backupDir -Destination $TargetDir
        } catch { }
    }
    ("Update failed: " + $reason) | Set-Content -Path $LogPath -Encoding UTF8
    try { Start-Process -FilePath (Join-Path $TargetDir $ExeName) -WorkingDirectory $TargetDir } catch { }
}
Start-Sleep -Milliseconds 1500
try { Remove-Item -Path $UpdateDir -Recurse -Force -ErrorAction SilentlyContinue } catch { }
try { Remove-Item -Path $PSCommandPath -Force -ErrorAction SilentlyContinue } catch { }
""";

    private static readonly SolidColorBrush WhiteBrush = Rgb(255, 255, 255, 255);
    private static readonly SolidColorBrush SecondaryBrush = Rgb(255, 255, 255, 0xA6);
    private static readonly SolidColorBrush TertiaryBrush = Rgb(255, 255, 255, 0x80);
    private static readonly SolidColorBrush AccentTextBrush = Rgb(0x8F, 0xB4, 0xFF, 255);
    private static readonly SolidColorBrush HoverBrush = Rgb(255, 255, 255, 0x0F);
    private static readonly SolidColorBrush AccentSoftBrush = Rgb(0x2F, 0x6B, 0xFF, 0x26);
    private static readonly SolidColorBrush TransparentBrush = Rgb(0, 0, 0, 0);

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly MediaPlayer _player = new();
    private readonly Dictionary<string, (Border Row, TextBlock Title, TextBlock Duration, string Length)> _rows = new();

    private List<Track> _tracks = new();
    private List<Track> _various = new();
    private readonly List<Playlist> _playlists = new();
    private string? _selectedPlaylistId;
    private List<Track> _visible = new();
    private List<Track> _queue = new();
    private string _artist = "P389";
    private string _bio = FallbackBio;
    private string _genre = "All";
    private string _trackSort = "newest";
    private string _variousGenre = "All";
    private string _variousSort = "newest";
    private string _allGenre = "All";
    private string _allSort = "newest";
    private string _albumSort = "newest";
    private string? _selectedAlbum;
    private string _view = "artist";
    private Track? _current;
    private string? _updateUrl;
    private string? _updateAssetUrl;
    private string? _updateAssetName;
    private string? _updateChecksumUrl;
    private string? _updateTag;
    private bool _updateBusy;
    private bool _updateFallback;
    private string _repeatMode = "off";
    private double _pendingSeekSeconds = -1;
    private PlayerSession? _session;
    private bool _sessionRestored;
    private readonly DispatcherTimer _sessionTimer;
    private readonly DispatcherTimer _seekTimer;
    private bool _seekDragging;
    private bool _seekSuppress;
    private bool _isPlaying;
    private bool _loaded;
    private readonly HttpClient _downloadHttp = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly HashSet<string> _downloadsInFlight = new();
    private bool _muted;
    private int _miniX = -1;
    private int _miniY = -1;
    private bool _miniOpen;
    private double _lastPositionSeconds;
    private double _lastDurationSeconds;

    public MainPage()
    {
        InitializeComponent();

        _player.AutoPlay = true;
        _player.Volume = 0.8;
        _player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(OnTrackEnded);
        _player.MediaOpened += (_, _) => DispatcherQueue.TryEnqueue(ApplyPendingSeek);
        // Turn off the player's own media panel handling. It ignores our button
        // flags and title, so the media panel is controlled by hand below.
        _player.CommandManager.IsEnabled = false;
        _player.SystemMediaTransportControls.IsEnabled = true;
        _player.SystemMediaTransportControls.IsPlayEnabled = true;
        _player.SystemMediaTransportControls.IsPauseEnabled = true;
        _player.SystemMediaTransportControls.IsNextEnabled = true;
        _player.SystemMediaTransportControls.IsPreviousEnabled = true;
        _player.SystemMediaTransportControls.ButtonPressed += OnMediaButtonPressed;

        SubmitDatePicker.Date = DateTimeOffset.Now;

        _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _sessionTimer.Tick += (_, _) => { if (_current != null) { UpdateTimeline(); SaveSession(); } };
        _sessionTimer.Start();

        _seekTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _seekTimer.Tick += (_, _) => UpdateSeekUi();
        _seekTimer.Start();

        App.Player = this;

        LoadPlaylists();
        JumpList.Update(OrderedPlaylists());
        LoadSession();
        ApplySavedSettings();
        UpdateRepeatUi();
        PlaylistStorageText.Text = "Saved on this PC only: " + PlaylistPath;

        Loaded += async (_, _) =>
        {
            if (App.MainAppWindow != null)
            {
                App.MainAppWindow.Closed += (_, _) => SaveSession();
                App.MainAppWindow.AppWindow.Closing += (_, _) => SaveSession();
            }
            await LoadCatalogAsync();
            App.MarkPlayerReady();
            if (_miniOpen) OpenMiniWindow(false);
            _ = CheckForUpdatesAsync();
        };
    }

    // ---------------------------------------------------------------- updates

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.UserAgent.ParseAdd("CoboltStreamWinUI");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode) return;
            string json = await response.Content.ReadAsStringAsync();
            var release = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.GitHubRelease);
            if (release == null || string.IsNullOrWhiteSpace(release.TagName)) return;

            string tag = release.TagName.Trim().TrimStart('v', 'V');
            if (!Version.TryParse(tag, out var latest)) return;
            var current = typeof(MainPage).Assembly.GetName().Version ?? new Version(1, 0, 0, 0);
            if (!IsNewer(Version4(latest), Version4(current))) return;
            if (string.IsNullOrWhiteSpace(release.HtmlUrl)) return;

            // An install failure from last time always shows; a skipped version stays hidden.
            string failure = ReadUpdateFailure();
            if (failure.Length == 0 && string.Equals(ReadSkippedTag(), tag, StringComparison.OrdinalIgnoreCase)) return;

            _updateUrl = release.HtmlUrl;
            _updateTag = tag;
            var asset = release.Assets?.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl)
                && (a.Name ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            _updateAssetUrl = asset?.BrowserDownloadUrl;
            _updateAssetName = asset?.Name ?? "";
            var checksum = release.Assets?.FirstOrDefault(a =>
                !string.IsNullOrWhiteSpace(a.BrowserDownloadUrl)
                && string.Equals((a.Name ?? "").Trim(), "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
            _updateChecksumUrl = checksum?.BrowserDownloadUrl;
            UpdateDownloadButton.Content = string.IsNullOrEmpty(_updateAssetUrl) ? "Open release page" : "Update now";
            AutomationProperties.SetName(UpdateDownloadButton,
                string.IsNullOrEmpty(_updateAssetUrl) ? "Open release page" : "Install update");
            AutoUpdateButton_Reset();
            string currentText = $"{current.Major}.{current.Minor}.{Math.Max(0, current.Build)}";
            UpdateNoticeText.Text = $"Version {tag} is available. You have {currentText}.";
            UpdateNotesText.Text = ShortReleaseNotes(release.Body);
            UpdateNotesText.Visibility = string.IsNullOrEmpty(UpdateNotesText.Text) ? Visibility.Collapsed : Visibility.Visible;
            UpdateNotice.Visibility = Visibility.Visible;

            // The updater script rolls back and restarts the old app when the new version fails.
            if (failure.Length > 0)
            {
                _updateFallback = true;
                UpdateDownloadButton.Content = "Open release page";
                AutomationProperties.SetName(UpdateDownloadButton, "Open release page");
                UpdateNoticeText.Text = $"Could not install the update. {failure} Open the release page and update by hand.";
            }
        }
        catch
        {
            // The update check is optional; the app still works when GitHub is unreachable.
        }
    }

    private static Version Version4(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static bool IsNewer(Version latest, Version current) => latest > current;

    private void AutoUpdateButton_Reset()
    {
        _updateBusy = false;
        _updateFallback = false;
        UpdateDownloadButton.IsEnabled = true;
    }

    private string ReadUpdateFailure()
    {
        try
        {
            string logPath = Path.Combine(PlaylistFolder, "update.log");
            if (!File.Exists(logPath)) return "";
            string text = File.ReadAllText(logPath).Trim();
            File.Delete(logPath);
            const string prefix = "Update failed: ";
            return text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                ? text.Substring(prefix.Length).Trim()
                : "";
        }
        catch
        {
            return "";
        }
    }

    private static string ReadSkippedTag()
    {
        try
        {
            return File.Exists(AppStorage.UpdateSkipPath) ? File.ReadAllText(AppStorage.UpdateSkipPath).Trim() : "";
        }
        catch
        {
            return "";
        }
    }

    private static string ShortReleaseNotes(string? body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        var lines = body.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Select(l => l.TrimStart('*', '#', '-').Trim().Replace("**", ""))
            .Where(l => l.Length > 0)
            .ToList();
        string text = string.Join("\n", lines);
        const int max = 420;
        if (text.Length > max) text = text.Substring(0, max).TrimEnd() + "…";
        return text;
    }

    private void UpdateLaterButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_updateTag))
        {
            try { AppStorage.WriteAllTextSafe(AppStorage.UpdateSkipPath, _updateTag!); } catch { }
        }
        UpdateNotice.Visibility = Visibility.Collapsed;
    }

    private async Task<string> FetchExpectedUpdateHashAsync()
    {
        if (string.IsNullOrEmpty(_updateChecksumUrl) || string.IsNullOrEmpty(_updateAssetName))
            throw new InvalidOperationException("This release does not include a SHA-256 checksum.");
        string text = await _http.GetStringAsync(_updateChecksumUrl);
        foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            int split = line.IndexOfAny(new[] { ' ', '\t' });
            if (split <= 0) continue;
            string hash = line[..split].Trim();
            string name = line[split..].Trim().TrimStart('*');
            if (name.Contains('/') || name.Contains('\\')) name = Path.GetFileName(name);
            if (hash.Length == 64 && hash.All(c => Uri.IsHexDigit(c))
                && string.Equals(name, _updateAssetName, StringComparison.OrdinalIgnoreCase))
                return hash;
        }
        throw new InvalidOperationException("The release checksum does not list the update zip.");
    }

    private static async Task<string> ComputeFileSha256Async(string path)
    {
        await using var stream = File.OpenRead(path);
        byte[] hash = await SHA256.HashDataAsync(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private async void UpdateDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_updateBusy) return;
        if (_updateFallback || string.IsNullOrEmpty(_updateAssetUrl))
        {
            if (string.IsNullOrEmpty(_updateUrl)) return;
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri(_updateUrl)); } catch { }
            return;
        }

        _updateBusy = true;
        UpdateDownloadButton.IsEnabled = false;
        try
        {
            if (string.IsNullOrEmpty(_updateChecksumUrl) || string.IsNullOrEmpty(_updateAssetName))
                throw new InvalidOperationException("This release does not include a SHA-256 checksum.");
            SaveSession();
            string updateRoot = Path.Combine(PlaylistFolder, "update");
            if (Directory.Exists(updateRoot)) Directory.Delete(updateRoot, true);
            Directory.CreateDirectory(updateRoot);
            string zipPath = Path.Combine(updateRoot, "update.zip");
            string extractDir = Path.Combine(updateRoot, "new");

            UpdateNoticeText.Text = $"Downloading version {_updateTag}...";
            using (var response = await _http.GetAsync(_updateAssetUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var input = await response.Content.ReadAsStreamAsync();
                await using var output = File.Create(zipPath);
                await input.CopyToAsync(output);
            }

            UpdateNoticeText.Text = $"Verifying version {_updateTag}...";
            try
            {
                string expectedHash = await FetchExpectedUpdateHashAsync();
                string actualHash = await ComputeFileSha256Async(zipPath);
                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The update file failed its SHA-256 checksum check.");
            }
            catch
            {
                try { if (Directory.Exists(updateRoot)) Directory.Delete(updateRoot, true); } catch { }
                throw;
            }

            UpdateNoticeText.Text = $"Unpacking version {_updateTag}...";
            ZipFile.ExtractToDirectory(zipPath, extractDir);
            string exeName = Path.GetFileName(Environment.ProcessPath ?? "CoboltStreamWinUI.exe");
            string? newExe = Directory.GetFiles(extractDir, exeName, SearchOption.AllDirectories)
                .OrderBy(p => p.Length)
                .FirstOrDefault();
            if (newExe == null) throw new InvalidOperationException($"The update file does not contain {exeName}.");
            string newDir = Path.GetDirectoryName(newExe)!;
            string appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(appDir) || !Directory.Exists(appDir))
                throw new InvalidOperationException("Could not find the app folder.");

            string scriptPath = Path.Combine(Path.GetTempPath(), $"coboltstream-update-{Guid.NewGuid():N}.ps1");
            File.WriteAllText(scriptPath, UpdaterScript);
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            foreach (var arg in new[]
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", scriptPath,
                "-ProcessId", Environment.ProcessId.ToString(),
                "-SourceDir", newDir,
                "-TargetDir", appDir,
                "-ExeName", exeName,
                "-UpdateDir", updateRoot,
                "-LogPath", Path.Combine(PlaylistFolder, "update.log"),
            }) psi.ArgumentList.Add(arg);
            Process.Start(psi);

            try { if (File.Exists(AppStorage.UpdateSkipPath)) File.Delete(AppStorage.UpdateSkipPath); } catch { }
            UpdateNoticeText.Text = $"Version {_updateTag} is downloaded. Restarting to finish the update...";
            await Task.Delay(1000);
            App.ExitApplication();
        }
        catch (Exception ex)
        {
            _updateBusy = false;
            _updateFallback = true;
            UpdateDownloadButton.IsEnabled = true;
            UpdateDownloadButton.Content = "Open release page";
            AutomationProperties.SetName(UpdateDownloadButton, "Open release page");
            UpdateNoticeText.Text = $"Could not install the update. {ex.Message} Open the release page and update by hand.";
        }
    }

    // ---------------------------------------------------------------- catalog

    private async Task LoadCatalogAsync()
    {
        LoadingPanel.Visibility = Visibility.Visible;
        ErrorPanel.Visibility = Visibility.Collapsed;
        TracksSection.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Collapsed;
        PageHeader.Visibility = Visibility.Collapsed;
        SidebarStatusText.Text = "Loading catalog...";
        WelcomeStatusText.Text = "Loading the live catalog...";

        try
        {
            var sw = Stopwatch.StartNew();
            string json = await _http.GetStringAsync(CatalogUrl);
            string? variousJson = null;
            try { variousJson = await _http.GetStringAsync(VariousUrl); } catch { }
            sw.Stop();
            SaveCatalogCache(json, variousJson);
            ApplyCatalog(json, variousJson);
            SidebarStatusText.Text = $"Live catalog · {_tracks.Count} tracks · {sw.ElapsedMilliseconds} ms";
            WelcomeStatusText.Text = $"Live catalog ready · {_tracks.Count} tracks · {_various.Count} on Various Artists";
        }
        catch (Exception ex)
        {
            if (TryApplyCachedCatalog())
            {
                SidebarStatusText.Text = $"Offline catalog · {_tracks.Count} tracks";
                WelcomeStatusText.Text = $"Offline catalog · {_tracks.Count} tracks";
                return;
            }
            LoadingPanel.Visibility = Visibility.Collapsed;
            ErrorPanel.Visibility = Visibility.Visible;
            ErrorText.Text = "Could not load the catalog from the site.\n" + ex.Message;
            SidebarStatusText.Text = "Offline";
            PageHeader.Visibility = Visibility.Visible;
            PageTitle.Text = _artist;
            PageSubtitle.Text = "The catalog could not be loaded.";
            WelcomeStatusText.Text = "Could not reach the site. Open the app and try again.";
        }
    }

    private void ApplyCatalog(string json, string? variousJson)
    {
        var catalog = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.Catalog) ?? new Catalog();

        _tracks = catalog.Tracks ?? new List<Track>();
        _artist = string.IsNullOrWhiteSpace(catalog.Profile?.Name) ? "P389" : catalog.Profile!.Name;
        _bio = string.IsNullOrWhiteSpace(catalog.Profile?.Bio) ? FallbackBio : catalog.Profile!.Bio!;
        _various = new List<Track>();
        if (variousJson != null)
        {
            try
            {
                var v = JsonSerializer.Deserialize(variousJson, CatalogJsonContext.Default.VariousArtistsFile);
                var ids = new HashSet<string>(_tracks.Select(t => t.Id));
                _various = (v?.Tracks ?? new List<Track>())
                    .Where(t => !string.IsNullOrEmpty(t.Id) && ids.Add(t.Id))
                    .ToList();
            }
            catch { }
        }
        _genre = "All";
        _variousGenre = "All";
        _allGenre = "All";
        _selectedAlbum = null;

        var avatar = new BitmapImage(new Uri(AvatarUrl));
        ArtistAvatar.Source = avatar;
        VariousAvatar.Source = avatar;
        ArtistNavText.Text = _artist;
        AutomationProperties.SetName(ArtistButton, _artist);
        WelcomeArtistTitle.Text = _artist;
        ArtistNameText.Text = _artist;
        ArtistBioText.Text = _bio;
        ArtistMetaText.Text = $"{_tracks.Count} track{(_tracks.Count == 1 ? "" : "s")} · {FormatTotal(_tracks)}";
        VariousCountText.Text = $"{_various.Count} track{(_various.Count == 1 ? "" : "s")}";
        _loaded = true;

        LoadingPanel.Visibility = Visibility.Collapsed;
        if (_tracks.Count == 0)
        {
            PageHeader.Visibility = Visibility.Visible;
            PageTitle.Text = _artist;
            PageSubtitle.Text = "The catalog is empty.";
            return;
        }
        ShowArtist();
        RestoreSession();
    }

    private static void SaveCatalogCache(string json, string? variousJson)
    {
        try
        {
            Directory.CreateDirectory(AppStorage.CacheFolder);
            AppStorage.WriteAllTextSafe(AppStorage.CatalogCachePath, json);
            if (variousJson != null) AppStorage.WriteAllTextSafe(AppStorage.VariousCachePath, variousJson);
        }
        catch
        {
            // Caching is optional; the live catalog still works.
        }
    }

    private bool TryApplyCachedCatalog()
    {
        try
        {
            if (!File.Exists(AppStorage.CatalogCachePath)) return false;
            string json = File.ReadAllText(AppStorage.CatalogCachePath);
            string? variousJson = File.Exists(AppStorage.VariousCachePath) ? File.ReadAllText(AppStorage.VariousCachePath) : null;
            ApplyCatalog(json, variousJson);
            return _loaded;
        }
        catch
        {
            return false;
        }
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e) => _ = LoadCatalogAsync();

    // ---------------------------------------------------------------- views

    private void ShowArtist(string? albumFilter = null)
    {
        _view = "artist";
        _selectedAlbum = albumFilter != null && _tracks.Any(t => t.Album == albumFilter) ? albumFilter : null;
        PageHeader.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Visible;
        ReleasesSection.Visibility = Visibility.Visible;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Collapsed;
        BuildAlbumsRow();
        BuildGenreFilters();
        ApplyArtistList();
        UpdateNavSelection();
    }

    private void ApplyArtistList()
    {
        IEnumerable<Track> query = _tracks;
        if (_selectedAlbum != null) query = query.Where(t => t.Album == _selectedAlbum);
        if (_genre != "All") query = query.Where(t => t.Genre == _genre);
        var items = _trackSort == "name"
            ? query.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList()
            : query.OrderByDescending(CreatedAt).ToList();

        bool hasAlbum = _selectedAlbum != null;
        ActiveAlbumChip.Visibility = hasAlbum ? Visibility.Visible : Visibility.Collapsed;
        if (hasAlbum)
        {
            ActiveAlbumChip.Content = $"Release: {_selectedAlbum}  ×";
            StylePill(ActiveAlbumChip, true);
        }

        ApplyList(items, "Tracks", "Your uploaded and hosted tracks ready to stream.");
        EmptyText.Text = "No tracks match.";
        ArtistPlayAllButton.IsEnabled = items.Count > 0;
        ArtistShuffleButton.IsEnabled = items.Count > 0;

        StylePill(ReleasesNewestButton, _albumSort == "newest");
        StylePill(ReleasesNameButton, _albumSort == "name");
    }

    private void ShowVarious()
    {
        if (!_loaded) return;
        _view = "various";
        _selectedAlbum = null;
        PageHeader.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Visible;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Collapsed;
        BuildGenreFilters();
        ApplyVariousList();
        UpdateNavSelection();
    }

    private void ShowAllTracks()
    {
        if (!_loaded) return;
        _view = "all";
        _selectedAlbum = null;
        PageHeader.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Collapsed;
        BuildGenreFilters();
        ApplyAllList();
        UpdateNavSelection();
    }

    private List<Track> AllTracks() => _tracks.Concat(_various)
        .GroupBy(t => t.Id)
        .Select(g => g.First())
        .ToList();

    private void ApplyAllList()
    {
        IEnumerable<Track> query = AllTracks();
        if (_allGenre != "All") query = query.Where(t => t.Genre == _allGenre);
        var items = _allSort == "name"
            ? query.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList()
            : query.OrderByDescending(CreatedAt).ToList();
        ApplyList(items, "All Tracks", $"Every track from {_artist} and Various Artists.");
        EmptyText.Text = "No tracks match.";
    }

    private void ApplyVariousList()
    {
        IEnumerable<Track> query = _various;
        if (_variousGenre != "All") query = query.Where(t => t.Genre == _variousGenre);
        var items = _variousSort == "name"
            ? query.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList()
            : query.OrderByDescending(CreatedAt).ToList();
        ApplyList(items, "Tracks", "Music from featured and contributing artists.");
        VariousPlayAllButton.IsEnabled = items.Count > 0;
    }

    private void BuildGenreFilters()
    {
        GenrePanel.Children.Clear();
        var source = _view == "various" ? _various : _view == "all" ? AllTracks() : _tracks;
        string current = _view == "various" ? _variousGenre : _view == "all" ? _allGenre : _genre;
        var genres = new List<string> { "All" };
        genres.AddRange(source.Select(t => t.Genre).Where(g => !string.IsNullOrWhiteSpace(g)).Distinct());
        foreach (string genre in genres)
        {
            string g = genre;
            var pill = MakePill(g, current == g);
            AutomationProperties.SetName(pill, $"Genre {g}");
            pill.Click += (_, _) =>
            {
                if (_view == "various")
                {
                    _variousGenre = g;
                    BuildGenreFilters();
                    ApplyVariousList();
                }
                else if (_view == "artist")
                {
                    _genre = g;
                    BuildGenreFilters();
                    ApplyArtistList();
                }
                else if (_view == "all")
                {
                    _allGenre = g;
                    BuildGenreFilters();
                    ApplyAllList();
                }
            };
            GenrePanel.Children.Add(pill);
        }

        string sort = _view == "various" ? _variousSort : _view == "all" ? _allSort : _trackSort;
        StylePill(TracksNewestButton, sort == "newest");
        StylePill(TracksNameButton, sort == "name");
    }

    private void BuildAlbumsRow()
    {
        AlbumsRow.Children.Clear();
        var names = _tracks.Select(t => t.Album)
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct()
            .ToList();
        var ordered = _albumSort == "name"
            ? names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList()
            : names.OrderByDescending(n => _tracks.Where(t => t.Album == n).Max(CreatedAt)).ToList();

        foreach (string album in ordered)
        {
            string name = album;
            var albumTracks = _tracks.Where(t => t.Album == name).ToList();
            if (albumTracks.Count == 0) continue;

            bool selected = _selectedAlbum == name;
            var cover = new Border
            {
                Width = 128,
                Height = 128,
                CornerRadius = new CornerRadius(10),
                Background = CoverBrush(albumTracks[0]),
            };
            var title = new TextBlock
            {
                Text = name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = WhiteBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 8, 0, 0),
            };
            var meta = new TextBlock
            {
                Text = $"{albumTracks.Count} track{(albumTracks.Count == 1 ? "" : "s")} · {FormatTotal(albumTracks)}",
                FontSize = 11.5,
                Foreground = SecondaryBrush,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var stack = new StackPanel();
            stack.Children.Add(cover);
            stack.Children.Add(title);
            stack.Children.Add(meta);

            var card = new Border
            {
                Width = 148,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10),
                Background = selected ? AccentSoftBrush : Rgb(255, 255, 255, 0x0F),
                BorderBrush = selected ? AccentTextBrush : TransparentBrush,
                BorderThickness = new Thickness(1),
                Child = stack,
            };
            var button = new Button
            {
                Padding = new Thickness(0),
                Background = TransparentBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                Content = card,
                Tag = name,
            };
            AutomationProperties.SetName(button, "Release " + name);
            button.Click += (_, _) => ToggleAlbumFilter(name);
            AlbumsRow.Children.Add(button);
        }
    }

    private void ToggleAlbumFilter(string album)
    {
        _selectedAlbum = _selectedAlbum == album ? null : album;
        BuildAlbumsRow();
        ApplyArtistList();
    }

    private void ApplySearch()
    {
        if (!_loaded) return;

        string q = (SearchBox.Text ?? "").Trim();
        if (q.Length == 0)
        {
            if (_view == "search") ShowArtist(_selectedAlbum);
            return;
        }

        _view = "search";
        PageHeader.Visibility = Visibility.Visible;
        PageTitle.Text = "Search";
        PageSubtitle.Text = $"Results for \"{q}\"";
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Collapsed;

        var matches = _tracks.Concat(_various)
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .Where(t => t.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || t.Album.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || t.Genre.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || (t.Artist ?? "").Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(CreatedAt)
            .ToList();
        ApplyList(matches, "Tracks", "Results from all pages of the catalog.");
        EmptyText.Text = "No tracks match.";
        UpdateNavSelection();
    }

    private void ApplyList(List<Track> items, string heading, string subheading)
    {
        _visible = items;
        _rows.Clear();
        TrackList.Children.Clear();

        TracksSection.Visibility = Visibility.Visible;
        TracksHeading.Text = heading;
        TracksSubheading.Text = subheading;
        TracksCount.Text = $"{items.Count} {(_view == "playlists" ? "song" : "track")}{(items.Count == 1 ? "" : "s")}";
        FiltersPanel.Visibility = _view == "artist" || _view == "various" || _view == "all" ? Visibility.Visible : Visibility.Collapsed;
        bool empty = items.Count == 0;
        EmptyText.Visibility = empty && _view != "various" ? Visibility.Visible : Visibility.Collapsed;
        VariousEmptyPanel.Visibility = empty && _view == "various" ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < items.Count; i++)
        {
            TrackList.Children.Add(MakeTrackRow(items[i], i + 1));
        }
    }

    private Border MakeTrackRow(Track t, int number)
    {
        string length = FormatTime(t.Duration);

        var num = new TextBlock
        {
            Text = number.ToString("00"),
            Width = 28,
            FontSize = 12,
            Foreground = TertiaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var cover = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(6),
            Background = CoverBrush(t),
        };

        var title = new TextBlock
        {
            Text = t.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = WhiteBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        string subLine;
        if (_view == "various")
        {
            subLine = $"{(string.IsNullOrEmpty(t.Artist) ? "Various Artist" : t.Artist)}  ·  {(string.IsNullOrEmpty(t.Album) ? "Single" : t.Album)}";
        }
        else if (_view == "all")
        {
            string artistName = string.IsNullOrEmpty(t.Artist)
                ? (_tracks.Any(x => x.Id == t.Id) ? _artist : "Various Artist")
                : t.Artist;
            subLine = $"{artistName}  ·  {(string.IsNullOrEmpty(t.Album) ? "Single" : t.Album)}";
        }
        else if (_view == "playlists")
        {
            string artistName = string.IsNullOrEmpty(t.Artist)
                ? (_tracks.Any(x => x.Id == t.Id) ? _artist : "Various Artist")
                : t.Artist;
            subLine = $"{artistName}  ·  {(string.IsNullOrEmpty(t.Album) ? "Single" : t.Album)}";
        }
        else
        {
            subLine = $"{t.Album}  ·  {t.Genre}";
        }
        var sub = new TextBlock
        {
            Text = subLine,
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var texts = new StackPanel
        {
            Margin = new Thickness(12, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 1,
        };
        texts.Children.Add(title);
        texts.Children.Add(sub);

        var duration = new TextBlock
        {
            Text = length,
            FontSize = 12.5,
            Foreground = SecondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 6, 0),
        };

        var action = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = t,
            Content = new FontIcon
            {
                Glyph = "\uE712",
                FontSize = 12,
                Foreground = AccentTextBrush,
            },
        };
        AutomationProperties.SetName(action, "Options for " + t.Title);
        ToolTipService.SetToolTip(action, "More options");
        action.Click += TrackActionButton_Click;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(num, 0);
        Grid.SetColumn(cover, 1);
        Grid.SetColumn(texts, 2);
        Grid.SetColumn(duration, 3);
        Grid.SetColumn(action, 4);
        grid.Children.Add(num);
        grid.Children.Add(cover);
        grid.Children.Add(texts);
        grid.Children.Add(duration);
        grid.Children.Add(action);

        var row = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Background = TransparentBrush,
            Tag = t,
            Child = grid,
        };
        row.Tapped += TrackRow_Tapped;
        row.PointerEntered += TrackRow_PointerEntered;
        row.PointerExited += TrackRow_PointerExited;

        _rows[t.Id] = (row, title, duration, length);
        StyleRow(t);
        return row;
    }

    private void StyleRow(Track t)
    {
        if (!_rows.TryGetValue(t.Id, out var parts)) return;
        bool isCurrent = _current != null && _current.Id == t.Id;
        parts.Title.Foreground = isCurrent ? AccentTextBrush : WhiteBrush;
        parts.Duration.Text = isCurrent ? (_isPlaying ? "Playing" : "Paused") : parts.Length;
        parts.Duration.Foreground = isCurrent ? AccentTextBrush : SecondaryBrush;
    }

    private void UpdateRowStates()
    {
        foreach (var track in _visible) StyleRow(track);
    }

    private void UpdateNavSelection()
    {
        ArtistButton.Background = _view == "artist" ? AccentSoftBrush : TransparentBrush;
        VariousArtistsButton.Background = _view == "various" ? AccentSoftBrush : TransparentBrush;
        AllTracksButton.Background = _view == "all" ? AccentSoftBrush : TransparentBrush;
        PlaylistsButton.Background = _view == "playlists" ? AccentSoftBrush : TransparentBrush;
        QueueButton.Background = _view == "queue" ? AccentSoftBrush : TransparentBrush;
        SubmitButton.Background = _view == "submit" ? AccentSoftBrush : TransparentBrush;
    }

    private static Button MakePill(string text, bool active)
    {
        var button = new Button { Content = text };
        StylePill(button, active);
        return button;
    }

    private static void StylePill(Button button, bool active)
    {
        button.FontSize = 11.5;
        button.FontWeight = FontWeights.SemiBold;
        button.CornerRadius = new CornerRadius(999);
        button.Padding = new Thickness(11, 4, 11, 4);
        button.MinWidth = 0;
        button.MinHeight = 0;
        button.BorderThickness = new Thickness(0);
        button.Background = active
            ? new SolidColorBrush(Color.FromArgb(255, 0x2F, 0x6B, 0xFF))
            : Rgb(255, 255, 255, 0x14);
        button.Foreground = active ? WhiteBrush : SecondaryBrush;
    }

    private static long CreatedAt(Track t)
    {
        string digits = new(t.Id.Where(char.IsDigit).ToArray());
        return long.TryParse(digits, out long value) ? value : 0;
    }

    // ---------------------------------------------------------------- events

    private void ArtistButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        if (_loaded) ShowArtist();
    }

    private void VariousArtistsButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        ShowVarious();
    }

    private void AllTracksButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        ShowAllTracks();
    }

    private void SubmitButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        ShowSubmit();
    }

    private void ShowSubmit()
    {
        _view = "submit";
        PageHeader.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        TracksSection.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Visible;
        PlaylistSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Collapsed;
        UpdateNavSelection();
    }

    // ---------------------------------------------------------------- submissions

    private async void SubmitGmailButton_Click(object sender, RoutedEventArgs e)
    {
        var errors = new List<string>();
        string title = SubmitTitleBox.Text.Trim();
        string artist = SubmitArtistBox.Text.Trim();
        string type = SelectedText(SubmitTypeBox);
        string genre = SelectedText(SubmitGenreBox);
        string date = SubmitDatePicker.Date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);

        if (title.Length == 0) errors.Add("Enter the track title.");
        if (artist.Length == 0) errors.Add("Enter the artist name.");
        if (type.Length == 0) errors.Add("Choose Single or Album.");
        if (genre.Length == 0) errors.Add("Choose a genre.");

        if (errors.Count > 0)
        {
            SubmitErrorPanel.Visibility = Visibility.Visible;
            SubmitErrorText.Text = string.Join("\n", errors);
            SubmitNextPanel.Visibility = Visibility.Collapsed;
            return;
        }
        SubmitErrorPanel.Visibility = Visibility.Collapsed;

        string subject = $"Music submission: {title} by {artist} ({type})";
        string body =
            "Hi CoboltStream team,\n\n" +
            "I would like to submit my music for consideration.\n\n" +
            $"Track title: {title}\n" +
            $"Release type: {type}\n" +
            $"Artist name: {artist}\n" +
            $"Genre: {genre}\n" +
            $"Release date: {date}\n\n" +
            "Thanks,\n" +
            artist;

        string url = BuildGmailUrl(SubmissionInbox, subject, body);
        SubmitLinkBox.Text = url;
        SubmitPreviewBox.Text = $"To: {SubmissionInbox}\nSubject: {subject}\n\n{body}";
        SubmitNextPanel.Visibility = Visibility.Visible;

        bool opened = false;
        try { opened = await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); } catch { }
        SubmitNextStatusText.Text = opened
            ? "Gmail opened in your browser with this email filled in. Attach your cover art and MP3 file in Gmail, then click Send."
            : "Could not open your browser. Copy the Gmail link below into your browser, then attach your cover art and MP3 file before you send.";
    }

    private async void OpenGmailAgainButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(SubmitLinkBox.Text)) return;
        try { await Windows.System.Launcher.LaunchUriAsync(new Uri(SubmitLinkBox.Text)); } catch { }
    }

    private void CopyLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(SubmitLinkBox.Text)) return;
        try
        {
            var package = new DataPackage();
            package.SetText(SubmitLinkBox.Text);
            Clipboard.SetContent(package);
        }
        catch { }
    }

    private void SubmitText_Changed(object sender, TextChangedEventArgs e) => ClearSubmitMessages();

    private void SubmitSelection_Changed(object sender, SelectionChangedEventArgs e) => ClearSubmitMessages();

    private void SubmitDate_Changed(object sender, DatePickerValueChangedEventArgs args) => ClearSubmitMessages();

    private void ClearSubmitMessages()
    {
        if (SubmitErrorPanel != null) SubmitErrorPanel.Visibility = Visibility.Collapsed;
        if (SubmitNextPanel != null) SubmitNextPanel.Visibility = Visibility.Collapsed;
    }

    private static string SelectedText(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "";

    private static string BuildGmailUrl(string to, string subject, string body) =>
        "https://mail.google.com/mail/?view=cm&fs=1" +
        "&to=" + Uri.EscapeDataString(to) +
        "&su=" + Uri.EscapeDataString(subject) +
        "&body=" + Uri.EscapeDataString(body);

    private void ArtistPlayAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_visible.Count > 0) PlayTrack(_visible[0], _visible);
    }

    private void ArtistShuffleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_visible.Count == 0) return;
        var random = new Random();
        var shuffled = _visible.OrderBy(_ => random.Next()).ToList();
        PlayTrack(shuffled[0], shuffled);
    }

    private void VariousPlayAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_visible.Count > 0) PlayTrack(_visible[0], _visible);
    }

    private void ReleasesNewestButton_Click(object sender, RoutedEventArgs e) => SetAlbumSort("newest");

    private void ReleasesNameButton_Click(object sender, RoutedEventArgs e) => SetAlbumSort("name");

    private void SetAlbumSort(string sort)
    {
        _albumSort = sort;
        if (_view != "artist") return;
        BuildAlbumsRow();
        StylePill(ReleasesNewestButton, _albumSort == "newest");
        StylePill(ReleasesNameButton, _albumSort == "name");
    }

    private void TracksNewestButton_Click(object sender, RoutedEventArgs e) => SetTrackSort("newest");

    private void TracksNameButton_Click(object sender, RoutedEventArgs e) => SetTrackSort("name");

    private void SetTrackSort(string sort)
    {
        if (_view == "various")
        {
            _variousSort = sort;
            BuildGenreFilters();
            ApplyVariousList();
        }
        else if (_view == "artist")
        {
            _trackSort = sort;
            BuildGenreFilters();
            ApplyArtistList();
        }
        else if (_view == "all")
        {
            _allSort = sort;
            BuildGenreFilters();
            ApplyAllList();
        }
    }

    private void ActiveAlbumChip_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedAlbum == null) return;
        _selectedAlbum = null;
        BuildAlbumsRow();
        ApplyArtistList();
    }

    private void WelcomeStartButton_Click(object sender, RoutedEventArgs e)
    {
        WelcomeOverlay.Visibility = Visibility.Collapsed;
    }

    private void ClearSearch()
    {
        if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Text = "";
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Focus(FocusState.Programmatic);
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplySearch();

    private void TrackRow_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (sender is Border border && border.Tag is Track track)
        {
            PlayTrack(track, _visible);
            e.Handled = true;
        }
    }

    private void TrackRow_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border) border.Background = HoverBrush;
    }

    private void TrackRow_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Border border) border.Background = TransparentBrush;
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => TogglePlayPause();

    private void TogglePlayPause()
    {
        if (_current == null)
        {
            var list = _visible.Count > 0 ? _visible : _tracks;
            if (list.Count > 0) PlayTrack(list[0], list);
            return;
        }

        if (_isPlaying)
        {
            _player.Pause();
            _isPlaying = false;
        }
        else
        {
            _player.Play();
            _isPlaying = true;
        }
        UpdateTransportUi();
        UpdateRowStates();
        SaveSession();
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => PlayPrevious();

    private void NextButton_Click(object sender, RoutedEventArgs e) => PlayNext();

    private void RepeatButton_Click(object sender, RoutedEventArgs e)
    {
        string next = _repeatMode == "off" ? "all" : _repeatMode == "all" ? "one" : "off";
        SetRepeatMode(next, true);
    }

    private static string NormalizeRepeat(string? mode) => mode is "all" or "one" ? mode : "off";

    private void SetRepeatMode(string mode, bool save)
    {
        _repeatMode = NormalizeRepeat(mode);
        UpdateRepeatUi();
        if (save) SaveSession();
    }

    private void UpdateRepeatUi()
    {
        string label = _repeatMode == "one" ? "Repeat: one song"
            : _repeatMode == "all" ? "Repeat: all songs"
            : "Repeat: off";
        bool on = _repeatMode != "off";
        RepeatIcon.Glyph = _repeatMode == "one" ? "\uE8ED" : "\uE8EE";
        RepeatIcon.Foreground = on ? AccentTextBrush : SecondaryBrush;
        RepeatButton.Background = on ? AccentSoftBrush : TransparentBrush;
        ToolTipService.SetToolTip(RepeatButton, label);
        AutomationProperties.SetName(RepeatButton, label);
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (double.IsNaN(e.NewValue)) return;
        _player.Volume = Math.Clamp((_muted ? 0.0 : e.NewValue) / 100.0, 0.0, 1.0);
        UpdateVolumeUi();
    }

    private void ApplyVolume()
    {
        double value = _muted ? 0 : VolumeSlider.Value;
        _player.Volume = Math.Clamp(value / 100.0, 0.0, 1.0);
    }

    private void UpdateVolumeUi()
    {
        VolumeIcon.Glyph = _muted || VolumeSlider.Value <= 0 ? "\uE74F" : "\uE767";
    }

    private void ToggleMute()
    {
        _muted = !_muted;
        ApplyVolume();
        UpdateVolumeUi();
        Status(_muted ? "Muted." : "Sound on.");
        SaveSession();
    }

    private void ApplySavedSettings()
    {
        var s = _session;
        double vol = s?.Volume ?? 80;
        if (double.IsNaN(vol) || vol < 0 || vol > 100) vol = 80;
        _muted = s?.Muted ?? false;
        VolumeSlider.Value = vol;
        ApplyVolume();
        UpdateVolumeUi();
        _miniX = s?.MiniX ?? -1;
        _miniY = s?.MiniY ?? -1;
        _miniOpen = s?.MiniOpen ?? false;
    }

    private void SeekSlider_PointerPressed(object sender, PointerRoutedEventArgs e) => _seekDragging = true;

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e) => _seekDragging = false;

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_seekSuppress || _current == null) return;
        SeekTo(e.NewValue);
    }

    private void SeekTo(double seconds)
    {
        if (_current == null) return;
        double duration = _lastDurationSeconds > 0 ? _lastDurationSeconds : _current.Duration;
        if (duration <= 0) duration = Math.Max(1, seconds);
        seconds = Math.Clamp(seconds, 0, duration);
        try { _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds); } catch { }
        _lastPositionSeconds = seconds;
        SeekTimeText.Text = FormatTime((int)seconds);
        UpdateTimeline();
        UpdateSeekUi();
        App.MiniWindow?.RefreshProgress();
    }

    private void SeekBy(double delta)
    {
        if (_current == null)
        {
            Status("Nothing is playing.");
            return;
        }
        double position = _lastPositionSeconds;
        if (position <= 0)
        {
            try { position = _player.PlaybackSession.Position.TotalSeconds; } catch { }
        }
        SeekTo(position + delta);
    }

    private void UpdateSeekUi()
    {
        if (_seekDragging || _seekSuppress) return;
        if (_current == null)
        {
            SeekTimeText.Text = "0:00";
            SeekDurationText.Text = "0:00";
            _lastPositionSeconds = 0;
            _lastDurationSeconds = 0;
            if (SeekSlider.IsEnabled || SeekSlider.Value != 0 || SeekSlider.Maximum != 1)
            {
                _seekSuppress = true;
                try
                {
                    SeekSlider.Maximum = 1;
                    SeekSlider.Value = 0;
                    SeekSlider.IsEnabled = false;
                }
                finally { _seekSuppress = false; }
            }
            App.MiniWindow?.RefreshProgress();
            return;
        }

        double duration = 0, position = 0;
        try
        {
            var playback = _player.PlaybackSession;
            duration = playback.NaturalDuration.TotalSeconds;
            position = playback.Position.TotalSeconds;
        }
        catch { }
        if (duration <= 0) duration = _current.Duration;
        if (position <= 0 && _pendingSeekSeconds > 0) position = _pendingSeekSeconds;
        if (duration <= 0) duration = 1;
        position = Math.Clamp(position, 0, duration);

        _seekSuppress = true;
        try
        {
            SeekSlider.Maximum = duration;
            SeekSlider.Value = position;
            SeekSlider.IsEnabled = true;
        }
        finally { _seekSuppress = false; }
        _lastPositionSeconds = position;
        _lastDurationSeconds = duration;
        SeekTimeText.Text = FormatTime((int)position);
        SeekDurationText.Text = FormatTime((int)duration);
        App.MiniWindow?.RefreshProgress();
    }

    private void MiniPlayerButton_Click(object sender, RoutedEventArgs e) => OpenMiniWindow(true);

    private void OpenMiniWindow(bool save)
    {
        if (App.MiniWindow == null)
        {
            var mini = new MiniPlayerWindow();
            App.MiniWindow = mini;
            mini.Activate();
            _miniOpen = true;
            if (save) SaveSession();
        }
        else
        {
            App.MiniWindow.Activate();
        }
    }

    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        bool ctrl = IsKeyDown(Windows.System.VirtualKey.Control);
        bool alt = IsKeyDown(Windows.System.VirtualKey.Menu);
        if (ctrl && !alt && e.Key == Windows.System.VirtualKey.F)
        {
            SearchBox.Focus(FocusState.Programmatic);
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (ctrl && !alt && e.Key == Windows.System.VirtualKey.Left)
        {
            if (!e.KeyStatus.WasKeyDown) { SeekBy(-5); Status("Skipped back 5 seconds."); }
            e.Handled = true;
            return;
        }
        if (ctrl && !alt && e.Key == Windows.System.VirtualKey.Right)
        {
            if (!e.KeyStatus.WasKeyDown) { SeekBy(5); Status("Skipped forward 5 seconds."); }
            e.Handled = true;
            return;
        }
        if (!ctrl && !alt && e.Key == Windows.System.VirtualKey.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                ClearSearch();
                Status("Search cleared.");
                e.Handled = true;
            }
            return;
        }
        if (ctrl || alt) return;

        var focused = FocusManager.GetFocusedElement(XamlRoot);
        bool inTextInput = focused is TextBox || focused is PasswordBox || focused is RichEditBox
            || focused is AutoSuggestBox || focused is ComboBox;
        if (!inTextInput && e.Key == Windows.System.VirtualKey.M)
        {
            if (!e.KeyStatus.WasKeyDown) ToggleMute();
            e.Handled = true;
            return;
        }
        if (inTextInput || focused is Slider)
            return;

        bool repeat = e.KeyStatus.WasKeyDown;
        switch (e.Key)
        {
            case Windows.System.VirtualKey.Space:
                if (repeat) { e.Handled = true; break; }
                TogglePlayPause();
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Left:
                if (repeat) { e.Handled = true; break; }
                PlayPrevious();
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Right:
                if (repeat) { e.Handled = true; break; }
                PlayNext();
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Up:
                SetVolume(VolumeSlider.Value + 5);
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Down:
                SetVolume(VolumeSlider.Value - 5);
                e.Handled = true;
                break;
        }
    }

    private static bool IsKeyDown(Windows.System.VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void SetVolume(double value)
    {
        double clamped = Math.Clamp(value, 0, 100);
        if (_muted && clamped > 0) _muted = false;
        VolumeSlider.Value = clamped;
        ApplyVolume();
        UpdateVolumeUi();
    }

    private void OnMediaButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    if (_current == null)
                    {
                        var list = _visible.Count > 0 ? _visible : _tracks;
                        if (list.Count > 0) PlayTrack(list[0], list);
                        break;
                    }
                    _player.Play();
                    _isPlaying = true;
                    UpdateTransportUi();
                    UpdateRowStates();
                    SaveSession();
                    break;
                case SystemMediaTransportControlsButton.Pause:
                    _player.Pause();
                    _isPlaying = false;
                    UpdateTransportUi();
                    UpdateRowStates();
                    SaveSession();
                    break;
                case SystemMediaTransportControlsButton.Next:
                    PlayNext();
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    PlayPrevious();
                    break;
            }
        });
    }

    // ---------------------------------------------------------------- playback

    private void PlayTrack(Track track, IEnumerable<Track>? queue = null)
    {
        var list = queue?.ToList() ?? _tracks;
        if (list.Count == 0) list = _tracks;
        if (!list.Any(t => t.Id == track.Id)) list = _tracks;
        _queue = list;
        _current = track;
        LoadAndPlay(track);
    }

    private void LoadAndPlay(Track track, bool autoplay = true, double startSeconds = -1)
    {
        try
        {
            _pendingSeekSeconds = autoplay ? -1 : startSeconds;
            _player.AutoPlay = autoplay;
            if (!autoplay) _player.Pause();
            string? cached = FindCachedAudio(track);
            Uri source = cached != null
                ? new Uri(Path.GetFullPath(cached))
                : new Uri(AbsoluteUrl(track.AudioUrl));
            _player.Source = MediaSource.CreateFromUri(source);
            if (cached == null) QueueAudioDownload(track);
            if (autoplay) _player.Play();
            _isPlaying = autoplay;
            UpdatePlayerUi(track);
            UpdateTransportUi();
            UpdateRowStates();
            UpdateMediaInfo(track);
            SaveSession();
        }
        catch (Exception ex)
        {
            SidebarStatusText.Text = "Playback error: " + ex.Message;
            _isPlaying = false;
            _pendingSeekSeconds = -1;
            UpdateTransportUi();
        }
    }

    private void ApplyPendingSeek()
    {
        if (_pendingSeekSeconds < 0) return;
        double seconds = _pendingSeekSeconds;
        _pendingSeekSeconds = -1;
        try { _player.PlaybackSession.Position = TimeSpan.FromSeconds(seconds); } catch { }
        UpdateTimeline();
    }

    private void OnTrackEnded()
    {
        if (_repeatMode == "one" && _current != null)
        {
            try
            {
                _player.PlaybackSession.Position = TimeSpan.Zero;
                _player.Play();
                _isPlaying = true;
                UpdateTransportUi();
                UpdateRowStates();
                return;
            }
            catch { }
        }
        if (_queue.Count == 0) return;
        int index = _current == null ? -1 : _queue.FindIndex(t => t.Id == _current.Id);
        if (_repeatMode != "all" && index >= 0 && index == _queue.Count - 1)
        {
            _player.Pause();
            _isPlaying = false;
            UpdateTransportUi();
            UpdateRowStates();
            SaveSession();
            return;
        }
        PlayNext();
    }

    private void PlayNext()
    {
        if (_queue.Count == 0) return;
        int index = _current == null ? -1 : _queue.FindIndex(t => t.Id == _current.Id);
        _current = _queue[(index + 1) % _queue.Count];
        LoadAndPlay(_current);
    }

    private void PlayPrevious()
    {
        if (_queue.Count == 0) return;
        int index = _current == null ? 0 : _queue.FindIndex(t => t.Id == _current.Id);
        _current = _queue[(index - 1 + _queue.Count) % _queue.Count];
        LoadAndPlay(_current);
    }

    private void UpdatePlayerUi(Track track)
    {
        PlayerTitle.Text = track.Title;
        PlayerArtist.Text = string.IsNullOrEmpty(track.Artist) ? _artist : track.Artist;
        PlayerCover.Background = CoverBrush(track);
        App.MiniWindow?.Refresh();
    }

    private void UpdateTransportUi()
    {
        PlayPauseIcon.Glyph = _isPlaying ? "\uE769" : "\uE768";
        try
        {
            _player.SystemMediaTransportControls.PlaybackStatus =
                _isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        }
        catch
        {
            // The media keys still work when the status update is unavailable.
        }
        UpdateTimeline();
        UpdateSeekUi();
        App.MiniWindow?.Refresh();
        if (_view == "queue") RefreshQueuePanel();
    }

    private void UpdateTimeline()
    {
        try
        {
            if (_current == null) return;
            var playback = _player.PlaybackSession;
            double duration = playback.NaturalDuration.TotalSeconds;
            if (duration <= 0) duration = _current.Duration;
            if (duration <= 0) return;
            double position = playback.Position.TotalSeconds;
            if (position <= 0 && _pendingSeekSeconds > 0) position = _pendingSeekSeconds;
            position = Math.Clamp(position, 0, duration);
            _player.SystemMediaTransportControls.UpdateTimelineProperties(
                new SystemMediaTransportControlsTimelineProperties
                {
                    StartTime = TimeSpan.Zero,
                    MinSeekTime = TimeSpan.Zero,
                    MaxSeekTime = TimeSpan.FromSeconds(duration),
                    EndTime = TimeSpan.FromSeconds(duration),
                    Position = TimeSpan.FromSeconds(position),
                });
        }
        catch
        {
            // The timeline is a bonus; playback still works without it.
        }
    }

    private void UpdateMediaInfo(Track track)
    {
        try
        {
            var smtc = _player.SystemMediaTransportControls;
            smtc.DisplayUpdater.Type = MediaPlaybackType.Music;
            smtc.DisplayUpdater.MusicProperties.Title = track.Title;
            smtc.DisplayUpdater.MusicProperties.Artist = string.IsNullOrEmpty(track.Artist) ? _artist : track.Artist;
            smtc.DisplayUpdater.MusicProperties.AlbumTitle = track.Album;
            smtc.DisplayUpdater.Thumbnail =
                RandomAccessStreamReference.CreateFromUri(new Uri(AbsoluteUrl(track.Cover)));
            smtc.DisplayUpdater.Update();
        }
        catch
        {
            // The media overlay is a bonus; playback still works without it.
        }
    }

    // ---------------------------------------------------------------- session

    private void LoadSession()
    {
        _session = null;
        try
        {
            if (!File.Exists(SessionPath)) return;
            _session = JsonSerializer.Deserialize(File.ReadAllText(SessionPath), CatalogJsonContext.Default.PlayerSession);
        }
        catch
        {
            // A damaged session file must not stop the app; start fresh.
            _session = null;
        }
    }

    private Track? ResolveTrackById(string id)
    {
        var live = AllTracks().FirstOrDefault(t => t.Id == id);
        if (live != null) return live;
        foreach (var playlist in _playlists)
        {
            var item = playlist.Tracks.FirstOrDefault(x => x.TrackId == id);
            if (item != null) return ResolvePlaylistTrack(item);
        }
        return null;
    }

    private void RestoreSession()
    {
        if (_sessionRestored || _session == null || !_loaded) return;
        _sessionRestored = true;
        var session = _session;

        SetRepeatMode(NormalizeRepeat(session.RepeatMode), false);
        if (!string.IsNullOrEmpty(session.SelectedPlaylistId) && _playlists.Any(p => p.Id == session.SelectedPlaylistId))
            _selectedPlaylistId = session.SelectedPlaylistId;

        if (string.IsNullOrEmpty(session.CurrentTrackId)) return;
        var current = ResolveTrackById(session.CurrentTrackId!);
        if (current == null) return;

        var queue = new List<Track>();
        foreach (var id in session.QueueIds ?? new List<string>())
        {
            var track = string.IsNullOrEmpty(id) ? null : ResolveTrackById(id);
            if (track != null && queue.All(t => t.Id != track.Id)) queue.Add(track);
        }
        if (queue.Count == 0 || queue.All(t => t.Id != current.Id)) queue = _tracks.ToList();
        _queue = queue;
        _current = current;

        if (session.View == "queue") ShowQueue();
        else if (session.View == "playlists" && _playlists.Count > 0) ShowPlaylists();

        double start = Math.Clamp(session.PositionSeconds, 0, Math.Max(0, current.Duration));
        LoadAndPlay(current, autoplay: false, startSeconds: start);
    }

    private void SaveSession()
    {
        try
        {
            Directory.CreateDirectory(PlaylistFolder);
            double position = 0;
            if (_current != null)
            {
                try { position = _player.PlaybackSession.Position.TotalSeconds; } catch { }
                if (position <= 0 && _pendingSeekSeconds > 0) position = _pendingSeekSeconds;
            }
            int wx = 0, wy = 0, ww = 0, wh = 0;
            if (App.MainAppWindow is MainWindow mw)
            {
                try
                {
                    var pos = mw.AppWindow.Position;
                    var size = mw.AppWindow.Size;
                    wx = pos.X; wy = pos.Y; ww = size.Width; wh = size.Height;
                }
                catch { }
            }
            var session = new PlayerSession
            {
                CurrentTrackId = _current?.Id,
                QueueIds = _queue.Select(t => t.Id).ToList(),
                PositionSeconds = position,
                View = _view,
                SelectedPlaylistId = _selectedPlaylistId,
                RepeatMode = _repeatMode,
                Volume = Math.Round(VolumeSlider.Value, 1),
                Muted = _muted,
                WindowX = wx,
                WindowY = wy,
                WindowWidth = ww,
                WindowHeight = wh,
                MiniX = _miniX,
                MiniY = _miniY,
                MiniOpen = _miniOpen,
            };
            string json = JsonSerializer.Serialize(session, CatalogJsonContext.Default.PlayerSession);
            string temp = SessionPath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, SessionPath, true);
        }
        catch
        {
            // Saving the session is optional; playback still works without it.
        }
    }

    // ---------------------------------------------------------------- playlists

    private void LoadPlaylists()
    {
        _playlists.Clear();
        try
        {
            if (!File.Exists(PlaylistPath)) return;
            var file = JsonSerializer.Deserialize(File.ReadAllText(PlaylistPath), CatalogJsonContext.Default.PlaylistFile);
            foreach (var p in file?.Playlists ?? new List<Playlist>())
            {
                if (p == null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name)) continue;
                p.Tracks ??= new List<PlaylistTrack>();
                SortPlaylist(p);
                _playlists.Add(p);
            }
        }
        catch
        {
            // A damaged playlist file must not stop the app; start with an empty list.
            _playlists.Clear();
        }
    }

    private bool SavePlaylists()
    {
        try
        {
            Directory.CreateDirectory(PlaylistFolder);
            string json = JsonSerializer.Serialize(
                new PlaylistFile { Playlists = _playlists }, CatalogJsonContext.Default.PlaylistFile);
            string temp = PlaylistPath + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, PlaylistPath, true);
            return true;
        }
        catch (Exception ex)
        {
            PlaylistStatusText.Text = "Could not save playlists: " + ex.Message;
            return false;
        }
    }

    private static void SortPlaylist(Playlist playlist) =>
        playlist.Tracks.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));

    private List<Playlist> OrderedPlaylists() =>
        _playlists.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private Playlist? CurrentPlaylist() =>
        _selectedPlaylistId == null ? null : _playlists.FirstOrDefault(p => p.Id == _selectedPlaylistId);

    private static PlaylistTrack SnapshotTrack(Track t) => new()
    {
        TrackId = t.Id,
        Title = t.Title,
        Artist = t.Artist,
        Album = t.Album,
        Genre = t.Genre,
        Duration = t.Duration,
        Cover = t.Cover,
        AudioUrl = t.AudioUrl,
    };

    // Use the live catalog entry when the track is still there; else use the saved copy.
    private Track ResolvePlaylistTrack(PlaylistTrack item)
    {
        var live = AllTracks().FirstOrDefault(t => t.Id == item.TrackId);
        if (live != null) return live;
        return new Track
        {
            Id = item.TrackId,
            Title = item.Title,
            Artist = item.Artist,
            Album = item.Album,
            Genre = item.Genre,
            Duration = item.Duration,
            Cover = item.Cover,
            AudioUrl = item.AudioUrl,
        };
    }

    private Playlist CreatePlaylist(string name, Track? firstTrack = null)
    {
        string baseName = name.Trim();
        string unique = baseName;
        int n = 2;
        while (_playlists.Any(p => string.Equals(p.Name, unique, StringComparison.OrdinalIgnoreCase)))
            unique = $"{baseName} ({n++})";
        var playlist = new Playlist { Id = Guid.NewGuid().ToString("N"), Name = unique };
        if (firstTrack != null) playlist.Tracks.Add(SnapshotTrack(firstTrack));
        SortPlaylist(playlist);
        _playlists.Add(playlist);
        SavePlaylists();
        JumpList.Update(OrderedPlaylists());
        return playlist;
    }

    private void Status(string message)
    {
        PlaylistStatusText.Text = message;
        SidebarStatusText.Text = message;
    }

    private void ShowPlaylists()
    {
        _view = "playlists";
        PageHeader.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Visible;
        QueueSection.Visibility = Visibility.Collapsed;
        if (_selectedPlaylistId == null || !_playlists.Any(p => p.Id == _selectedPlaylistId))
            _selectedPlaylistId = OrderedPlaylists().FirstOrDefault()?.Id;
        BuildPlaylistsPanel();
        ApplyPlaylistList();
        UpdateNavSelection();
    }

    private void BuildPlaylistsPanel()
    {
        PlaylistsPanel.Children.Clear();
        foreach (var playlist in OrderedPlaylists())
        {
            var p = playlist;
            bool selected = p.Id == _selectedPlaylistId;
            var texts = new StackPanel { Spacing = 1 };
            texts.Children.Add(new TextBlock
            {
                Text = p.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = WhiteBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 170,
            });
            texts.Children.Add(new TextBlock
            {
                Text = $"{p.Tracks.Count} song{(p.Tracks.Count == 1 ? "" : "s")}",
                FontSize = 11.5,
                Foreground = SecondaryBrush,
            });
            var button = new Button
            {
                Content = texts,
                Padding = new Thickness(14, 9, 14, 9),
                CornerRadius = new CornerRadius(12),
                Background = selected ? AccentSoftBrush : Rgb(255, 255, 255, 0x14),
                BorderBrush = selected ? AccentTextBrush : TransparentBrush,
                BorderThickness = new Thickness(1),
                Tag = p.Id,
            };
            AutomationProperties.SetName(button, "Playlist " + p.Name);
            button.Click += (_, _) =>
            {
                _selectedPlaylistId = p.Id;
                BuildPlaylistsPanel();
                ApplyPlaylistList();
            };
            PlaylistsPanel.Children.Add(button);
        }
    }

    private void ApplyPlaylistList()
    {
        var playlist = CurrentPlaylist();
        bool has = playlist != null;
        bool any = _playlists.Count > 0;
        PlaylistsScroll.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        PlaylistToolsPanel.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        PlaylistEmptyText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if (!has)
        {
            TracksSection.Visibility = Visibility.Collapsed;
            return;
        }
        var items = playlist!.Tracks.Select(ResolvePlaylistTrack).ToList();
        PlaylistPlayAllButton.IsEnabled = items.Count > 0;
        PlaylistShuffleButton.IsEnabled = items.Count > 0;
        ApplyList(items, playlist.Name,
            $"Saved on this PC only  ·  {items.Count} song{(items.Count == 1 ? "" : "s")} in alphabetical order");
        EmptyText.Text = "No songs in this playlist yet. Use the + button on any track to add songs.";
    }

    private void AddTrackToPlaylist(Track track, string playlistId)
    {
        var playlist = _playlists.FirstOrDefault(p => p.Id == playlistId);
        if (playlist == null) return;
        if (playlist.Tracks.Any(x => x.TrackId == track.Id))
        {
            Status($"'{track.Title}' is already in '{playlist.Name}'.");
            return;
        }
        playlist.Tracks.Add(SnapshotTrack(track));
        SortPlaylist(playlist);
        SavePlaylists();
        Status($"Added '{track.Title}' to '{playlist.Name}'.");
        if (_view == "playlists")
        {
            BuildPlaylistsPanel();
            ApplyPlaylistList();
        }
    }

    private void RemoveFromCurrentPlaylist(Track track)
    {
        var playlist = CurrentPlaylist();
        if (playlist == null) return;
        if (playlist.Tracks.RemoveAll(x => x.TrackId == track.Id) == 0) return;
        SavePlaylists();
        Status($"Removed '{track.Title}' from '{playlist.Name}'.");
        BuildPlaylistsPanel();
        ApplyPlaylistList();
    }

    private async Task<Playlist?> CreatePlaylistWithPromptAsync(Track track)
    {
        var box = new TextBox { PlaceholderText = "Playlist name" };
        AutomationProperties.SetName(box, "New playlist name");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "New playlist",
            Content = box,
            PrimaryButtonText = "Create",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return null;
        string name = box.Text.Trim();
        if (name.Length == 0) return null;
        var playlist = CreatePlaylist(name, track);
        Status($"Added '{track.Title}' to '{playlist.Name}'.");
        return playlist;
    }

    private void PlaylistsButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        ShowPlaylists();
    }

    private void CreatePlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        string name = PlaylistNameBox.Text.Trim();
        if (name.Length == 0)
        {
            Status("Type a playlist name first.");
            PlaylistNameBox.Focus(FocusState.Programmatic);
            return;
        }
        var playlist = CreatePlaylist(name);
        PlaylistNameBox.Text = "";
        _selectedPlaylistId = playlist.Id;
        Status($"Created playlist '{playlist.Name}'.");
        BuildPlaylistsPanel();
        ApplyPlaylistList();
    }

    private async void RenamePlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var playlist = CurrentPlaylist();
        if (playlist == null) return;
        var box = new TextBox { Text = playlist.Name, PlaceholderText = "Playlist name" };
        AutomationProperties.SetName(box, "Playlist name");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Rename playlist",
            Content = box,
            PrimaryButtonText = "Rename",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        string name = box.Text.Trim();
        if (name.Length == 0)
        {
            Status("Type a playlist name first.");
            return;
        }
        if (!string.Equals(name, playlist.Name, StringComparison.OrdinalIgnoreCase))
        {
            string unique = name;
            int n = 2;
            while (_playlists.Any(p => p.Id != playlist.Id && string.Equals(p.Name, unique, StringComparison.OrdinalIgnoreCase)))
                unique = $"{name} ({n++})";
            playlist.Name = unique;
            SavePlaylists();
            JumpList.Update(OrderedPlaylists());
            Status($"Renamed playlist to '{unique}'.");
        }
        BuildPlaylistsPanel();
        ApplyPlaylistList();
    }

    private async void ExportPlaylistsButton_Click(object sender, RoutedEventArgs e)
    {
        // Let the button click finish before the modal file dialog starts.
        await Task.Delay(150);
        try
        {
            IntPtr owner = App.MainAppWindow != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow) : IntPtr.Zero;
            string? path = FileDialog.ShowSave(owner, "Export playlists", "coboltstream-playlists.json");
            if (string.IsNullOrEmpty(path)) return;
            if (string.IsNullOrEmpty(Path.GetExtension(path))) path += ".json";
            string json = JsonSerializer.Serialize(new PlaylistFile { Playlists = _playlists }, CatalogJsonContext.Default.PlaylistFile);
            File.WriteAllText(path, json);
            Status($"Exported {_playlists.Count} playlist{(_playlists.Count == 1 ? "" : "s")}.");
        }
        catch (Exception ex)
        {
            Status("Could not export playlists: " + ex.Message);
        }
    }

    private async void ImportPlaylistsButton_Click(object sender, RoutedEventArgs e)
    {
        // Let the button click finish before the modal file dialog starts.
        await Task.Delay(150);
        try
        {
            IntPtr owner = App.MainAppWindow != null ? WinRT.Interop.WindowNative.GetWindowHandle(App.MainAppWindow) : IntPtr.Zero;
            string? path = FileDialog.ShowOpen(owner, "Import playlists");
            if (string.IsNullOrEmpty(path)) return;
            string json = File.ReadAllText(path);
            var imported = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.PlaylistFile);
            if (imported?.Playlists == null || imported.Playlists.Count == 0)
            {
                Status("No playlists found in that file.");
                return;
            }
            int added = 0;
            foreach (var src in imported.Playlists)
            {
                if (src == null || string.IsNullOrWhiteSpace(src.Name)) continue;
                string baseName = src.Name.Trim();
                string unique = baseName;
                int n = 2;
                while (_playlists.Any(p => string.Equals(p.Name, unique, StringComparison.OrdinalIgnoreCase)))
                    unique = $"{baseName} ({n++})";
                var playlist = new Playlist { Id = Guid.NewGuid().ToString("N"), Name = unique };
                foreach (var t in src.Tracks ?? new List<PlaylistTrack>())
                {
                    if (t == null || string.IsNullOrWhiteSpace(t.TrackId)) continue;
                    if (playlist.Tracks.Any(x => x.TrackId == t.TrackId)) continue;
                    playlist.Tracks.Add(new PlaylistTrack
                    {
                        TrackId = t.TrackId,
                        Title = t.Title ?? "",
                        Artist = t.Artist,
                        Album = t.Album ?? "",
                        Genre = t.Genre ?? "",
                        Duration = t.Duration,
                        Cover = t.Cover ?? "",
                        AudioUrl = t.AudioUrl ?? "",
                    });
                }
                SortPlaylist(playlist);
                _playlists.Add(playlist);
                added++;
            }
            if (added == 0)
            {
                Status("No playlists found in that file.");
                return;
            }
            SavePlaylists();
            JumpList.Update(OrderedPlaylists());
            _selectedPlaylistId ??= OrderedPlaylists().FirstOrDefault()?.Id;
            Status($"Imported {added} playlist{(added == 1 ? "" : "s")}.");
            if (_view == "playlists")
            {
                BuildPlaylistsPanel();
                ApplyPlaylistList();
            }
        }
        catch (Exception ex)
        {
            Status("Could not import playlists: " + ex.Message);
        }
    }

    private void PlaylistPlayAllButton_Click(object sender, RoutedEventArgs e)
    {
        if (_view == "playlists" && _visible.Count > 0) PlayTrack(_visible[0], _visible);
    }

    private void PlaylistShuffleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_view != "playlists" || _visible.Count == 0) return;
        var random = new Random();
        var shuffled = _visible.OrderBy(_ => random.Next()).ToList();
        PlayTrack(shuffled[0], shuffled);
    }

    private async void DeletePlaylistButton_Click(object sender, RoutedEventArgs e)
    {
        var playlist = CurrentPlaylist();
        if (playlist == null) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Delete playlist",
            Content = $"Delete '{playlist.Name}' and its {playlist.Tracks.Count} song{(playlist.Tracks.Count == 1 ? "" : "s")}? This cannot be undone.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        _playlists.Remove(playlist);
        _selectedPlaylistId = OrderedPlaylists().FirstOrDefault()?.Id;
        SavePlaylists();
        JumpList.Update(OrderedPlaylists());
        Status($"Deleted playlist '{playlist.Name}'.");
        BuildPlaylistsPanel();
        ApplyPlaylistList();
    }

    private void TrackActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not Track track) return;
        var flyout = new MenuFlyout();

        if (_view == "playlists")
        {
            var remove = new MenuFlyoutItem { Text = "Remove from playlist" };
            AutomationProperties.SetName(remove, "Remove " + track.Title + " from playlist");
            remove.Click += (_, _) => RemoveFromCurrentPlaylist(track);
            flyout.Items.Add(remove);
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        var playNext = new MenuFlyoutItem { Text = "Play next" };
        AutomationProperties.SetName(playNext, "Play " + track.Title + " next");
        playNext.Click += (_, _) => PlayNextInQueue(track);
        flyout.Items.Add(playNext);

        var addToQueue = new MenuFlyoutItem { Text = "Add to queue" };
        AutomationProperties.SetName(addToQueue, "Add " + track.Title + " to queue");
        addToQueue.Click += (_, _) => AddToQueue(track);
        flyout.Items.Add(addToQueue);

        var ordered = OrderedPlaylists();
        if (_view == "playlists" && CurrentPlaylist() is Playlist currentPlaylist)
            ordered = ordered.Where(p => p.Id != currentPlaylist.Id).ToList();
        if (ordered.Count > 0)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var playlist in ordered)
            {
                var p = playlist;
                var item = new MenuFlyoutItem { Text = $"Add to {p.Name}" };
                AutomationProperties.SetName(item, $"Add to {p.Name}");
                item.Click += (_, _) => AddTrackToPlaylist(track, p.Id);
                flyout.Items.Add(item);
            }
        }
        flyout.Items.Add(new MenuFlyoutSeparator());
        var newItem = new MenuFlyoutItem { Text = "New playlist…" };
        AutomationProperties.SetName(newItem, "New playlist");
        newItem.Click += async (_, _) => await CreatePlaylistWithPromptAsync(track);
        flyout.Items.Add(newItem);

        flyout.ShowAt(button);
    }

    private void PlayNextInQueue(Track track)
    {
        if (_current == null)
        {
            PlayTrack(track, new List<Track> { track });
            Status($"Playing '{track.Title}' now.");
            return;
        }
        if (_current.Id == track.Id)
        {
            Status($"'{track.Title}' is already playing.");
            return;
        }
        _queue.RemoveAll(t => t.Id == track.Id);
        int currentIndex = _queue.FindIndex(t => t.Id == _current.Id);
        if (currentIndex < 0 || currentIndex >= _queue.Count) _queue.Add(track);
        else _queue.Insert(currentIndex + 1, track);
        SaveSession();
        if (_view == "queue") RefreshQueuePanel();
        Status($"Playing '{track.Title}' next.");
    }

    private void AddToQueue(Track track)
    {
        if (_current == null)
        {
            PlayTrack(track, new List<Track> { track });
            Status($"Playing '{track.Title}' now.");
            return;
        }
        if (_current.Id == track.Id)
        {
            Status($"'{track.Title}' is playing now.");
            return;
        }
        _queue.RemoveAll(t => t.Id == track.Id);
        _queue.Add(track);
        SaveSession();
        if (_view == "queue") RefreshQueuePanel();
        Status($"Added '{track.Title}' to the queue.");
    }

    // ---------------------------------------------------------------- up next queue

    private void QueueButton_Click(object sender, RoutedEventArgs e)
    {
        ClearSearch();
        if (_loaded) ShowQueue();
    }

    private void ShowQueue()
    {
        if (!_loaded) return;
        _view = "queue";
        _selectedAlbum = null;
        PageHeader.Visibility = Visibility.Collapsed;
        ArtistHeroCard.Visibility = Visibility.Collapsed;
        ReleasesSection.Visibility = Visibility.Collapsed;
        VariousHeroCard.Visibility = Visibility.Collapsed;
        SubmitSection.Visibility = Visibility.Collapsed;
        PlaylistSection.Visibility = Visibility.Collapsed;
        TracksSection.Visibility = Visibility.Collapsed;
        QueueSection.Visibility = Visibility.Visible;
        UpdateNavSelection();
        RefreshQueuePanel();
    }

    private void RefreshQueuePanel()
    {
        if (QueuePanel == null) return;
        QueuePanel.Children.Clear();
        QueueEmptyText.Visibility = _queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_queue.Count == 0) return;
        int currentIndex = _current == null ? -1 : _queue.FindIndex(t => t.Id == _current.Id);
        for (int i = 0; i < _queue.Count; i++)
        {
            QueuePanel.Children.Add(MakeQueueRow(_queue[i], i, currentIndex));
        }
    }

    private Border MakeQueueRow(Track track, int index, int currentIndex)
    {
        bool isCurrent = index == currentIndex;
        var num = new TextBlock
        {
            Text = (index + 1).ToString("00"),
            Width = 28,
            FontSize = 12,
            Foreground = isCurrent ? AccentTextBrush : TertiaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var title = new TextBlock
        {
            Text = track.Title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = isCurrent ? AccentTextBrush : WhiteBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        string subLine = $"{(string.IsNullOrEmpty(track.Artist) ? _artist : track.Artist)}  ·  {(string.IsNullOrEmpty(track.Album) ? "Single" : track.Album)}  ·  {FormatTime(track.Duration)}";
        if (isCurrent) subLine = "Now playing  ·  " + subLine;
        var sub = new TextBlock
        {
            Text = subLine,
            FontSize = 12,
            Foreground = SecondaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var texts = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(title);
        texts.Children.Add(sub);

        var playButton = new Button
        {
            Content = texts,
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 4, 6, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Tag = track,
        };
        AutomationProperties.SetName(playButton, "Play " + track.Title + " from queue");
        ToolTipService.SetToolTip(playButton, "Play now");
        playButton.Click += QueueItem_Click;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        if (isCurrent)
        {
            actions.Children.Add(new TextBlock
            {
                Text = _isPlaying ? "Playing" : "Paused",
                FontSize = 12,
                Foreground = AccentTextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
            });
        }
        else
        {
            bool blockedUp = index == 0 || index - 1 == currentIndex;
            bool blockedDown = index == _queue.Count - 1 || index + 1 == currentIndex;
            var up = MakeQueueActionButton("\uE70E", "Move " + track.Title + " up", "Move up");
            up.IsEnabled = !blockedUp;
            up.Click += (_, _) => MoveQueueItem(index, -1);
            var down = MakeQueueActionButton("\uE70D", "Move " + track.Title + " down", "Move down");
            down.IsEnabled = !blockedDown;
            down.Click += (_, _) => MoveQueueItem(index, 1);
            var remove = MakeQueueActionButton("\uE711", "Remove " + track.Title + " from queue", "Remove from queue");
            remove.Click += (_, _) => RemoveQueueItem(track);
            actions.Children.Add(up);
            actions.Children.Add(down);
            actions.Children.Add(remove);
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(num, 0);
        Grid.SetColumn(playButton, 1);
        Grid.SetColumn(actions, 2);
        grid.Children.Add(num);
        grid.Children.Add(playButton);
        grid.Children.Add(actions);

        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Background = isCurrent ? AccentSoftBrush : TransparentBrush,
            BorderBrush = isCurrent ? AccentTextBrush : TransparentBrush,
            BorderThickness = new Thickness(1),
            Child = grid,
        };
    }

    private static Button MakeQueueActionButton(string glyph, string name, string tip)
    {
        var button = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = TransparentBrush,
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = glyph, FontSize = 12, Foreground = AccentTextBrush },
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, tip);
        return button;
    }

    private void QueueItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is Track track)
        {
            PlayTrack(track, _queue.ToList());
            Status($"Playing '{track.Title}' now.");
        }
    }

    private void MoveQueueItem(int index, int delta)
    {
        int target = index + delta;
        if (index < 0 || index >= _queue.Count || target < 0 || target >= _queue.Count) return;
        if (_current != null)
        {
            int currentIndex = _queue.FindIndex(t => t.Id == _current.Id);
            if (index == currentIndex || target == currentIndex) return;
        }
        (_queue[index], _queue[target]) = (_queue[target], _queue[index]);
        SaveSession();
        RefreshQueuePanel();
        Status("Queue order changed.");
    }

    private void RemoveQueueItem(Track track)
    {
        if (_current != null && _current.Id == track.Id)
        {
            Status("The playing track stays in the queue.");
            return;
        }
        if (_queue.RemoveAll(t => t.Id == track.Id) > 0)
        {
            SaveSession();
            RefreshQueuePanel();
            Status($"Removed '{track.Title}' from the queue.");
        }
    }

    // ---------------------------------------------------------------- mini player and external commands

    public string MiniTitle => _current?.Title ?? "Nothing playing";

    public string MiniArtist => _current == null
        ? "Pick a track to start"
        : (string.IsNullOrEmpty(_current.Artist) ? _artist : _current.Artist);

    public bool MiniIsPlaying => _isPlaying;

    public ImageBrush? MiniCoverBrush() => _current == null ? null : CoverBrush(_current);

    public bool MiniHasTrack => _current != null;

    public double MiniPositionSeconds => _lastPositionSeconds;

    public double MiniDurationSeconds => _lastDurationSeconds;

    public (int X, int Y)? MiniSavedPosition => _miniX >= 0 && _miniY >= 0 ? (_miniX, _miniY) : null;

    public void OnMiniMoved(int x, int y)
    {
        _miniX = x;
        _miniY = y;
    }

    public void OnMiniClosed()
    {
        _miniOpen = false;
        SaveSession();
    }

    public void ExternalSeekTo(double seconds) => SeekTo(seconds);

    public void ExternalTogglePlayPause() => TogglePlayPause();

    public void ExternalNext() => PlayNext();

    public void ExternalPrevious() => PlayPrevious();

    public void HandleExternalCommand(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;
        switch (command)
        {
            case "playpause": TogglePlayPause(); break;
            case "next": PlayNext(); break;
            case "prev": PlayPrevious(); break;
            case "show": App.ShowMainWindow(); break;
            default:
                if (command.StartsWith("playlist:", StringComparison.Ordinal))
                    PlayPlaylistById(command.Substring("playlist:".Length));
                break;
        }
    }

    private void PlayPlaylistById(string id)
    {
        var playlist = _playlists.FirstOrDefault(p => p.Id == id);
        if (playlist == null) return;
        App.ShowMainWindow();
        ClearSearch();
        _selectedPlaylistId = id;
        ShowPlaylists();
        if (_visible.Count > 0) PlayTrack(_visible[0], _visible);
    }

    // ---------------------------------------------------------------- offline track cache

    private static string AudioCachePathFor(Track track)
    {
        string ext = ".mp3";
        try
        {
            var uri = new Uri(AbsoluteUrl(track.AudioUrl));
            string e = Path.GetExtension(uri.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(e) && e.Length <= 6) ext = e;
        }
        catch { }
        string safeId = string.Concat(track.Id.Where(char.IsLetterOrDigit));
        if (safeId.Length == 0) safeId = Math.Abs(track.AudioUrl.GetHashCode()).ToString();
        return Path.Combine(AppStorage.AudioCacheFolder, safeId + ext);
    }

    private static string? FindCachedAudio(Track track)
    {
        try
        {
            if (string.IsNullOrEmpty(track.AudioUrl)) return null;
            string path = AudioCachePathFor(track);
            return File.Exists(path) && new FileInfo(path).Length > 1024 ? path : null;
        }
        catch
        {
            return null;
        }
    }

    private void QueueAudioDownload(Track track)
    {
        if (string.IsNullOrEmpty(track.AudioUrl)) return;
        string target;
        try { target = AudioCachePathFor(track); } catch { return; }
        lock (_downloadsInFlight)
        {
            if (!_downloadsInFlight.Add(target)) return;
        }
        string url = AbsoluteUrl(track.AudioUrl);
        _ = Task.Run(async () =>
        {
            string temp = target + ".tmp";
            try
            {
                Directory.CreateDirectory(AppStorage.AudioCacheFolder);
                using var response = await _downloadHttp.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                await using (var input = await response.Content.ReadAsStreamAsync())
                await using (var output = File.Create(temp))
                {
                    await input.CopyToAsync(output);
                }
                File.Move(temp, target, true);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
            finally
            {
                lock (_downloadsInFlight) { _downloadsInFlight.Remove(target); }
            }
        });
    }

    // ---------------------------------------------------------------- helpers

    private static string AbsoluteUrl(string value) =>
        value.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? value : BaseUrl + value;

    private static ImageBrush CoverBrush(Track track) => new()
    {
        ImageSource = new BitmapImage(new Uri(AbsoluteUrl(track.Cover))),
        Stretch = Stretch.UniformToFill,
    };

    private static string FormatTime(int seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)span.TotalMinutes}:{span.Seconds:00}";
    }

    private static string FormatTotal(IEnumerable<Track> tracks) => FormatTime(tracks.Sum(t => t.Duration));

    private static SolidColorBrush Rgb(byte r, byte g, byte b, byte a = 255) =>
        new(Color.FromArgb(a, r, g, b));
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Catalog))]
[JsonSerializable(typeof(VariousArtistsFile))]
[JsonSerializable(typeof(GitHubRelease))]
    [JsonSerializable(typeof(PlaylistFile))]
[JsonSerializable(typeof(PlayerSession))]
internal sealed partial class CatalogJsonContext : JsonSerializerContext
{
}

public sealed class PlaylistFile
{
    public List<Playlist> Playlists { get; set; } = new();
}

public sealed class Playlist
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<PlaylistTrack> Tracks { get; set; } = new();
}

// A playlist keeps a copy of each track's details and stream URL, so it still
// plays even if the track leaves the live catalog later.
public sealed class PlaylistTrack
{
    public string TrackId { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Artist { get; set; }
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public int Duration { get; set; }
    public string Cover { get; set; } = "";
    public string AudioUrl { get; set; } = "";
}

public sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")]
    public string? TagName { get; set; }

    [JsonPropertyName("html_url")]
    public string? HtmlUrl { get; set; }

    [JsonPropertyName("body")]
    public string? Body { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubReleaseAsset>? Assets { get; set; }
}

public sealed class GitHubReleaseAsset
{
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("browser_download_url")]
    public string? BrowserDownloadUrl { get; set; }
}

public sealed class PlayerSession
{
    public string? CurrentTrackId { get; set; }
    public List<string> QueueIds { get; set; } = new();
    public double PositionSeconds { get; set; }
    public string View { get; set; } = "";
    public string? SelectedPlaylistId { get; set; }
    public string RepeatMode { get; set; } = "off";
    public double Volume { get; set; } = 80;
    public bool Muted { get; set; }
    public int WindowX { get; set; }
    public int WindowY { get; set; }
    public int WindowWidth { get; set; }
    public int WindowHeight { get; set; }
    public int MiniX { get; set; } = -1;
    public int MiniY { get; set; } = -1;
    public bool MiniOpen { get; set; }
}

public sealed class VariousArtistsFile
{
    public List<Track>? Tracks { get; set; }
}

public sealed class Catalog
{
    public Profile? Profile { get; set; }
    public List<Track>? Tracks { get; set; }
}

public sealed class Profile
{
    public string Name { get; set; } = "";
    public string? Bio { get; set; }
}

public sealed class Track
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Artist { get; set; }
    public string Album { get; set; } = "";
    public string Genre { get; set; } = "";
    public int Duration { get; set; }
    public string Cover { get; set; } = "";
    public string AudioUrl { get; set; } = "";
}
