using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using WinSqueeze.Server;
using WinSqueeze.Settings;
namespace WinSqueeze.Shell;

// Live state of the selected player from Lyrion (polled ~1 s while visible, slower when hidden) and the commands the UI sends
public sealed class PlayerSession
{
    readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    int pollTick;
    bool polling, pollAgain; // a poll asked for mid-poll runs straight after, so the state after the last command always arrives
    public string SelectedPlayerId { get; set; } = "";
    public string LastStatusJson { get; private set; } = "{}";
    public string LastPlayersJson { get; private set; } = "[]";
    public JsonElement LastStatus { get; private set; }
    public event Action? StatusUpdated;
    public event Action? PlayersUpdated;
    public event Action? ServerUnreachable; // several polls in a row failed
    int failedPolls; bool slowLogged;
    public string LastPollError { get; private set; } = ""; // for logs\connection.log
    App App => App.Instance;
    public string PlayerId => SelectedPlayerId == "" ? App.Settings.PlayerMac : SelectedPlayerId;

    // At launch, the player picked last; dropped for this PC if the server's player list doesn't have it
    string rememberedPlayerId = "";
    public void ReturnTo(string playerId) { SelectedPlayerId = rememberedPlayerId = playerId; }
    public void Start() { pollTimer.Tick += async (sender, args) => await PollAsync(); pollTimer.Start(); }
    public void SetVisible(bool windowVisible) => pollTimer.Interval = TimeSpan.FromSeconds(windowVisible ? 1 : 5);

    // Sync groups (multi-room) and each grouped player's own volume, for the picker; the offline server has neither
    public string LastSyncGroupsJson { get; private set; } = "[]";
    public string LastGroupVolumesJson { get; private set; } = "{}";
    async Task LoadSyncGroupsAsync()
    {
        if (App.IsOffline) { LastSyncGroupsJson = "[]"; LastGroupVolumesJson = "{}"; return; }
        try
        {
            var syncGroups = await App.ServerRequestAsync("", "syncgroups", "?");
            var groups = new List<List<string>>(); var volumes = new Dictionary<string, int>();
            if (syncGroups.ValueKind == JsonValueKind.Object && syncGroups.TryGetProperty("syncgroups_loop", out var groupsLoop))
                foreach (var group in groupsLoop.EnumerateArray()) groups.Add(Server.LyrionClient.ReadString(group, "sync_members").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList());
            foreach (var memberId in groups.SelectMany(members => members)) volumes[memberId] = Math.Abs(Server.LyrionClient.ReadInt(await App.ServerRequestAsync(memberId, "mixer", "volume", "?"), "_volume"));
            LastSyncGroupsJson = JsonSerializer.Serialize(groups); LastGroupVolumesJson = JsonSerializer.Serialize(volumes);
        }
        catch { }
    }

    public async Task RefreshPlayersAsync() { pollTick = 0; await Task.Delay(300); await PollAsync(); } // power changes show at once, not on the next 10-poll round

    public async Task PollAsync()
    {
        if (polling) { pollAgain = true; return; }
        if (App.Settings.ActiveProfile is not { Host.Length: > 0 }) return;
        polling = true;
        try
        {
            LastStatus = await App.ServerPollAsync(PlayerId, "status", 0, 500, "tags:aAcdlKjJotTIrsSeNfYmuy");
            failedPolls = 0; slowLogged = false;
            LastStatusJson = LastStatus.ValueKind == JsonValueKind.Undefined ? "{}" : LastStatus.GetRawText();
            StatusUpdated?.Invoke();
            if (pollTick++ % 10 == 0)
            {
                var players = await App.ServerPollAsync("", "players", 0, 50);
                LastPlayersJson = players.ValueKind == JsonValueKind.Object && players.TryGetProperty("players_loop", out var playersLoop) ? playersLoop.GetRawText() : "[]";
                if (rememberedPlayerId != "") { if (SelectedPlayerId == rememberedPlayerId && !LastPlayersJson.Contains($"\"{rememberedPlayerId}\"")) { SelectedPlayerId = ""; pollAgain = true; } rememberedPlayerId = ""; }
                await LoadSyncGroupsAsync();
                PlayersUpdated?.Invoke();
            }
        }
        catch (Exception pollError)
        {
            LastPollError = pollError is TaskCanceledException ? $"no reply in {WinSqueeze.Offline.ConnectionCheck.ReplyTimeoutSeconds} s" : WinSqueeze.Offline.ConnectionCheck.ErrorDetail(pollError);
            // Only a server that can't be reached counts towards going offline; slow or erroring replies with the port answering stay online
            if (!App.IsOffline && App.Settings.ActiveProfile is { } profile && await WinSqueeze.Offline.ConnectionCheck.PortProblemAsync(profile) == "")
            {
                if (!slowLogged) { slowLogged = true; WinSqueeze.Offline.ConnectionCheck.Log("status check failed but Lyrion's port answers, staying online: " + LastPollError.Replace(profile.Host, "<server>")); }
            }
            else if (++failedPolls == 5 && !App.IsOffline) ServerUnreachable?.Invoke();
        }
        finally { polling = false; }
        if (pollAgain) { pollAgain = false; await PollAsync(); }
    }

    // Player commands go one at a time, so a fast volume drag can't land out of order (a late 98 overwriting the final 100)
    readonly SemaphoreSlim playerCommandGate = new(1, 1);
    public async Task<JsonElement> RequestAsync(bool forPlayer, params object[] command)
    {
        JsonElement result;
        if (forPlayer) { await playerCommandGate.WaitAsync(); try { result = await App.ServerRequestAsync(PlayerId, command); } finally { playerCommandGate.Release(); } }
        else result = await App.ServerRequestAsync("", command);
        if (forPlayer) { await Task.Delay(150); await PollAsync(); }
        return result;
    }

    // mode: load (replace queue), insert (play next), add (add to queue)
    public async Task PlayTracksAsync(List<long> trackIds, string mode, int startIndex)
    {
        if (trackIds.Count == 0) return;
        await RequestAsync(true, "playlistcontrol", $"cmd:{mode}", "track_id:" + string.Join(",", trackIds));
        if (mode == "load" && startIndex > 0) await RequestAsync(true, "playlist", "index", startIndex);
    }

    // Saves a Lyrion playlist (a deliberate, user-initiated write) and optionally favourites it
    public async Task<string> SavePlaylistAsync(string playlistName, List<string> trackUrls, bool addToFavourites, Action<int, int>? progress = null)
    {
        JsonElement created;
        try { created = await RequestAsync(false, "playlists", "new", $"name:{playlistName}"); }
        // Without a Playlists folder Lyrion makes none, and hangs up instead of saying why
        catch (System.Net.Http.HttpRequestException) when (!App.IsOffline)
        {
            if (LyrionClient.ReadString(await RequestAsync(false, "pref", "playlistdir", "?"), "_p2") == "") throw new InvalidOperationException(L.T("This server has no Playlists folder, so it can't save playlists."));
            throw;
        }
        var playlistId = LyrionClient.ReadString(created, "playlist_id");
        if (playlistId == "") throw new InvalidOperationException(LyrionClient.ReadString(created, "overwritten_playlist_id") != "" ? L.T("A playlist with that name already exists.") : L.T("The server did not create the playlist."));
        await AddToPlaylistAsync(playlistId, trackUrls, progress);
        if (addToFavourites)
        {
            var playlistInfo = await RequestAsync(false, "playlists", 0, 1, $"playlist_id:{playlistId}", "tags:u");
            if (playlistInfo.ValueKind == JsonValueKind.Object && playlistInfo.TryGetProperty("playlists_loop", out var playlistsLoop))
                foreach (var playlistItem in playlistsLoop.EnumerateArray()) await RequestAsync(false, "favorites", "add", $"url:{LyrionClient.ReadString(playlistItem, "url")}", $"title:{playlistName}");
        }
        return playlistId;
    }

    // Lyrion adds one track per request: one kept-alive connection for the lot (a new one each time made big playlists crawl), reporting progress
    public async Task AddToPlaylistAsync(string playlistId, List<string> trackUrls, Action<int, int>? progress = null)
    {
        using var lyrionClient = new LyrionClient(App.Settings.ActiveProfile!);
        for (var index = 0; index < trackUrls.Count; index++)
        {
            await lyrionClient.RequestAsync("", "playlists", "edit", "cmd:add", $"playlist_id:{playlistId}", $"url:{trackUrls[index]}");
            if (index % 5 == 4 || index == trackUrls.Count - 1) progress?.Invoke(index + 1, trackUrls.Count);
        }
    }

    public static string DraftPath => Path.Combine(AppPaths.DataFolder, "playlist-draft.json");
}
