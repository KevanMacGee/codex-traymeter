using System.Text.Json;

namespace CodexTraymeter;

internal enum DisplayMode { Remaining, Used }

internal readonly record struct Settings(DisplayMode Display, bool AutoUseBankedReset)
{
    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexTraymeter");
    private static readonly string FilePath = Path.Combine(DataDirectory, "settings.json");
    internal static readonly string ResetGuardPath = Path.Combine(DataDirectory, "reset-guard.json");

    public static Settings Load()
    {
        try { return Parse(File.ReadAllText(FilePath)); }
        catch { return default; }
    }

    internal static Settings Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var display = root.GetProperty("display").GetString() == "Used" ? DisplayMode.Used : DisplayMode.Remaining;
        bool enabled = root.TryGetProperty("autoUseBankedReset", out var flag) && flag.ValueKind == JsonValueKind.True;
        return new Settings(display, enabled);
    }

    internal string Serialize() => JsonSerializer.Serialize(new
    {
        display = Display.ToString(),
        autoUseBankedReset = AutoUseBankedReset
    });

    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".tmp", Serialize());
            File.Move(FilePath + ".tmp", FilePath, true);
            return true;
        }
        catch { return false; }
    }
}
