using System.IO;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;
using WinSqueeze.Offline;
using WinSqueeze.Settings;
namespace WinSqueeze.Audio;

// The big waveform (SPEC.md › Transport): how loud a track is, four values a second from 0 to 100, read from the downloaded copy or fetched from Lyrion like a download and decoded by Windows (Media Foundation).
// Only asked for when the mouse reaches the seek bar, so it costs no traffic and wakes no drive otherwise. Kept on disk, so each track is read once. Empty when Windows can't decode the file
public static class TrackWaveform
{
    const int slotsPerSecond = 4, tracksKept = 3000;
    static readonly object readLock = new();
    static readonly HashSet<string> undecodable = new(); // not fetched again until the next start
    static (string key, Task<int[]> reading, CancellationTokenSource stop)? latest; // one at a time: another track stops the one before
    static string CacheFolder => Path.Combine(AppPaths.DataFolder, "waveforms");

    public static Task<int[]> ReadAsync(Dictionary<string, object?> track, ServerProfile? profile, Func<long, OfflineTrack?> findDownloaded)
    {
        string Text(string name) => Convert.ToString(track.GetValueOrDefault(name)) ?? "";
        var trackId = Convert.ToInt64(track["id"]); var url = Text("url");
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url + "|" + Text("duration"))))[..32];
        lock (readLock)
        {
            if (latest is { } running && running.key == key && !running.reading.IsCompleted) return running.reading;
            latest?.stop.Cancel();
            var stop = new CancellationTokenSource();
            var reading = Task.Run(() => LoadAsync(key, trackId, url, DownloadManager.Extension(url, Text("content_type")), profile, findDownloaded, stop.Token));
            latest = (key, reading, stop);
            return reading;
        }
    }

    static async Task<int[]> LoadAsync(string key, long trackId, string url, string extension, ServerProfile? profile, Func<long, OfflineTrack?> findDownloaded, CancellationToken stopToken)
    {
        var cacheFile = Path.Combine(CacheFolder, key); string? fetchedFile = null; var decoding = false;
        lock (readLock) if (undecodable.Contains(key)) return Array.Empty<int>();
        try
        {
            if (File.Exists(cacheFile)) return File.ReadAllBytes(cacheFile).Select(slot => (int)slot).ToArray();
            var source = findDownloaded(trackId)?.Path is { } downloadedPath && File.Exists(downloadedPath) ? downloadedPath : null;
            if (source == null)
            {
                if (profile is not { Host.Length: > 0 }) return Array.Empty<int>();
                source = fetchedFile = Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "WinSqueeze-waveform")).FullName, Guid.NewGuid().ToString("N") + extension);
                await FolderCopy.FetchAsync(profile, trackId, fetchedFile, stopToken);
            }
            decoding = true;
            var slots = Scale(CueSection(Loudness(source, stopToken), url));
            Directory.CreateDirectory(CacheFolder); File.WriteAllBytes(cacheFile, slots); Trim();
            return slots.Select(slot => (int)slot).ToArray();
        }
        catch (OperationCanceledException) { return Array.Empty<int>(); }
        catch (Exception readError) { if (decoding) lock (readLock) undecodable.Add(key); Shell.CrashReporter.Write("Waveform: " + extension, readError, false); return Array.Empty<int>(); }
        finally { if (fetchedFile != null) try { File.Delete(fetchedFile); } catch { } }
    }

    static List<double> Loudness(string file, CancellationToken stopToken)
    {
        using var reader = new MediaFoundationReader(file);
        var samples = reader.ToSampleProvider(); var slotLoudness = new List<double>();
        var buffer = new float[Math.Max(1, samples.WaveFormat.SampleRate / slotsPerSecond) * samples.WaveFormat.Channels];
        while (true)
        {
            stopToken.ThrowIfCancellationRequested();
            var filled = 0; int read;
            while (filled < buffer.Length && (read = samples.Read(buffer, filled, buffer.Length - filled)) > 0) filled += read;
            if (filled == 0) return slotLoudness;
            var energy = 0.0; for (var index = 0; index < filled; index++) energy += buffer[index] * (double)buffer[index];
            slotLoudness.Add(Math.Sqrt(energy / filled));
            if (filled < buffer.Length) return slotLoudness;
        }
    }

    // A track of a CD ripped to one file: Lyrion's address ends in #start-end (seconds) and the download is the whole file
    internal static List<double> CueSection(List<double> slotLoudness, string url)
    {
        var bounds = url[(url.LastIndexOf('#') + 1)..].Split('-');
        if (!url.Contains('#') || bounds.Length != 2 || !double.TryParse(bounds[0], System.Globalization.CultureInfo.InvariantCulture, out var startSecond) || !double.TryParse(bounds[1], System.Globalization.CultureInfo.InvariantCulture, out var endSecond)) return slotLoudness;
        return slotLoudness.Skip((int)(startSecond * slotsPerSecond)).Take((int)Math.Ceiling((endSecond - startSecond) * slotsPerSecond)).ToList();
    }
    internal static byte[] Scale(List<double> slotLoudness) { var loudest = Math.Max(1e-6, slotLoudness.DefaultIfEmpty().Max()); return slotLoudness.Select(loudness => (byte)Math.Round(100 * Math.Pow(loudness / loudest, 1.1))).ToArray(); }
    static void Trim() { foreach (var oldFile in new DirectoryInfo(CacheFolder).GetFiles().OrderByDescending(file => file.LastWriteTimeUtc).Skip(tracksKept)) try { oldFile.Delete(); } catch { } }
}
