#nullable enable

using System;
using System.IO;
using System.Text.Json;

namespace FineQ.Windows.Services;

/// <summary>
/// Persists experimental Fluent.Ribbon UX preferences in
/// <c>%AppData%\fineQ\ribbon-preferences.json</c>.
/// </summary>
internal sealed class RibbonPreferences
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
    };

    private readonly string _storagePath;

    public RibbonPreferences(string? storagePath = null)
    {
        _storagePath = string.IsNullOrWhiteSpace(storagePath)
            ? Path.Combine(FineQPaths.Root, "ribbon-preferences.json")
            : storagePath;
        Load();
    }

    public bool HasCompletedFirstLaunchPrompt { get; set; }

    public bool RememberTabAcrossCues { get; set; } = true;

    public void Load()
    {
        try
        {
            if (!File.Exists(_storagePath))
            {
                return;
            }

            var json = File.ReadAllText(_storagePath);
            var dto = JsonSerializer.Deserialize<RibbonPreferencesDto>(json);
            if (dto is null)
            {
                return;
            }

            HasCompletedFirstLaunchPrompt = dto.HasCompletedFirstLaunchPrompt;
            RememberTabAcrossCues = dto.RememberTabAcrossCues;
        }
        catch (Exception error)
        {
            AppLog.Warn("RIBBON_PREFS_LOAD", error.Message);
        }
    }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var dto = new RibbonPreferencesDto(
                HasCompletedFirstLaunchPrompt,
                RememberTabAcrossCues);
            var json = JsonSerializer.Serialize(dto, SerializerOptions);
            var tempPath = _storagePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _storagePath, overwrite: true);
        }
        catch (Exception error)
        {
            AppLog.Warn("RIBBON_PREFS_SAVE", error.Message);
        }
    }

    private sealed record RibbonPreferencesDto(
        bool HasCompletedFirstLaunchPrompt,
        bool RememberTabAcrossCues);
}
