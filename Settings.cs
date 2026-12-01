using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace TrayHub;

sealed class Settings
{
    public int CheckEveryHours { get; set; } = 6;
    public bool NotifyOnUpdates { get; set; } = true;
    public Dictionary<string, bool> Managers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Ignored { get; set; } = new();
    public DateTime? LastCheck { get; set; }

    public bool IsEnabled(string manager) => !Managers.TryGetValue(manager, out var on) || on;
}

static class SettingsStore
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrayHub");
    public static readonly string FilePath = Path.Combine(Dir, "settings.json");
    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Opts) ?? new Settings();
        }
        catch { /* corrupt file: fall back to defaults */ }
        return new Settings();
    }

    public static void Save(Settings s)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, Opts));
            File.Move(tmp, FilePath, true);
        }
        catch { /* best effort */ }
    }
}
