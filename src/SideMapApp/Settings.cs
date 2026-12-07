using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace SideMapApp;

/// <summary>Where the game is and which monitor the window fills. Kept in %LOCALAPPDATA%\SideMapApp\settings.json.</summary>
public sealed class Settings
{
    /// <summary>The World of Warcraft folder: the one holding .build.info and _forever_.</summary>
    public string GamePath { get; set; } = DefaultGamePath();

    /// <summary>The monitor the window first opens on, by device name (\\.\DISPLAY2). Empty: the rightmost side monitor.
    /// After that it opens where it was closed.</summary>
    public string Monitor { get; set; } = "";

    /// <summary>Where the window was when it closed. Empty until the first close.</summary>
    public WindowSpot? Window { get; set; }

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideMapApp");

    static string FilePath => Path.Combine(Folder, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (JsonException) { } // a hand edit gone wrong: start from defaults rather than not at all
        return new Settings();
    }

    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Adds an error the app carried on past to errors.txt beside the settings, so it can be found later.</summary>
    public static void LogError(Exception e)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "errors.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {e}\n\n");
        }
        catch (IOException) { } // the log itself failing mustn't stop the reading either
    }

    // The launcher records the last game folder it ran (D:\World of Warcraft\_forever_\); its parent is the install.
    static string DefaultGamePath()
    {
        var path = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft",
            "InstallPath", null) as string;
        if (string.IsNullOrEmpty(path)) return @"C:\Program Files (x86)\World of Warcraft";
        var dir = new DirectoryInfo(path.TrimEnd('\\', '/'));
        return dir.Name.StartsWith('_') && dir.Parent != null ? dir.Parent.FullName : dir.FullName;
    }
}
