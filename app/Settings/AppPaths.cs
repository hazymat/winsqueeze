using System.IO;
using System.Security.Cryptography;
namespace WinSqueeze.Settings;

public static class AppPaths
{
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WinSqueeze.exe");
    public static string ExeFolder => Path.GetDirectoryName(ExePath) ?? AppContext.BaseDirectory;
#if PORTABLE
    public const bool IsPortable = true;
#else
    // portable.txt next to the exe also forces portable data, for a hand-copied folder
    public static readonly bool IsPortable = File.Exists(Path.Combine(ExeFolder, "portable.txt"));
#endif
    // Portable: data next to the exe. Installed: outside Velopack's own folder, so an update or reinstall never touches it
    public static readonly string DataFolder = IsPortable ? Path.Combine(ExeFolder, "WinSqueeze-data") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSqueeze-data");
    public static string LegacyDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinSqueeze");
    public static string SettingsFile => Path.Combine(DataFolder, "settings.json");
    public static string LogsFolder => Directory.CreateDirectory(Path.Combine(DataFolder, "logs")).FullName;
#if PORTABLE
    // The single-file exe unpacks to a temp folder that changes with each version, so a firewall would ask about the player every time: run it from a fixed place in the data folder
    static readonly Lazy<string> fixedSqueezeliteFolder = new(PlaceSqueezelite);
    public static string SqueezeliteFolder => fixedSqueezeliteFolder.Value;

    static string PlaceSqueezelite()
    {
        var unpackedFolder = Path.Combine(AppContext.BaseDirectory, "squeezelite");
        try
        {
            var fixedFolder = Directory.CreateDirectory(Path.Combine(DataFolder, "squeezelite")).FullName;
            foreach (var unpackedFile in Directory.GetFiles(unpackedFolder))
            {
                var fixedFile = Path.Combine(fixedFolder, Path.GetFileName(unpackedFile));
                if (SameContent(unpackedFile, fixedFile)) continue;
                // A player still closing locks its exe against overwriting, but Windows lets it be renamed
                if (File.Exists(fixedFile)) File.Move(fixedFile, fixedFile + ".old", true);
                File.Copy(unpackedFile, fixedFile);
            }
            return fixedFolder;
        }
        catch { return unpackedFolder; } // e.g. a read-only drive: play from the unpacked copy
    }

    static bool SameContent(string firstPath, string secondPath)
    {
        if (!File.Exists(secondPath) || new FileInfo(firstPath).Length != new FileInfo(secondPath).Length) return false;
        using var firstFile = File.OpenRead(firstPath); using var secondFile = File.OpenRead(secondPath);
        return SHA256.HashData(firstFile).AsSpan().SequenceEqual(SHA256.HashData(secondFile));
    }
#else
    public static string SqueezeliteFolder => Path.Combine(AppContext.BaseDirectory, "squeezelite");
#endif
    public static string SqueezeliteExe => Path.Combine(SqueezeliteFolder, "squeezelite-ffmpeg-x64.exe");
}
