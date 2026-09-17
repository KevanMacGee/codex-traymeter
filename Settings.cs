using System.Text.Json;

namespace CodexTraymeter;

internal enum DisplayMode { Remaining, Used }

internal static class Settings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexTraymeter", "settings.json");

    public static DisplayMode Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
            return doc.RootElement.GetProperty("display").GetString() == "Used" ? DisplayMode.Used : DisplayMode.Remaining;
        }
        catch { return DisplayMode.Remaining; }
    }

    public static bool Save(DisplayMode mode)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(new { display = mode.ToString() }));
            File.Move(FilePath + ".tmp", FilePath, true);
            return true;
        }
        catch { return false; }
    }
}
