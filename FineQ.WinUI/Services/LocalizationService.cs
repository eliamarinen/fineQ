#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace FineQ.Windows.Services;

/// <summary>A selectable display language for the fineQ UI.</summary>
public sealed record AppLanguage(string Code, string NativeName, bool IsRightToLeft = false)
{
    public override string ToString() => NativeName;
}

/// <summary>
/// Runtime JSON-based localization loader backed by <c>Assets\Locales\*.json</c>.
/// Works unpackaged (Velopack) without PRI/MRT compilation, supports instant live switching,
/// and falls back cleanly to English if a key or file is missing.
/// </summary>
public sealed class LocalizationService
{
    public const string AutoCode = "auto";

    // Declared before Instance: static initializers run in textual order, and the
    // Instance constructor calls ResolveEffectiveCode, which reads AvailableCodes.
    private static readonly HashSet<string> AvailableCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "hu", "zh", "es", "fr", "de", "pt", "ru", "ja", "ko", "ar", "hi",
    };

    public static IReadOnlyList<AppLanguage> SupportedLanguages { get; } = new[]
    {
        new AppLanguage(AutoCode, "System default"),
        new AppLanguage("en", "English"),
        new AppLanguage("hu", "Magyar (Hungarian)"),
        new AppLanguage("zh", "简体中文 (Chinese)"),
        new AppLanguage("es", "Español (Spanish)"),
        new AppLanguage("fr", "Français (French)"),
        new AppLanguage("de", "Deutsch (German)"),
        new AppLanguage("pt", "Português (Portuguese)"),
        new AppLanguage("ru", "Русский (Russian)"),
        new AppLanguage("ja", "日本語 (Japanese)"),
        new AppLanguage("ko", "한국어 (Korean)"),
        new AppLanguage("ar", "العربية (Arabic)", IsRightToLeft: true),
        new AppLanguage("hi", "हिन्दी (Hindi)"),
    };

    public static LocalizationService Instance { get; } = new();

    private readonly Dictionary<string, string> _english = new(StringComparer.Ordinal);
    private Dictionary<string, string> _active = new(StringComparer.Ordinal);
    private string _selectedCode = AutoCode;
    private string _effectiveCode = "en";

    public event EventHandler? LanguageChanged;

    public string SelectedCode => _selectedCode;

    public string EffectiveCode => _effectiveCode;

    public bool IsRightToLeft => string.Equals(_effectiveCode, "ar", StringComparison.OrdinalIgnoreCase);

    private LocalizationService()
    {
        LoadFile("en", _english);
        _selectedCode = LoadPersistedCode();
        ApplyCode(_selectedCode, raiseEvent: false);
    }

    public void SetLanguage(string code)
    {
        var normalized = string.IsNullOrWhiteSpace(code) ? AutoCode : code.Trim().ToLowerInvariant();
        if (normalized != AutoCode && !AvailableCodes.Contains(normalized))
        {
            normalized = AutoCode;
        }

        _selectedCode = normalized;
        SavePersistedCode(normalized);
        ApplyCode(normalized, raiseEvent: true);
    }

    public string Translate(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        if (_active.TryGetValue(key, out var value) && !string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (_english.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
        {
            return fallback;
        }

        return key;
    }

    public string Format(string key, params object[] args)
    {
        var template = Translate(key);
        if (args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return template;
        }
    }

    public string DisplayNameFor(AppLanguage language) =>
        language.Code == AutoCode ? Translate("lang.auto") : language.NativeName;

    private void ApplyCode(string code, bool raiseEvent)
    {
        var resolved = ResolveEffectiveCode(code);
        _effectiveCode = resolved;

        if (resolved == "en")
        {
            _active = _english;
        }
        else
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            LoadFile(resolved, dict);
            _active = dict.Count > 0 ? dict : _english;
        }

        if (raiseEvent)
        {
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string ResolveEffectiveCode(string code)
    {
        if (code != AutoCode && AvailableCodes.Contains(code))
        {
            return code;
        }

        var culture = CultureInfo.CurrentUICulture;
        var twoLetter = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        if (AvailableCodes.Contains(twoLetter))
        {
            return twoLetter;
        }

        return "en";
    }

    private static void LoadFile(string code, Dictionary<string, string> target)
    {
        target.Clear();
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Locales", code + ".json");
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.String)
                {
                    target[prop.Name] = prop.Value.GetString() ?? string.Empty;
                }
            }
        }
        catch (Exception)
        {
            // Keep partial/empty target; caller falls back to English.
        }
    }

    private static string SettingsFilePath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "fineQ");
        return Path.Combine(dir, "ui-language.txt");
    }

    private static string LoadPersistedCode()
    {
        try
        {
            var path = SettingsFilePath();
            if (!File.Exists(path))
            {
                return AutoCode;
            }

            var text = File.ReadAllText(path).Trim().ToLowerInvariant();
            if (text == AutoCode || AvailableCodes.Contains(text))
            {
                return text;
            }
        }
        catch (Exception)
        {
        }

        return AutoCode;
    }

    private static void SavePersistedCode(string code)
    {
        try
        {
            var path = SettingsFilePath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, code);
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>Short static convenience accessor for localized strings.</summary>
public static class L
{
    public static string T(string key) => LocalizationService.Instance.Translate(key);

    public static string F(string key, params object[] args) =>
        LocalizationService.Instance.Format(key, args);
}
