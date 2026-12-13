#nullable enable

using System;
using System.Collections.Generic;
using System.Text;
using Microsoft.UI.Input;
using Windows.System;
using Windows.UI.Core;

namespace FineQ.Windows.Services;

/// <summary>
/// A physical key plus the modifier chord needed to fire one fineQ operator command.
///
/// The key is matched physically (through <see cref="KeyType"/>) so a binding keeps working
/// when the keyboard layout changes the character on the key. Shift is carried as a modifier
/// rather than folded into the key, which keeps Ctrl+Shift+]-style chords stable.
/// </summary>
internal sealed record KeyChord
{
    public static readonly KeyModifiers ShortcutModifiers =
        KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Windows;

    public KeyChord(KeyType key, KeyModifiers modifiers)
    {
        Key = key;
        Modifiers = modifiers & ShortcutModifiers;
    }

    public KeyType Key { get; }

    public KeyModifiers Modifiers { get; }

    public bool HasModifiers => Modifiers != KeyModifiers.None;

    /// <summary>Human-readable shortcut, for example "Ctrl+Alt+P", "Esc" or "Space".</summary>
    public string Display
    {
        get
        {
            var text = new StringBuilder();
            if ((Modifiers & KeyModifiers.Control) != 0) text.Append("Ctrl+");
            if ((Modifiers & KeyModifiers.Alt) != 0) text.Append("Alt+");
            if ((Modifiers & KeyModifiers.Shift) != 0) text.Append("Shift+");
            if ((Modifiers & KeyModifiers.Windows) != 0) text.Append("Win+");
            text.Append(KeyLabel(Key));
            return text.ToString();
        }
    }

    public bool Matches(KeyType key, KeyModifiers modifiers) =>
        Key == key && (modifiers & ShortcutModifiers) == Modifiers;

    /// <summary>
    /// The shortcut text for a menu item's KeyboardAcceleratorTextOverride. Menus only take
    /// gestures with modifiers: an unmodified binding would fire while the operator is typing
    /// in a cue name, and Windows-key chords belong to the shell.
    /// </summary>
    public string? MenuGestureText =>
        HasModifiers && Key != KeyType.None && (Modifiers & KeyModifiers.Windows) == 0
            ? Display
            : null;

    /// <summary>Returns null for modifier-only keys, which cannot be a command trigger.</summary>
    public static KeyChord? FromKey(KeyType key, KeyModifiers modifiers)
    {
        if (key == KeyType.None || IsModifierKey(key))
        {
            return null;
        }

        return new KeyChord(key, modifiers);
    }

    /// <summary>Builds a chord straight from a WinUI key event's key and modifier state.</summary>
    public static KeyChord? FromVirtualKey(VirtualKey key, VirtualKeyModifiers modifiers) =>
        FromKey(KeyTypeMap.FromVirtualKey(key), KeyTypeMap.FromKeyModifiers(modifiers));

    /// <summary>
    /// The modifier state for the key event currently being processed. WinUI key events carry
    /// the key but not the modifiers, so a view calls this from its KeyDown handler.
    /// </summary>
    public static KeyModifiers GetCurrentModifiers()
    {
        var modifiers = KeyModifiers.None;
        if (IsDown(VirtualKey.Control)) modifiers |= KeyModifiers.Control;
        if (IsDown(VirtualKey.Menu)) modifiers |= KeyModifiers.Alt;
        if (IsDown(VirtualKey.Shift)) modifiers |= KeyModifiers.Shift;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
        {
            modifiers |= KeyModifiers.Windows;
        }

        return modifiers;
    }

    public static bool IsModifierKey(KeyType key) =>
        key is KeyType.LeftCtrl or KeyType.RightCtrl
            or KeyType.LeftAlt or KeyType.RightAlt
            or KeyType.LeftShift or KeyType.RightShift
            or KeyType.LWin or KeyType.RWin
            or KeyType.System;

    public static string KeyLabel(KeyType key)
    {
        if ((int)key >= (int)KeyType.D0 && (int)key <= (int)KeyType.D9)
        {
            return ((int)key - (int)KeyType.D0).ToString();
        }

        if ((int)key >= (int)KeyType.NumPad0 && (int)key <= (int)KeyType.NumPad9)
        {
            return "Num" + ((int)key - (int)KeyType.NumPad0);
        }

        if ((int)key >= (int)KeyType.A && (int)key <= (int)KeyType.Z)
        {
            return key.ToString();
        }

        return key switch
        {
            KeyType.Space => "Space",
            KeyType.Escape => "Esc",
            KeyType.Return => "Enter",
            KeyType.Tab => "Tab",
            KeyType.Back => "Backspace",
            KeyType.Delete => "Delete",
            KeyType.Insert => "Insert",
            KeyType.Home => "Home",
            KeyType.End => "End",
            KeyType.Prior => "PageUp",
            KeyType.Next => "PageDown",
            KeyType.Up => "Up",
            KeyType.Down => "Down",
            KeyType.Left => "Left",
            KeyType.Right => "Right",
            KeyType.OemCloseBrackets => "]",
            KeyType.OemOpenBrackets => "[",
            KeyType.OemPeriod => ".",
            KeyType.OemComma => ",",
            KeyType.OemMinus => "-",
            KeyType.OemPlus => "+",
            KeyType.OemQuestion => "/",
            KeyType.OemSemicolon => ";",
            KeyType.OemQuotes => "'",
            KeyType.OemBackslash => "\\",
            KeyType.OemTilde => "`",
            _ => key.ToString(),
        };
    }

    public KeyChordJson ToJson() => new()
    {
        Key = Key.ToString(),
        Modifiers = ModifierNames(Modifiers).ToArray(),
    };

    public static KeyChord? FromJson(KeyChordJson? json)
    {
        if (json is null || string.IsNullOrWhiteSpace(json.Key))
        {
            return null;
        }

        if (!Enum.TryParse<KeyType>(json.Key, ignoreCase: true, out var key) || !Enum.IsDefined(key))
        {
            return null;
        }

        var modifiers = KeyModifiers.None;
        foreach (var name in json.Modifiers ?? Array.Empty<string>())
        {
            modifiers |= name.Trim().ToLowerInvariant() switch
            {
                "ctrl" or "control" => KeyModifiers.Control,
                "alt" or "option" => KeyModifiers.Alt,
                "shift" => KeyModifiers.Shift,
                "win" or "windows" => KeyModifiers.Windows,
                _ => KeyModifiers.None,
            };
        }

        return FromKey(key, modifiers);
    }

    private static bool IsDown(VirtualKey key) =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down)
            == CoreVirtualKeyStates.Down;

    private static IEnumerable<string> ModifierNames(KeyModifiers modifiers)
    {
        if ((modifiers & KeyModifiers.Control) != 0) yield return "Ctrl";
        if ((modifiers & KeyModifiers.Alt) != 0) yield return "Alt";
        if ((modifiers & KeyModifiers.Shift) != 0) yield return "Shift";
        if ((modifiers & KeyModifiers.Windows) != 0) yield return "Win";
    }
}

/// <summary>Serialized shape of a chord; names are used instead of numeric enum values.</summary>
internal sealed class KeyChordJson
{
    public string Key { get; set; } = string.Empty;

    public string[] Modifiers { get; set; } = Array.Empty<string>();
}
