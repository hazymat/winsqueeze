using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Web.WebView2.Core;
using WinSqueeze.Library;
using WinSqueeze.Settings;
using WinSqueeze.Shell;
namespace WinSqueeze;

public partial class MainWindow : Window
{
    const string uiHost = "app.winsqueeze"; // virtual host mapped to wwwroot
    bool webViewReady;
    App App => App.Instance;
    // Ctrl+1/2/3 window modes (SPEC.md › Window modes)
    static readonly Dictionary<string, Size> defaultModeSizes = new() { ["desktop"] = new Size(1200, 780), ["vertical"] = new Size(520, 900), ["mini"] = new Size(400, 200) };

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (sender, args) => await InitWebViewAsync();
        SourceInitialized += (sender, args) => ApplyWindowStyle();
        Activated += (sender, args) => OnFirstActivation();
        StateChanged += (sender, args) => { UpdateFrameMargin(); PushWindowState(); };
        LocationChanged += (sender, args) => { if (double.IsFinite(Left) && double.IsFinite(Top)) Push(JsonSerializer.Serialize(new { type = "windowMoved", x = (int)Left, y = (int)Top })); }; // the VU needles jog when the window is dragged
        IsVisibleChanged += (sender, args) => { App.UpdatePolling(); if (IsVisible) RefreshDpi(); };
        Activated += (sender, args) => RefreshDpi();
        App.StatusChanged += () => Push(App.StatusJson());
        App.HistoryChanged += () => Push("{\"type\":\"historyChanged\"}");
        App.Session.StatusUpdated += () => Push($"{{\"type\":\"nowPlaying\",\"status\":{App.Session.LastStatusJson}}}");
        App.Session.PlayersUpdated += () => Push($"{{\"type\":\"players\",\"players\":{App.Session.LastPlayersJson},\"selected\":{JsonSerializer.Serialize(App.Session.SelectedPlayerId == "" ? App.Settings.PlayerMac : App.Session.SelectedPlayerId)},\"own\":{JsonSerializer.Serialize(App.Settings.PlayerMac)},\"syncGroups\":{App.Session.LastSyncGroupsJson},\"groupVolumes\":{App.Session.LastGroupVolumesJson}}}");
        App.Library.Changed += PushLibraryStatus;
        App.Library.IndexUpdated += () => Push("{\"type\":\"indexUpdated\"}");
        App.DownloadsChanged += () => _ = PushDownloadsAsync();
        App.Damaged.Changed += PushDamaged;
        App.DamagedFound += (damagedFile, what) => Push(JsonSerializer.Serialize(new { type = "damagedFound", id = damagedFile.Id, title = damagedFile.Title, what }));
        // Meter data, only while the window is on screen
        App.Visualiser.LevelsReady += levelsJson => { if (webViewReady) Dispatcher.BeginInvoke(() => { if (IsVisible && WindowState != WindowState.Minimized) webView.CoreWebView2?.PostWebMessageAsJson(levelsJson); }); };
        // Windows moves windows a moment after the event, and waking from hibernate can pass through other layouts first: act once the screens have settled
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (sender, args) => Dispatcher.BeginInvoke(async () => { var change = ++displayChanges; RefreshDpi(); await Task.Delay(1500); if (change != displayChanges) return; RestoreBoundsForDisplays(); RefreshDpi(); });
        App.LibraryChanged += () => { PushSettings(); Push("{\"type\":\"indexUpdated\"}"); };
        App.HintsChanged += PushSettings;
        App.TrackInfoChanged += PushSettings;
        // WebView2 forwards accelerator keys to WPF as KeyDown
        PreviewKeyDown += (sender, keyArgs) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            switch (keyArgs.Key)
            {
                case Key.Q: keyArgs.Handled = true; App.Quit(); break;
                case Key.OemComma: keyArgs.Handled = true; App.OpenSettings(); break;
                case Key.D1: keyArgs.Handled = true; SetWindowMode("desktop"); break;
                case Key.D2: keyArgs.Handled = true; SetWindowMode("vertical"); break;
                case Key.D3: keyArgs.Handled = true; SetWindowMode("mini"); break;
            }
        };
    }

    async Task InitWebViewAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppPaths.DataFolder, "WebView2"));
        await webView.EnsureCoreWebView2Async(environment);
        webView.DefaultBackgroundColor = glassActive || App.Settings.General.Frameless ? System.Drawing.Color.Transparent : System.Drawing.Color.FromArgb(16, 17, 20); // frameless: the page rounds its own corners inside the border
        webView.CoreWebView2.SetVirtualHostNameToFolderMapping(uiHost, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.DenyCors);
        App.Library.AttachArtHandler(webView.CoreWebView2);
        webView.CoreWebView2.WebMessageReceived += async (sender, args) => await OnUiMessageAsync(args.WebMessageAsJson);
        webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
        webView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false; // the UI owns Ctrl+F, Ctrl+N etc.
        webView.CoreWebView2.Settings.IsZoomControlEnabled = false; // no accidental Ctrl+wheel zoom; the scale lives in Settings › Appearance
        ApplyUiScale();
        webView.CoreWebView2.NavigationCompleted += (sender, args) => webViewReady = true;
        // The page's renderer can die (out of memory, GPU reset): log it and reload rather than leave a blank window
        webView.CoreWebView2.ProcessFailed += (sender, args) => { CrashReporter.Write($"WebView2 process failed: {args.ProcessFailedKind} ({args.Reason})", null); if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) webView.CoreWebView2.Reload(); };
        webView.CoreWebView2.Navigate($"https://{uiHost}/index.html?lang={L.Code}");
    }

    void Push(string messageJson) { if (webViewReady) Dispatcher.BeginInvoke(() => webView.CoreWebView2?.PostWebMessageAsJson(messageJson)); }
    void Reply(JsonElement message, object? data) { if (message.TryGetProperty("id", out var requestId)) Push(JsonSerializer.Serialize(new { type = "result", id = requestId.GetInt64(), data })); }
    void ReplyRaw(JsonElement message, string dataJson) { if (message.TryGetProperty("id", out var requestId)) Push($"{{\"type\":\"result\",\"id\":{requestId.GetInt64()},\"data\":{dataJson}}}"); }

    // The download manager's state, plus which albums are (fully or partly) on this PC for the cover badges
    async Task PushDownloadsAsync()
    {
        if (App.Settings.ActiveProfile == null) return;
        var queries = App.Library.Queries;
        var downloadsJson = await Task.Run(() => { var snapshot = JsonSerializer.SerializeToNode(App.Downloads.Snapshot())!; snapshot["albums"] = JsonSerializer.SerializeToNode(queries.DownloadedAlbumKeys(App.Downloads.DownloadedIds())); return snapshot.ToJsonString(); });
        Push(downloadsJson);
    }
    void PushDamaged() => Push(JsonSerializer.Serialize(new { type = "damagedFiles", ids = App.Damaged.Files.Select(damagedFile => damagedFile.Id) }));
    void PushLibraryStatus()
    {
        var library = App.Library;
        Push(JsonSerializer.Serialize(new { type = "library", text = library.ProgressText, done = library.ProgressDone, total = library.ProgressTotal }));
        Push(JsonSerializer.Serialize(new { type = "librarySync", failing = library.FailingSince != null, bar = library.BarDue && !library.BarHidden, recovered = library.RecoveredAt != null, problem = library.FailingSince != null ? library.ProblemText : "", since = library.FailingSince?.ToString("t") ?? "", synced = library.LastGoodSync?.ToString("t") ?? "" }));
    }

    static object[] CommandParts(JsonElement commandArray) => commandArray.EnumerateArray().Select(part => part.ValueKind == JsonValueKind.String ? (object)(part.GetString() ?? "") : part.GetRawText()).ToArray();
    static List<long> Ids(JsonElement idArray) => idArray.EnumerateArray().Select(idElement => idElement.ValueKind == JsonValueKind.Number ? idElement.GetInt64() : long.Parse(idElement.GetString() ?? "0")).ToList();
    static string Text(JsonElement message, string name) => message.TryGetProperty(name, out var value) ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText() : "";

    // Bridge: the UI posts {type, ...}; requests carrying an id get {type:"result", id, data}
    async Task OnUiMessageAsync(string messageJson)
    {
        using var messageDocument = JsonDocument.Parse(messageJson);
        var message = messageDocument.RootElement.Clone();
        webViewReady = true; // the page can post 'ready' before NavigationCompleted fires
        CrashReporter.Note("UI message " + (message.TryGetProperty("type", out var messageType) ? messageType.GetString() : "?"));
        try
        {
            switch (Text(message, "type"))
            {
                case "ready": _ = PushDownloadsAsync(); LookLog("ready"); _ = ReapplyLookSoonAsync(); PushSkin(); PushMeterSettings(); _ = App.ShowWhatsNewAsync(); PushWindowState(); Push(App.StatusJson()); PushLibraryStatus(); PushSettings(); PushDamaged(); break;
                case "dismissHint": if (!App.Settings.General.DismissedHints.Contains(Text(message, "id"))) { App.Settings.General.DismissedHints.Add(Text(message, "id")); App.Settings.Save(); } break;
                case "setCustomViews": App.Settings.Library.CustomViews = message.GetProperty("views").Deserialize<List<CustomView>>() ?? new(); App.Settings.Save(); App.NotifyLibraryChanged(); break;
                case "openSettings": App.OpenSettings(Text(message, "tab")); break;
                case "hideSyncBar": App.Library.HideBar(); break;
                case "openUrl": if (Uri.TryCreate(Text(message, "url"), UriKind.Absolute, out var webAddress) && (webAddress.Scheme == "https" || webAddress.Scheme == "http")) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(webAddress.AbsoluteUri) { UseShellExecute = true }); break;
                case "openExtra": Server.ServerExtras.Open(Text(message, "title"), Text(message, "url")); break;
                case "quit": App.Quit(); break;
                case "applyUpdate": await App.Updater.RestartToUpdateAsync(); break;
                case "command": await App.Session.RequestAsync(true, CommandParts(message.GetProperty("command"))); break;
                case "live": var liveResult = await App.Session.RequestAsync(message.TryGetProperty("player", out var forPlayer) && forPlayer.GetBoolean(), CommandParts(message.GetProperty("command"))); ReplyRaw(message, liveResult.ValueKind == JsonValueKind.Undefined ? "null" : liveResult.GetRawText()); break;
                case "query":
                    var queryName = Text(message, "name");
                    var queryParameters = message.TryGetProperty("params", out var parameters) ? parameters : default;
                    var queries = App.Library.Queries;
                    if (queryName == "extras") { Reply(message, await Server.ServerExtras.ListAsync(App.Session.PlayerId)); break; }
                    if (queryName == "nowPlayingInfo") { Reply(message, (await App.TrackInfo.LookupAsync(TrackInfo.RequestFrom(queryParameters))).ToJson()); break; }
                    if (queryName == "history") { var before = queryParameters.ValueKind == JsonValueKind.Object && queryParameters.TryGetProperty("before", out var beforeValue) ? beforeValue.GetInt64() : 0; Reply(message, await Task.Run(() => App.History.Recent(before, 400))); break; }
                    if (queryName == "health") { Reply(message, await App.Library.HealthAsync(queryParameters.ValueKind == JsonValueKind.Object && queryParameters.TryGetProperty("rescan", out var rescan) && rescan.ValueKind == JsonValueKind.True)); break; }
                    if (queryName == "damaged") { Reply(message, App.Damaged.Files.OrderByDescending(damagedFile => damagedFile.Unplayable).ThenByDescending(damagedFile => damagedFile.Errors).Select(damagedFile => new { id = damagedFile.Id, title = damagedFile.Title, artist = damagedFile.Artist, album = damagedFile.Album, errors = damagedFile.Errors, unplayable = damagedFile.Unplayable, firstError = damagedFile.FirstError, path = damagedFile.Path })); break; }
                    if (queryName == "waveform") { var waveTrackId = long.TryParse(Text(queryParameters, "track"), out var waveTrack) ? waveTrack : 0; var waveProfile = App.IsOffline ? null : App.Settings.ActiveProfile; var waveInfo = (await Task.Run(() => queries.DownloadInfo(new() { waveTrackId }))).FirstOrDefault(); Reply(message, waveInfo == null ? Array.Empty<int>() : await Audio.TrackWaveform.ReadAsync(waveInfo, waveProfile, App.Downloads.Find)); break; }
                    if (queryName == "downloadedAlbums") { var sortName = queryParameters.ValueKind == JsonValueKind.Object ? Text(queryParameters, "sort") : ""; Reply(message, await Task.Run(() => queries.DownloadedAlbums(App.Downloads.DownloadedIds(), sortName))); break; }
                    var newMusicLimit = queryName is "newAlbums" or "updatedAlbums" ? await App.NewMusicLimitAsync() : 100;
                    var serverNewAlbumIds = queryName == "newAlbums" ? await App.ServerNewAlbumIdsAsync(newMusicLimit) : null;
                    Reply(message, await Task.Run(() => queries.Run(queryName, queryParameters, newMusicLimit, serverNewAlbumIds)));
                    break;
                case "setPlayback":
                    var playbackSettings = App.Settings.Playback;
                    if (Text(message, "queueEnd") is { Length: > 0 } queueEnd) playbackSettings.QueueEnd = queueEnd;
                    if (Text(message, "continueAdds") is { Length: > 0 } continueAdds) playbackSettings.ContinueAdds = continueAdds;
                    if (Text(message, "continueFrom") is { Length: > 0 } continueFrom) playbackSettings.ContinueFrom = continueFrom;
                    App.Settings.Save(); PushSettings(); break;
                case "continuePick":
                    var playback = App.Settings.Playback; var nowSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    foreach (var staleKey in playback.ContinueRecent.Where(entry => entry.Value < nowSeconds - playback.ContinueAvoidDays * 86400L).Select(entry => entry.Key).ToList()) playback.ContinueRecent.Remove(staleKey);
                    var pickQueries = App.Library.Queries; var pickTrack = long.TryParse(Text(message, "track"), out var pickTrackId) ? pickTrackId : 0; var queuedIds = Ids(message.GetProperty("queued")); var recentKeys = playback.ContinueRecent.Keys.ToList();
                    var pick = await Task.Run(() => pickQueries.ContinuePick(pickTrack, playback.ContinueAdds != "tracks", playback.ContinueFrom, queuedIds, recentKeys));
                    foreach (var pickedKey in pick.Keys) playback.ContinueRecent[pickedKey] = nowSeconds;
                    App.Settings.Save(); Reply(message, new { ids = pick.Ids, label = pick.Label }); break;
                case "playTracks": await App.Session.PlayTracksAsync(Ids(message.GetProperty("ids")), Text(message, "mode"), message.TryGetProperty("start", out var start) ? start.GetInt32() : 0); Reply(message, true); break;
                case "playAlbum":
                    var albumQueries = App.Library.Queries;
                    var albumKey = Text(message, "key");
                    var albumTrackIds = await Task.Run(() => ((List<object?>)albumQueries.Run("albumTrackIds", JsonDocument.Parse(JsonSerializer.Serialize(new { key = albumKey })).RootElement)).Select(trackId => Convert.ToInt64(trackId)).ToList());
                    await App.Session.PlayTracksAsync(albumTrackIds, Text(message, "mode"), message.TryGetProperty("start", out var albumStart) ? albumStart.GetInt32() : 0);
                    break;
                // ---- Offline downloads (SPEC.md › Offline downloads) ----
                case "download":
                    var downloadQueries = App.Library.Queries; var downloadItems = message.GetProperty("items");
                    var queuedCount = await Task.Run(() => App.Downloads.Enqueue(downloadQueries.DownloadInfo(downloadQueries.TrackIds(downloadItems))));
                    Reply(message, new { added = queuedCount }); break;
                case "downloadCancel": var cancelIds = message.TryGetProperty("tracks", out var cancelTracks) ? Ids(cancelTracks) : new List<long>(); if (message.TryGetProperty("albums", out var cancelAlbums)) cancelIds.AddRange(App.Downloads.IdsForAlbums(cancelAlbums.EnumerateArray().Select(albumKey => albumKey.GetString() ?? "").ToList())); App.Downloads.Cancel(cancelIds, false); break;
                case "downloadRemove": var removeQueries = App.Library.Queries; var removeItems = message.GetProperty("items"); var removeIds = await Task.Run(() => removeQueries.TrackIds(removeItems)); App.Downloads.Cancel(removeIds, true); Reply(message, new { removed = removeIds.Count }); break;
                case "downloadCancelAll": App.Downloads.CancelAll(); break;
                case "downloadRetry": App.Downloads.Retry(); break;
                // Copy to folder (SPEC.md › Copy to folder): pick a folder, then copy in the background, reporting each track to the page
                case "copyToFolder":
                    if (Offline.FolderCopy.Busy) { Reply(message, new { error = L.T("A copy is already running") }); break; }
                    var copyDialog = new Microsoft.Win32.OpenFolderDialog { Title = L.T("Copy to which folder?") };
                    if (copyDialog.ShowDialog(this) != true) { Reply(message, null); break; }
                    var copyIds = Ids(message.GetProperty("ids")); var copyQueries = App.Library.Queries;
                    var copyRows = await Task.Run(() => copyQueries.DownloadInfo(copyIds).ToDictionary(row => Convert.ToInt64(row["id"])));
                    var copyTracks = copyIds.Where(copyRows.ContainsKey).Select(trackId => copyRows[trackId]).ToList(); // in play order
                    var copyFolder = copyDialog.FolderName;
                    Reply(message, new { folder = copyFolder, total = copyTracks.Count });
                    _ = Task.Run(() => Offline.FolderCopy.RunAsync(copyTracks, copyFolder, message.TryGetProperty("mp3", out var copyMp3) && copyMp3.GetBoolean(), App.Settings.ActiveProfile, App.Downloads.Find,
                        progress => Push(JsonSerializer.Serialize(new { type = "copyProgress", done = progress.Done, failed = progress.Failed, total = progress.Total, current = progress.Current, finished = progress.Finished, problem = progress.Problem, folder = copyFolder }))));
                    break;
                case "openFolder": if (Text(message, "path") is { Length: > 0 } openPath && Directory.Exists(openPath)) System.Diagnostics.Process.Start("explorer.exe", $"\"{openPath}\""); break;
                case "openDownloads":Directory.CreateDirectory(App.Downloads.Folder); System.Diagnostics.Process.Start("explorer.exe", $"\"{App.Downloads.Folder}\""); break;
                case "historyDelete": App.History.Delete(Ids(message.GetProperty("ids"))); break;
                case "historyClear": App.History.Clear(); break;
                case "damagedClear": App.Damaged.Clear(); break;
                case "saveHealthExport": // Library health › Export: the page builds both formats, the file type picked in the dialog decides which is written
                    var exportDialog = new Microsoft.Win32.SaveFileDialog { FileName = $"WinSqueeze-library-health-{DateTime.Now:yyyy-MM-dd}", Filter = L.T("JSON, for scripts and AI") + " (*.json)|*.json|" + L.T("Plain text") + " (*.txt)|*.txt" };
                    if (exportDialog.ShowDialog(this) != true) { Reply(message, null); break; }
                    await File.WriteAllTextAsync(exportDialog.FileName, Text(message, exportDialog.FilterIndex == 2 ? "text" : "json"));
                    Reply(message, new { file = Path.GetFileName(exportDialog.FileName) }); break;
                case "goOffline": await App.GoOfflineAsync(false); break;
                case "goOnline": await App.GoOnlineAsync(); break;
                case "connectionCheck": // Downloaded banner › Why?
                    var connection = await App.CheckConnectionAsync("checked");
                    Reply(message, connection == null ? null : new { network = connection.Network, networkKind = connection.NetworkKind, ping = connection.Ping, pingMs = connection.PingMs, lyrion = connection.Lyrion, problem = connection.LyrionProblem, httpStatus = connection.HttpStatus, host = App.Settings.ActiveProfile?.Host ?? "", port = App.Settings.ActiveProfile?.Port ?? 0 }); break;
                case "playerCommand": await App.ServerRequestAsync(Text(message, "id"), CommandParts(message.GetProperty("command"))); if (!(message.TryGetProperty("quiet", out var quiet) && quiet.GetBoolean())) await App.Session.RefreshPlayersAsync(); break; // power, sync and volume of any player, not just the selected one
                case "selectPlayer": await App.SelectPlayerAsync(Text(message, "id")); break;
                case "savePlaylist":
                    var urlQueries = App.Library.Queries;
                    var idsJson = message.GetProperty("ids").GetRawText();
                    var urlRows = await Task.Run(() => (List<Dictionary<string, object?>>)urlQueries.Run("trackUrls", JsonDocument.Parse(JsonSerializer.Serialize(new { ids = idsJson })).RootElement));
                    var urlById = urlRows.ToDictionary(row => Convert.ToInt64(row["id"]), row => (string)row["url"]!);
                    var orderedUrls = Ids(message.GetProperty("ids")).Where(urlById.ContainsKey).Select(trackId => urlById[trackId]).ToList();
                    await App.Session.SavePlaylistAsync(Text(message, "name"), orderedUrls, message.TryGetProperty("favourite", out var favourite) && favourite.GetBoolean(), (done, total) => Push(JsonSerializer.Serialize(new { type = "saveProgress", done, total })));
                    Reply(message, new { ok = true });
                    break;
                case "addToSavedPlaylist":
                    var savedPlaylistId = Text(message, "playlistId");
                    var addQueries = App.Library.Queries;
                    var addIdsJson = message.GetProperty("ids").GetRawText();
                    var addRows = await Task.Run(() => (List<Dictionary<string, object?>>)addQueries.Run("trackUrls", JsonDocument.Parse(JsonSerializer.Serialize(new { ids = addIdsJson })).RootElement));
                    var addUrlById = addRows.ToDictionary(row => Convert.ToInt64(row["id"]), row => (string)row["url"]!);
                    var countBefore = Server.LyrionClient.ReadInt(await App.Session.RequestAsync(false, "playlists", "tracks", 0, 0, $"playlist_id:{savedPlaylistId}"), "count");
                    await App.Session.AddToPlaylistAsync(savedPlaylistId, Ids(message.GetProperty("ids")).Where(addUrlById.ContainsKey).Select(trackId => addUrlById[trackId]).ToList());
                    Reply(message, new { before = countBefore });
                    break;
                case "loadDraft": ReplyRaw(message, File.Exists(Shell.PlayerSession.DraftPath) ? File.ReadAllText(Shell.PlayerSession.DraftPath) : "null"); break;
                case "saveDraft": Directory.CreateDirectory(AppPaths.DataFolder); if (Text(message, "draft") == "null") File.Delete(Shell.PlayerSession.DraftPath); else File.WriteAllText(Shell.PlayerSession.DraftPath, message.GetProperty("draft").GetRawText()); break;
                case "openEq": App.OpenEqualiser(); break;
                case "openLyrics": App.OpenLyrics(message.TryGetProperty("fullScreen", out var lyricsFullScreen) && lyricsFullScreen.GetBoolean()); break;
                case "toggleEq": App.ToggleEqualiser(); break;
                case "hapticsReady": Shell.MouseHaptics.Prepare(new WindowInteropHelper(this).Handle); break;
                case "knock": Shell.MouseHaptics.Knock(); break;
                case "toggleRecording": App.Recorder.Toggle(App.Session.LastStatus); break;
                case "openRecordings": Directory.CreateDirectory(App.Recorder.Folder); System.Diagnostics.Process.Start("explorer.exe", App.Recorder.Folder); break;
                case "openRecording": var recordingFolder = App.Recorder.SessionFolder; System.Diagnostics.Process.Start("explorer.exe", $"\"{(Directory.Exists(recordingFolder) ? recordingFolder : App.Recorder.Folder)}\""); break; // the folder the last recording was saved in
                case "edgeColour": LookLog("edge " + Text(message, "colour")); SetEdgeColour(Text(message, "colour")); break;
                // Frameless: the page asks Windows to resize from an edge, as if the native frame were grabbed
                case "resizeWindow": if (resizeHitCodes.TryGetValue(Text(message, "edge"), out var hitCode)) { ReleaseCapture(); SendMessage(new WindowInteropHelper(this).Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, (IntPtr)hitCode, IntPtr.Zero); } break;
                case "dragWindow": ReleaseCapture(); SendMessage(new WindowInteropHelper(this).Handle, 0xA1 /*WM_NCLBUTTONDOWN*/, (IntPtr)2 /*HTCAPTION*/, IntPtr.Zero); webView.Focus(); break; // the drag loop returns on mouse-up; give the page keyboard focus back so Ctrl+C reaches it
                case "windowControl":
                    switch (Text(message, "action")) { case "minimise": WindowState = WindowState.Minimized; break; case "maximise": WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; break; case "close": Close(); break; }
                    break;
                case "setMeterReference": // the VU meter's zero-adjust screw: a fixed 0 VU, or back to automatic
                    if (message.TryGetProperty("auto", out var autoReference) && autoReference.GetBoolean()) App.Settings.Meters.AutoReference = true;
                    else if (message.TryGetProperty("referenceDbfs", out var referenceValue) && referenceValue.TryGetDouble(out var referenceDbfs)) { App.Settings.Meters.ReferenceDbfs = Math.Clamp(Math.Round(referenceDbfs), -24, -8); App.Settings.Meters.AutoReference = false; }
                    App.Settings.Save(); App.ApplyMeters(); break;
                case "theme": darkTheme = message.TryGetProperty("dark", out var darkValue) && darkValue.GetBoolean(); ApplyWindowStyle(); break;
                case "setTopmost": Topmost = message.GetProperty("on").GetBoolean(); break;
                case "windowMode": SetWindowMode(Text(message, "mode")); break;
                case "fullScreen": SetFullScreen(message.TryGetProperty("on", out var fullScreenOn) && fullScreenOn.GetBoolean()); break;
                case "hifiWindow": SetHifiWindow(message.TryGetProperty("on", out var hifiOn) && hifiOn.GetBoolean(), Text(message, "shape") == "transporter"); break;
                case "wideSpectrum": App.Visualiser.WideWanted = message.TryGetProperty("on", out var wideOn) && wideOn.GetBoolean(); break;
                case "refreshLibrary": await App.Library.RefreshAsync(message.TryGetProperty("rebuild", out var rebuild) && rebuild.GetBoolean()); break;
            }
        }
        catch (Exception bridgeError)
        {
            if (message.TryGetProperty("id", out _)) Reply(message, new { error = bridgeError.Message });
            else if (bridgeError is not (System.Net.Http.HttpRequestException or OperationCanceledException)) CrashReporter.Write("UI message failed: " + Text(message, "type"), bridgeError, false); // nothing else would show it (Settings once failed to open without a trace)
        }
    }

    // Window state and bounds handed to the relaunched version after an update
    public string DescribeForRestart()
    {
        var shownState = !IsVisible ? "hidden" : WindowState == WindowState.Maximized ? "maximised" : WindowState == WindowState.Minimized ? "minimised" : "normal";
        var bounds = fullScreen ? boundsBeforeFullScreen : boundsBeforeHifi ?? (WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds);
        return string.Join(",", new object[] { shownState, bounds.Left, bounds.Top, bounds.Width, bounds.Height }.Select(part => Convert.ToString(part, System.Globalization.CultureInfo.InvariantCulture)));
    }

    public void RestoreFromArgument(string argument)
    {
        var parts = argument.Split(',');
        var numbers = parts.Skip(1).Select(part => double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) ? number : double.NaN).ToArray();
        if (numbers.Length == 4 && numbers.All(number => !double.IsNaN(number) && !double.IsInfinity(number)) && numbers[2] > 100 && numbers[3] > 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = numbers[0]; Top = numbers[1]; Width = numbers[2]; Height = numbers[3];
        }
        if (parts[0] == "hidden" && App.Settings.General.ShowTrayIcon) return;
        Show();
        if (parts[0] == "maximised") WindowState = WindowState.Maximized; else if (parts[0] is "minimised" or "hidden") WindowState = WindowState.Minimized; // hidden with no tray icon: the taskbar instead
    }

    // Hi-fi and Transporter modes: the window becomes the unit (hi-fi about 3.9:1, Transporter about 7.1:1, centred on the normal window); its normal size and state come back after.
    // Going from one unit to the other reshapes from the same normal window
    Rect? boundsBeforeHifi; bool maximisedBeforeHifi;
    // Full screen (the full-window meters' F11): the whole screen the window is on, over the taskbar, no frame; the window comes back exactly as it was
    bool fullScreen, maximisedBeforeFullScreen; Rect boundsBeforeFullScreen; WindowStyle styleBeforeFullScreen; ResizeMode resizeBeforeFullScreen;
    void SetFullScreen(bool on)
    {
        if (on == fullScreen) return;
        fullScreen = on;
        if (on)
        {
            maximisedBeforeFullScreen = WindowState == WindowState.Maximized; boundsBeforeFullScreen = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            styleBeforeFullScreen = WindowStyle; resizeBeforeFullScreen = ResizeMode;
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true;
            CoverScreen();
        }
        else
        {
            Topmost = false; WindowStyle = styleBeforeFullScreen; ResizeMode = resizeBeforeFullScreen;
            Left = boundsBeforeFullScreen.Left; Top = boundsBeforeFullScreen.Top; Width = boundsBeforeFullScreen.Width; Height = boundsBeforeFullScreen.Height;
            if (maximisedBeforeFullScreen) WindowState = WindowState.Maximized;
            ApplyWindowStyle();
        }
        PushWindowState();
    }

    void CoverScreen()
    {
        var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).Bounds;
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        Left = screen.Left / scale; Top = screen.Top / scale; Width = screen.Width / scale; Height = screen.Height / scale;
    }

    void SetHifiWindow(bool on, bool transporter)
    {
        if (on)
        {
            if (boundsBeforeHifi == null) { maximisedBeforeHifi = WindowState == WindowState.Maximized; boundsBeforeHifi = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds; }
            var before = boundsBeforeHifi.Value;
            var chromeHeight = Math.Max(0, ActualHeight - webView.ActualHeight); // title bar and borders when not frameless
            WindowState = WindowState.Normal;
            double unitWidth = transporter ? Math.Max(1200, Math.Min(1600, before.Width)) : Math.Max(960, Math.Min(1400, before.Width)), unitHeight = Math.Round(unitWidth / (transporter ? 1400 / 196.0 : 3.88)) + chromeHeight;
            Left = before.Left + (before.Width - unitWidth) / 2; Top = before.Top + (before.Height - unitHeight) / 2; Width = unitWidth; Height = unitHeight;
        }
        else if (!on && boundsBeforeHifi is Rect saved)
        {
            boundsBeforeHifi = null;
            Left = saved.Left; Top = saved.Top; Width = saved.Width; Height = saved.Height;
            if (maximisedBeforeHifi) WindowState = WindowState.Maximized;
        }
    }

    public void SetWindowMode(string mode)
    {
        if (!defaultModeSizes.TryGetValue(mode, out var defaultSize)) return;
        var modeSizes = App.Settings.General.ModeSizes;
        var currentMode = ActualWidth < 420 && ActualHeight < 260 ? "mini" : ActualWidth <= 900 ? "vertical" : "desktop";
        modeSizes[currentMode] = new[] { Width, Height };
        var targetSize = modeSizes.TryGetValue(mode, out var savedSize) && savedSize.Length == 2 ? new Size(savedSize[0], savedSize[1]) : defaultSize;
        WindowState = WindowState.Normal;
        Width = targetSize.Width; Height = targetSize.Height;
        if (mode != "mini") Topmost = false;
        App.Settings.Save();
    }

    // ---- Glass and frameless (SPEC.md › Look) ----
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr windowHandle, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr windowHandle, ref FrameMargins margins);
    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr windowHandle, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr windowHandle, int index, int value);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr windowHandle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    const int StyleIndex = -16, CaptionStyle = 0x00C00000, SystemMenuStyle = 0x00080000, CaptionColourAttribute = 35, CornerAttribute = 33, RoundCorners = 2;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr windowHandle, int messageId, IntPtr wParam, IntPtr lParam);
    struct FrameMargins { public int Left, Right, Top, Bottom; }
    const int DarkModeAttribute = 20, BorderColourAttribute = 34, BackdropAttribute = 38, AcrylicBackdrop = 3, NoBackdrop = 1;
    bool glassActive, darkTheme = true;

    public void ApplyWindowStyle()
    {
        var windowHandle = new WindowInteropHelper(this).Handle;
        if (windowHandle == IntPtr.Zero) return;
        var general = App.Settings.General;
        WindowChrome.SetWindowChrome(this, general.Frameless ? new WindowChrome { CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(-1), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(8) } : null);
        var darkValue = darkTheme ? 1 : 0;
        DwmSetWindowAttribute(windowHandle, DarkModeAttribute, ref darkValue, sizeof(int));
        // Frameless: without the caption styles DWM draws no title strip or buttons of its own (the thick frame stays, for resizing and the shadow)
        var style = GetWindowLong(windowHandle, StyleIndex);
        var wantedStyle = general.Frameless ? style & ~(CaptionStyle | SystemMenuStyle) : style | CaptionStyle | SystemMenuStyle;
        if (wantedStyle != style) { SetWindowLong(windowHandle, StyleIndex, wantedStyle); SetWindowPos(windowHandle, IntPtr.Zero, 0, 0, 0, 0, 0x0027 /*NOMOVE|NOSIZE|NOZORDER|FRAMECHANGED*/); }
        var captionColour = general.Frameless ? unchecked((int)0xFFFFFFFE) : unchecked((int)0xFFFFFFFF);
        DwmSetWindowAttribute(windowHandle, CaptionColourAttribute, ref captionColour, sizeof(int));
        var corners = RoundCorners;
        DwmSetWindowAttribute(windowHandle, CornerAttribute, ref corners, sizeof(int));
        var borderColour = general.Frameless ? unchecked((int)0xFFFFFFFE) /*DWMWA_COLOR_NONE*/ : unchecked((int)0xFFFFFFFF) /*default*/;
        DwmSetWindowAttribute(windowHandle, BorderColourAttribute, ref borderColour, sizeof(int));
        // Acrylic needs Windows 11 22H2+; elsewhere the call fails and the UI stays opaque
        var backdrop = general.Glass ? AcrylicBackdrop : NoBackdrop;
        glassActive = general.Glass && DwmSetWindowAttribute(windowHandle, BackdropAttribute, ref backdrop, sizeof(int)) == 0;
        var margins = glassActive ? new FrameMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new FrameMargins();
        DwmExtendFrameIntoClientArea(windowHandle, ref margins);
        var hwndSource = HwndSource.FromHwnd(windowHandle);
        if (hwndSource?.CompositionTarget != null) hwndSource.CompositionTarget.BackgroundColor = glassActive ? Colors.Transparent : Color.FromRgb(16, 17, 20);
        Background = general.Frameless && edgeColour != null ? new SolidColorBrush(edgeColour.Value) : glassActive ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(16, 17, 20));
        if (webView.CoreWebView2 != null) webView.DefaultBackgroundColor = glassActive || App.Settings.General.Frameless ? System.Drawing.Color.Transparent : System.Drawing.Color.FromArgb(16, 17, 20); // frameless: the page rounds its own corners inside the border
        LookLog($"style glass={glassActive} wanted={general.Glass} frameless={general.Frameless} dark={darkTheme} edge={edgeColour}");
        UpdateFrameMargin();
        // Our hook goes (back) in front of WindowChrome's, which was just re-created and would otherwise answer WM_NCACTIVATE first
        if (hwndSource != null) { hwndSource.RemoveHook(ThemeMessageHook); hwndSource.AddHook(ThemeMessageHook); }
        PushWindowState();
    }

    // Windows can drop the acrylic backdrop and frame extension when the theme or composition changes; the icon refresh after an update
    // broadcasts exactly that, which left the window black. Re-apply the look whenever one arrives (batched, once things settle)
    bool restyleQueued; DateTime lastRestyle;
    // Safety net for the window going solid black after an update: re-apply the whole look once things settle, and again on the first activation
    bool firstActivationSeen;
    async Task ReapplyLookSoonAsync() { await Task.Delay(1500); LookLog("reapply"); ApplyWindowStyle(); PushSkin(); }
    void OnFirstActivation() { if (firstActivationSeen) return; firstActivationSeen = true; LookLog("activated"); ApplyWindowStyle(); PushSkin(); }
    // look.log (data folder): the startup sequence of glass, theme and edge colour, kept short, for diagnosing that black window
    static readonly DateTime lookLogStart = DateTime.Now;
    void LookLog(string line)
    {
        try
        {
            var path = Path.Combine(AppPaths.DataFolder, "look.log");
            if (File.Exists(path) && new FileInfo(path).Length > 64_000) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} +{(DateTime.Now - lookLogStart).TotalSeconds:0.0}s v{App.Updater.CurrentVersion} {line}{Environment.NewLine}");
        }
        catch { }
    }
    [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr windowHandle, int messageId, IntPtr wParam, IntPtr lParam);
    public void RefreshInactiveGlass() { var windowHandle = new WindowInteropHelper(this).Handle; if (windowHandle != IntPtr.Zero && !IsActive) DefWindowProc(windowHandle, 0x0086, App.Settings.General.GlassWhenInactive && glassActive ? (IntPtr)1 : IntPtr.Zero, (IntPtr)(-1)); }
    IntPtr ThemeMessageHook(IntPtr windowHandle, int messageId, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Windows draws the backdrop solid while the frame looks inactive; telling it the frame is still active keeps the glass (Appearance setting)
        const int WM_NCACTIVATE = 0x0086;
        if (messageId == WM_NCACTIVATE && wParam == IntPtr.Zero && glassActive && App.Settings.General.GlassWhenInactive) { handled = true; return DefWindowProc(windowHandle, messageId, (IntPtr)1, (IntPtr)(-1)); } // -1: don't paint a native caption over ours
        if (messageId == 0x0219 /*WM_DEVICECHANGE*/) Shell.MouseHaptics.DevicesChanged();
        const int WM_SETTINGCHANGE = 0x001A, WM_THEMECHANGED = 0x031A, WM_DWMCOMPOSITIONCHANGED = 0x031E, WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
        if (messageId is WM_SETTINGCHANGE or WM_THEMECHANGED or WM_DWMCOMPOSITIONCHANGED or WM_DWMCOLORIZATIONCOLORCHANGED && !restyleQueued && DateTime.UtcNow - lastRestyle > TimeSpan.FromSeconds(2)) // never loops on our own restyle
        {
            restyleQueued = true;
            Dispatcher.BeginInvoke(async () => { await Task.Delay(400); restyleQueued = false; LookLog($"theme message 0x{messageId:X}"); lastRestyle = DateTime.UtcNow; ApplyWindowStyle(); PushSkin(); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        return IntPtr.Zero;
    }

    // The thin frameless edge around the page takes the page's own background (tint included on glass), so it reads as part of the page and
    // the corners are just the window's rounded ones, not a ring with a different inner curve
    static readonly Dictionary<string, int> resizeHitCodes = new() { ["left"] = 10, ["right"] = 11, ["top"] = 12, ["topleft"] = 13, ["topright"] = 14, ["bottom"] = 15, ["bottomleft"] = 16, ["bottomright"] = 17 };
    Color? edgeColour;
    void SetEdgeColour(string cssColour)
    {
        var parts = System.Text.RegularExpressions.Regex.Matches(cssColour, @"[\d.]+").Select(match => double.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        if (parts.Count < 3) return;
        edgeColour = Color.FromArgb((byte)Math.Round((parts.Count > 3 ? parts[3] : 1) * 255), (byte)parts[0], (byte)parts[1], (byte)parts[2]);
        if (App.Settings.General.Frameless) Background = new SolidColorBrush(edgeColour.Value);
    }

    // Frameless: the page fills the window to its edge, so Windows' rounded corners clip it cleanly (resizing comes from the page's edge strips);
    // maximised windows overhang the screen, so keep that overhang clear
    void UpdateFrameMargin() => webView.Margin = App.Settings.General.Frameless && WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
    public void PushNewPlaylist() => Push("{\"type\":\"newPlaylist\"}");
    public void PushOpenSection(string section) => Push(JsonSerializer.Serialize(new { type = "openSection", section }));

    // ---- Multi-monitor: size and position are remembered per monitor layout, and a window left off-screen comes back ----
    static string DisplayKey => string.Join("|", System.Windows.Forms.Screen.AllScreens.Select(screen => $"{screen.Bounds.X},{screen.Bounds.Y},{screen.Bounds.Width}x{screen.Bounds.Height}").OrderBy(text => text));
    public void SaveBounds()
    {
        var bounds = fullScreen ? boundsBeforeFullScreen : boundsBeforeHifi ?? (WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds); // hi-fi mode remembers the normal window
        if (bounds.IsEmpty || double.IsNaN(bounds.Width) || double.IsInfinity(bounds.Width) || bounds.Width < 200) return;
        App.Settings.General.WindowBounds[DisplayKey] = new[] { bounds.Left, bounds.Top, bounds.Width, bounds.Height, (fullScreen ? maximisedBeforeFullScreen : boundsBeforeHifi != null ? maximisedBeforeHifi : WindowState == WindowState.Maximized) ? 1 : 0 };
    }

    // After a dock or monitor change Windows can move the window to a screen with another scale without telling WPF (WM_DPICHANGED never arrives, e.g. while hidden in the tray),
    // leaving the whole window drawn at the old scale (tiny or huge). If the monitor's real DPI differs from WPF's, replay WM_DPICHANGED with the current rect so WPF and WebView2 rescale.
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr windowHandle);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr windowHandle, out NativeRect rect);
    struct NativeRect { public int Left, Top, Right, Bottom; }
    void RefreshDpi()
    {
        var windowHandle = new WindowInteropHelper(this).Handle;
        if (windowHandle == IntPtr.Zero || WindowState == WindowState.Minimized) return;
        var monitorDpi = GetDpiForWindow(windowHandle);
        if (monitorDpi == 0 || Math.Abs(monitorDpi / 96.0 - VisualTreeHelper.GetDpi(this).DpiScaleX) < 0.01 || !GetWindowRect(windowHandle, out var windowRect)) return;
        var rectPointer = Marshal.AllocHGlobal(Marshal.SizeOf<NativeRect>());
        try { Marshal.StructureToPtr(windowRect, rectPointer, false); SendMessage(windowHandle, 0x02E0, (IntPtr)(monitorDpi | (monitorDpi << 16)), rectPointer); }
        finally { Marshal.FreeHGlobal(rectPointer); }
    }

    // Startup and monitor changes. Waking from sleep or hibernate (or a monitor switched off and on) re-announces the same layout: the window stays exactly where it is.
    // A new layout brings back that layout's normal window, but hi-fi, Transporter and full screen keep their shape and only learn where to go back to
    string? displayKeyInUse; int displayChanges;
    public void RestoreBoundsForDisplays()
    {
        var displayKey = DisplayKey;
        var sameLayout = displayKey == displayKeyInUse; displayKeyInUse = displayKey;
        if (!sameLayout && App.Settings.General.WindowBounds.TryGetValue(displayKey, out var saved) && saved.Length == 5 && saved[2] >= 200 && saved[3] >= 150)
        {
            var savedRect = new Rect(saved[0], saved[1], saved[2], saved[3]); var savedMaximised = saved[4] == 1;
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (fullScreen) { boundsBeforeFullScreen = savedRect; maximisedBeforeFullScreen = savedMaximised; }
            else if (boundsBeforeHifi != null) { boundsBeforeHifi = savedRect; maximisedBeforeHifi = savedMaximised; }
            else
            {
                if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
                Left = savedRect.Left; Top = savedRect.Top; Width = savedRect.Width; Height = savedRect.Height;
                if (savedMaximised) WindowState = WindowState.Maximized;
            }
        }
        if (fullScreen) CoverScreen(); else KeepOnScreen();
    }

    // The top strip (where you drag) must be on some screen's working area; otherwise move onto the primary screen
    void KeepOnScreen()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;
        var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        // Never bigger than the screen it is on (a smaller monitor after a dock change)
        var windowHandle = new WindowInteropHelper(this).Handle;
        if (windowHandle != IntPtr.Zero && WindowState == WindowState.Normal)
        {
            var currentArea = System.Windows.Forms.Screen.FromHandle(windowHandle).WorkingArea;
            if (Width > currentArea.Width / scale) { Width = currentArea.Width / scale; Left = currentArea.X / scale; }
            if (Height > currentArea.Height / scale) { Height = currentArea.Height / scale; Top = currentArea.Y / scale; }
        }
        var dragPoint = new Point(Left + Math.Min(Width, 400) / 2, Top + 12);
        var onScreen = System.Windows.Forms.Screen.AllScreens.Any(screen => new Rect(screen.WorkingArea.X / scale, screen.WorkingArea.Y / scale, screen.WorkingArea.Width / scale, screen.WorkingArea.Height / scale).Contains(dragPoint));
        if (onScreen) return;
        var workArea = SystemParameters.WorkArea;
        Width = Math.Min(Width, workArea.Width); Height = Math.Min(Height, workArea.Height);
        Left = workArea.Left + (workArea.Width - Width) / 2; Top = workArea.Top + (workArea.Height - Height) / 2;
    }

    public void PushSkin() => Push(JsonSerializer.Serialize(new { type = "skin", skin = App.Settings.General.Skin, coverAccent = App.Settings.General.CoverAccent, coverBackdrop = App.Settings.General.CoverBackdrop, accent = App.Settings.General.AccentColour, glassTransparency = App.Settings.General.GlassTransparency, glassTintHue = App.Settings.General.GlassTintHue }));
    public void PushWhatsNew(string fromVersion, string toVersion, List<ReleaseEntry> releases, bool stableChannel) => Push(JsonSerializer.Serialize(new { type = "whatsNew", fromVersion, toVersion, stableChannel, releases = releases.Select(release => new { version = release.Version, date = release.Published.ToString("d MMM"), notes = release.Notes, url = release.Url, isDev = release.IsDev }) }));
    public void ApplyUiScale() { if (webView.CoreWebView2 != null) webView.ZoomFactor = Math.Clamp(App.Settings.General.UiScale, 0.75, 1.5); }
    void PushSettings()
    {
        var library = JsonSerializer.SerializeToNode(App.Settings.Library)!;
        if (App.Settings.ActiveProfile is { } profile) library["AlbumSource"] = LibraryQueries.EffectiveSource(profile, App.Settings.Library) == "t" ? "tags" : "folders"; // the page browses what the index really has
        Push(JsonSerializer.Serialize(new { type = "settings", library, playback = new { App.Settings.Playback.QueueEnd, App.Settings.Playback.ContinueAdds, App.Settings.Playback.ContinueFrom }, hints = new { hidden = App.Settings.General.HideHints, dismissed = App.Settings.General.DismissedHints }, trackInfo = App.Settings.TrackInfo.Tabs.Where(tab => tab.On).Select(tab => tab.Key) }));
    }
    public void PushMeterSettings() => Push(JsonSerializer.Serialize(new { type = "meterSettings", referenceDbfs = App.Settings.Meters.ReferenceDbfs, autoReference = App.Settings.Meters.AutoReference, leaveFullWindowWhenSmall = App.Settings.Meters.LeaveFullWindowWhenSmall, styles = App.Settings.Meters.Styles.Where(style => style.On).Select(style => style.Key), designs = App.Settings.Meters.Designs() }, camelCase));
    public static readonly JsonSerializerOptions camelCase = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DictionaryKeyPolicy = null };
    void PushWindowState() => Push(JsonSerializer.Serialize(new { type = "window", glass = glassActive, frameless = App.Settings.General.Frameless, maximised = WindowState == WindowState.Maximized, fullScreen }));

    void OnPreviousThumb(object sender, EventArgs args) => _ = App.Session.RequestAsync(true, "playlist", "index", "-1");
    void OnPlayPauseThumb(object sender, EventArgs args) => _ = App.Session.RequestAsync(true, "pause");
    void OnNextThumb(object sender, EventArgs args) => _ = App.Session.RequestAsync(true, "playlist", "index", "+1");

    protected override void OnClosing(CancelEventArgs closingArgs)
    {
        if (App.IsQuitting) return;
        closingArgs.Cancel = true;
        if (!App.Settings.General.CloseToTray) { Dispatcher.BeginInvoke(App.Quit); return; } // after this Closing: Close() inside it throws
        if (!App.Settings.General.ShowTrayIcon) { Dispatcher.BeginInvoke(() => WindowState = WindowState.Minimized); return; } // no tray icon: keep running on the taskbar
        SaveBounds(); App.Settings.Save();
        Hide();
        if (!App.Settings.General.CloseToTrayTipShown)
        {
            App.ShowTip(L.T("WinSqueeze is still playing"), L.T("Closing the window hides it to the tray. Quit from the tray menu."));
            App.Settings.General.CloseToTrayTipShown = true; App.Settings.Save();
        }
    }
}
