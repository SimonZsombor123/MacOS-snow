using System.IO;
using System.Text.Json;

namespace DesktopSnow;

internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "DesktopSnow",
        "settings.json");

    public SnowfallSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return new SnowfallSettings();
        }

        try
        {
            var json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<SnowfallSettings>(json, JsonOptions)
                ?? throw new InvalidDataException("The settings file did not contain settings.");
            settings.ClampValues();
            return settings;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"Could not parse settings at '{_settingsPath}'.", exception);
        }
    }

    public void Save(SnowfallSettings settings)
    {
        var directory = Path.GetDirectoryName(_settingsPath)
            ?? throw new InvalidOperationException("The settings folder could not be determined.");
        Directory.CreateDirectory(directory);

        var temporaryPath = _settingsPath + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(temporaryPath, json);
        File.Move(temporaryPath, _settingsPath, overwrite: true);
    }
}
