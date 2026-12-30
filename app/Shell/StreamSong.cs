using System.Text.Json;
using System.Text.RegularExpressions;
using WinSqueeze.Server;
namespace WinSqueeze.Shell;

// The song playing inside a radio programme, station or other stream, from whatever the stream says. The artist may be missing, a channel's name or a sentence about the programme; the title may be "Artist - Song"; the album is often the programme or the station.
// Of tidies the names; TrackInfo.IdentifySongAsync finds the album the song is really on with the readers here
public sealed record StreamSong(string Artist, string Title)
{
    public record Known(string Artist, string Album);
    // "(Official Video)", "[2011 Remaster]", "- Remastered 2009", "(feat. Somebody)": not part of a song's or an album's name
    static readonly Regex inBrackets = new(@"\s*[(\[][^)\]]*\b(?:official|video|audio|lyrics?|visuali[sz]er|remaster(?:ed)?|deluxe|expanded|anniversary|edition|bonus|explicit|mono|stereo|hd|hq|4k|feat|ft|featuring|with)\b[^)\]]*[)\]]", RegexOptions.IgnoreCase);
    static readonly Regex afterDash = new(@"\s+[-–—]\s+(?:\d{4}\s+)?(?:digital\s+)?(?:remaster(?:ed)?|mono|stereo)\b.*$", RegexOptions.IgnoreCase), guest = new(@"\s+(?:feat|ft|featuring)\b\.?\s.*$", RegexOptions.IgnoreCase), inTwo = new(@"^(.+?)\s+[-–—]\s+(.+)$");
    static string Bare(string name) => guest.Replace(afterDash.Replace(inBrackets.Replace(name, ""), ""), "").Trim() is { Length: > 0 } bare ? bare : name.Trim();
    static string TidyArtist(string artist) => Regex.Replace(Regex.Replace(artist.Trim(), @"\s+-\s+Topic$", ""), "(?<=[a-z])VEVO$", "");
    // "All this week, Somebody sits in for somebody else…": what a programme says of itself between songs
    static bool IsSentence(string text) { var words = Regex.Split(text, @"\s+").Length; return text.Length > 100 || words > 12 || words > 5 && Regex.IsMatch(text, "[.!?…]$"); }
    static string Key(string name) => TrackInfo.Normalise(name);
    static string ArtistKey(string name) => Key(Regex.Replace(name, @"^the\s+", "", RegexOptions.IgnoreCase));

    // Artist "" = the stream names no song at the moment
    public static StreamSong Of(string streamArtist, string streamTitle)
    {
        string artist = TidyArtist(streamArtist), title = Bare(streamTitle);
        if (IsSentence(artist)) return new("", title);
        if (inTwo.Match(title) is { Success: true } two && (artist == "" || Key(two.Groups[1].Value) == Key(artist))) return new(artist != "" ? artist : TidyArtist(two.Groups[1].Value), two.Groups[2].Value);
        return new(artist, title);
    }
    // "Channel | Artist - Song": when nobody of the given name made the song, the title may hold both
    public StreamSong? FromTitle => inTwo.Match(Title) is { Success: true } two ? new(TidyArtist(two.Groups[1].Value), two.Groups[2].Value) : null;
    // The artist as written, then without guests, then the first of several
    public List<string> Names { get { var first = Regex.Split(Artist, @"\s*;\s*|\s+(?:feat|ft|featuring)\b\.?\s*", RegexOptions.IgnoreCase)[0]; return new[] { Artist, first, first.Split(", ")[0], Regex.Split(first, @",\s|\s+[&/]\s+")[0] }.Where(name => name != "" && !name.Equals("Various Artists", StringComparison.OrdinalIgnoreCase)).Distinct().ToList(); } }

    record Release(string Album, string Date, int Rank);
    const int notOfficial = 10;
    // The album it came out on, before singles, live albums and collections
    static int RankOf(string kind, List<string> others, bool official) => (others.Contains("Compilation") || others.Contains("DJ-mix") ? 5 : others.Contains("Live") ? 3 : kind == "Album" ? others.Count > 0 ? 1 : 0 : kind == "EP" ? 2 : kind == "Single" ? 4 : 6) + (official ? 0 : notOfficial);
    static bool SameAlbum(string first, string second) => Key(first) != "" && Key(second) != "" && Key(Bare(first)) == Key(Bare(second));
    static string Best(IEnumerable<Release> releases) => releases.OrderBy(release => release.Rank).ThenBy(release => release.Date == "" ? "9999" : release.Date, StringComparer.Ordinal).FirstOrDefault()?.Album ?? "";
    static IEnumerable<JsonElement> List(JsonElement owner, string name) => owner.ValueKind == JsonValueKind.Object && owner.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : Enumerable.Empty<JsonElement>();

    public string MusicBrainzAddress => $"https://musicbrainz.org/ws/2/recording/?query={Uri.EscapeDataString($"recording:\"{TrackInfo.LuceneEscape(Title)}\" AND ({string.Join(" OR ", Names.Select(name => $"artist:\"{TrackInfo.LuceneEscape(name)}\""))})")}&fmt=json&limit=100";
    // streamAlbum: what the stream calls its album. It wins when the song is on an album of that name, even one by various artists, which never counts otherwise
    public Known? ReadMusicBrainz(JsonElement reply, string streamAlbum)
    {
        var sameTitle = List(reply, "recordings").Where(recording => Key(Bare(LyrionClient.ReadString(recording, "title"))) == Key(Title)).ToList();
        foreach (var name in Names)
        {
            var recordings = sameTitle.Where(recording => IsBy(List(recording, "artist-credit").Select(credit => LyrionClient.ReadString(credit, "name")).ToList(), name)).ToList(); if (recordings.Count == 0) continue;
            var releases = new List<Release>();
            foreach (var release in recordings.SelectMany(recording => List(recording, "releases")))
            {
                var group = release.TryGetProperty("release-group", out var found) ? found : default; string title = LyrionClient.ReadString(release, "title"), status = LyrionClient.ReadString(release, "status"), album = LyrionClient.ReadString(group, "title");
                var named = SameAlbum(title, streamAlbum); if (!named && List(release, "artist-credit").Any(credit => LyrionClient.ReadString(credit, "name") == "Various Artists")) continue;
                releases.Add(new(album != "" ? album : title, LyrionClient.ReadString(release, "date"), named ? -1 : RankOf(LyrionClient.ReadString(group, "primary-type"), List(group, "secondary-types").Select(type => type.GetString() ?? "").ToList(), status is "" or "Official")));
            }
            return new(name, Best(releases));
        }
        return null;
    }
    // Apple's music search, which needs no account, for when MusicBrainz is busy or doesn't know the song
    public string AppleAddress => $"https://itunes.apple.com/search?entity=song&limit=50&term={Uri.EscapeDataString(Names[^1] + " " + Title)}";
    public Known? ReadApple(JsonElement reply, string streamAlbum)
    {
        var sameTitle = List(reply, "results").Where(result => LyrionClient.ReadString(result, "collectionName") != "" && Key(Bare(LyrionClient.ReadString(result, "trackName"))) == Key(Title)).ToList();
        foreach (var name in Names)
        {
            var hits = sameTitle.Where(result => IsBy(new StreamSong(LyrionClient.ReadString(result, "artistName"), "").Names, name)).ToList(); if (hits.Count == 0) continue;
            var releases = new List<Release>();
            foreach (var hit in hits)
            {
                var listed = LyrionClient.ReadString(hit, "collectionName"); var named = SameAlbum(listed, streamAlbum); if (!named && LyrionClient.ReadString(hit, "collectionArtistName") == "Various Artists") continue;
                var others = Regex.IsMatch(listed, @"\b(greatest|best of|hits|collection|essential|anthology|ultimate|gold|now that['’]s)\b", RegexOptions.IgnoreCase) ? new List<string> { "Compilation" } : Regex.IsMatch(listed, @"\blive\b", RegexOptions.IgnoreCase) ? new List<string> { "Live" } : new();
                releases.Add(new(Bare(Regex.Replace(listed, " - (Single|EP)$", "")), LyrionClient.ReadString(hit, "releaseDate"), named ? -1 : RankOf(listed.EndsWith(" - Single") ? "Single" : listed.EndsWith(" - EP") ? "EP" : "Album", others, true)));
            }
            return new(name, Best(releases));
        }
        return null;
    }
    static bool IsBy(List<string> credited, string wanted) => credited.Append(string.Concat(credited)).Any(name => ArtistKey(name) == ArtistKey(wanted));
}
