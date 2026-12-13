#nullable enable

using Windows.System;

namespace FineQ.Windows.Services;

/// <summary>
/// App-owned replacement for <c>System.Windows.Input.Key</c>.
///
/// Member names and numeric values match the WPF enum exactly, including the alias members
/// (<c>OemSemicolon</c>, <c>HangulMode</c>, <c>DbeRoman</c>, and so on). Saved binding files
/// store the <c>ToString()</c> name, so matching the WPF declaration order is what keeps
/// <c>keyboard-bindings.json</c> readable in both directions.
/// </summary>
internal enum KeyType
{
    None = 0,
    Cancel = 1,
    Back = 2,
    Tab = 3,
    LineFeed = 4,
    Clear = 5,
    Return = 6,
    Enter = Return,
    Pause = 7,
    Capital = 8,
    CapsLock = Capital,
    KanaMode = 9,
    HangulMode = KanaMode,
    JunjaMode = 10,
    FinalMode = 11,
    HanjaMode = 12,
    KanjiMode = HanjaMode,
    Escape = 13,
    ImeConvert = 14,
    ImeNonConvert = 15,
    ImeAccept = 16,
    ImeModeChange = 17,
    Space = 18,
    Prior = 19,
    PageUp = Prior,
    Next = 20,
    PageDown = Next,
    End = 21,
    Home = 22,
    Left = 23,
    Up = 24,
    Right = 25,
    Down = 26,
    Select = 27,
    Print = 28,
    Execute = 29,
    Snapshot = 30,
    PrintScreen = Snapshot,
    Insert = 31,
    Delete = 32,
    Help = 33,
    D0 = 34,
    D1 = 35,
    D2 = 36,
    D3 = 37,
    D4 = 38,
    D5 = 39,
    D6 = 40,
    D7 = 41,
    D8 = 42,
    D9 = 43,
    A = 44,
    B = 45,
    C = 46,
    D = 47,
    E = 48,
    F = 49,
    G = 50,
    H = 51,
    I = 52,
    J = 53,
    K = 54,
    L = 55,
    M = 56,
    N = 57,
    O = 58,
    P = 59,
    Q = 60,
    R = 61,
    S = 62,
    T = 63,
    U = 64,
    V = 65,
    W = 66,
    X = 67,
    Y = 68,
    Z = 69,
    LWin = 70,
    RWin = 71,
    Apps = 72,
    Sleep = 73,
    NumPad0 = 74,
    NumPad1 = 75,
    NumPad2 = 76,
    NumPad3 = 77,
    NumPad4 = 78,
    NumPad5 = 79,
    NumPad6 = 80,
    NumPad7 = 81,
    NumPad8 = 82,
    NumPad9 = 83,
    Multiply = 84,
    Add = 85,
    Separator = 86,
    Subtract = 87,
    Decimal = 88,
    Divide = 89,
    F1 = 90,
    F2 = 91,
    F3 = 92,
    F4 = 93,
    F5 = 94,
    F6 = 95,
    F7 = 96,
    F8 = 97,
    F9 = 98,
    F10 = 99,
    F11 = 100,
    F12 = 101,
    F13 = 102,
    F14 = 103,
    F15 = 104,
    F16 = 105,
    F17 = 106,
    F18 = 107,
    F19 = 108,
    F20 = 109,
    F21 = 110,
    F22 = 111,
    F23 = 112,
    F24 = 113,
    NumLock = 114,
    Scroll = 115,
    LeftShift = 116,
    RightShift = 117,
    LeftCtrl = 118,
    RightCtrl = 119,
    LeftAlt = 120,
    RightAlt = 121,
    BrowserBack = 122,
    BrowserForward = 123,
    BrowserRefresh = 124,
    BrowserStop = 125,
    BrowserSearch = 126,
    BrowserFavorites = 127,
    BrowserHome = 128,
    VolumeMute = 129,
    VolumeDown = 130,
    VolumeUp = 131,
    MediaNextTrack = 132,
    MediaPreviousTrack = 133,
    MediaStop = 134,
    MediaPlayPause = 135,
    LaunchMail = 136,
    SelectMedia = 137,
    LaunchApplication1 = 138,
    LaunchApplication2 = 139,
    Oem1 = 140,
    OemSemicolon = Oem1,
    OemPlus = 141,
    OemComma = 142,
    OemMinus = 143,
    OemPeriod = 144,
    Oem2 = 145,
    OemQuestion = Oem2,
    Oem3 = 146,
    OemTilde = Oem3,
    AbntC1 = 147,
    AbntC2 = 148,
    Oem4 = 149,
    OemOpenBrackets = Oem4,
    Oem5 = 150,
    OemPipe = Oem5,
    Oem6 = 151,
    OemCloseBrackets = Oem6,
    Oem7 = 152,
    OemQuotes = Oem7,
    Oem8 = 153,
    Oem102 = 154,
    OemBackslash = Oem102,
    ImeProcessed = 155,
    System = 156,
    OemAttn = 157,
    DbeAlphanumeric = OemAttn,
    OemFinish = 158,
    DbeKatakana = OemFinish,
    OemCopy = 159,
    DbeHiragana = OemCopy,
    OemAuto = 160,
    DbeSbcsChar = OemAuto,
    OemEnlw = 161,
    DbeDbcsChar = OemEnlw,
    OemBackTab = 162,
    DbeRoman = OemBackTab,
    Attn = 163,
    DbeNoRoman = Attn,
    CrSel = 164,
    DbeEnterWordRegisterMode = CrSel,
    ExSel = 165,
    DbeEnterImeConfigureMode = ExSel,
    EraseEof = 166,
    DbeFlushString = EraseEof,
    Play = 167,
    DbeCodeInput = Play,
    Zoom = 168,
    DbeNoCodeInput = Zoom,
    NoName = 169,
    DbeDetermineString = NoName,
    Pa1 = 170,
    DbeEnterDialogConversionMode = Pa1,
    OemClear = 171,
    DeadCharProcessed = 172,
}

/// <summary>
/// App-owned replacement for <c>System.Windows.Input.ModifierKeys</c>. Values match WPF; the
/// JSON names used by the saved store are Ctrl, Alt, Shift and Win.
/// </summary>
[Flags]
internal enum KeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8,
}

/// <summary>
/// Translates between <see cref="Windows.System.VirtualKey"/> (what WinUI reports in key
/// events) and <see cref="KeyType"/>.
///
/// Named virtual keys map exactly. The OEM punctuation keys are unnamed in the WinRT enum but
/// are still reported as their VK_* numbers, so they are mapped numerically. Keys with no
/// sensible Windows equivalent (<c>System</c>, the DBE aliases, ABNT and the IME masks) map to
/// <see cref="KeyType.None"/> or to their nearest VK value and never match a physical press.
/// </summary>
internal static class KeyTypeMap
{
    public static KeyType FromVirtualKey(VirtualKey key)
    {
        if (key >= VirtualKey.A && key <= VirtualKey.Z)
        {
            return (KeyType)((int)KeyType.A + ((int)key - (int)VirtualKey.A));
        }

        if (key >= VirtualKey.Number0 && key <= VirtualKey.Number9)
        {
            return (KeyType)((int)KeyType.D0 + ((int)key - (int)VirtualKey.Number0));
        }

        if (key >= VirtualKey.NumberPad0 && key <= VirtualKey.NumberPad9)
        {
            return (KeyType)((int)KeyType.NumPad0 + ((int)key - (int)VirtualKey.NumberPad0));
        }

        if (key >= VirtualKey.F1 && key <= VirtualKey.F24)
        {
            return (KeyType)((int)KeyType.F1 + ((int)key - (int)VirtualKey.F1));
        }

        switch (key)
        {
            case VirtualKey.None: return KeyType.None;
            case VirtualKey.Cancel: return KeyType.Cancel;
            case VirtualKey.Back: return KeyType.Back;
            case VirtualKey.Tab: return KeyType.Tab;
            case VirtualKey.Clear: return KeyType.Clear;
            case VirtualKey.Enter: return KeyType.Return;
            case VirtualKey.Pause: return KeyType.Pause;
            case VirtualKey.Capital: return KeyType.Capital;
            case VirtualKey.Kana: return KeyType.KanaMode;
            case VirtualKey.Junja: return KeyType.JunjaMode;
            case VirtualKey.Final: return KeyType.FinalMode;
            case VirtualKey.Hanja: return KeyType.HanjaMode;
            case VirtualKey.Escape: return KeyType.Escape;
            case VirtualKey.Convert: return KeyType.ImeConvert;
            case VirtualKey.NonConvert: return KeyType.ImeNonConvert;
            case VirtualKey.Accept: return KeyType.ImeAccept;
            case VirtualKey.ModeChange: return KeyType.ImeModeChange;
            case VirtualKey.Space: return KeyType.Space;
            case VirtualKey.PageUp: return KeyType.Prior;
            case VirtualKey.PageDown: return KeyType.Next;
            case VirtualKey.End: return KeyType.End;
            case VirtualKey.Home: return KeyType.Home;
            case VirtualKey.Left: return KeyType.Left;
            case VirtualKey.Up: return KeyType.Up;
            case VirtualKey.Right: return KeyType.Right;
            case VirtualKey.Down: return KeyType.Down;
            case VirtualKey.Select: return KeyType.Select;
            case VirtualKey.Print: return KeyType.Print;
            case VirtualKey.Execute: return KeyType.Execute;
            case VirtualKey.Snapshot: return KeyType.Snapshot;
            case VirtualKey.Insert: return KeyType.Insert;
            case VirtualKey.Delete: return KeyType.Delete;
            case VirtualKey.Help: return KeyType.Help;
            case VirtualKey.LeftWindows: return KeyType.LWin;
            case VirtualKey.RightWindows: return KeyType.RWin;
            case VirtualKey.Application: return KeyType.Apps;
            case VirtualKey.Sleep: return KeyType.Sleep;
            case VirtualKey.Multiply: return KeyType.Multiply;
            case VirtualKey.Add: return KeyType.Add;
            case VirtualKey.Separator: return KeyType.Separator;
            case VirtualKey.Subtract: return KeyType.Subtract;
            case VirtualKey.Decimal: return KeyType.Decimal;
            case VirtualKey.Divide: return KeyType.Divide;
            case VirtualKey.NumberKeyLock: return KeyType.NumLock;
            case VirtualKey.Scroll: return KeyType.Scroll;
            case VirtualKey.LeftShift: return KeyType.LeftShift;
            case VirtualKey.RightShift: return KeyType.RightShift;
            case VirtualKey.LeftControl: return KeyType.LeftCtrl;
            case VirtualKey.RightControl: return KeyType.RightCtrl;
            case VirtualKey.LeftMenu: return KeyType.LeftAlt;
            case VirtualKey.RightMenu: return KeyType.RightAlt;
            case VirtualKey.GoBack: return KeyType.BrowserBack;
            case VirtualKey.GoForward: return KeyType.BrowserForward;
            case VirtualKey.Refresh: return KeyType.BrowserRefresh;
            case VirtualKey.Stop: return KeyType.BrowserStop;
            case VirtualKey.Search: return KeyType.BrowserSearch;
            case VirtualKey.Favorites: return KeyType.BrowserFavorites;
            case VirtualKey.GoHome: return KeyType.BrowserHome;
            case VirtualKey.VolumeMute: return KeyType.VolumeMute;
            case VirtualKey.VolumeDown: return KeyType.VolumeDown;
            case VirtualKey.VolumeUp: return KeyType.VolumeUp;
            case VirtualKey.MediaNextTrack: return KeyType.MediaNextTrack;
            case VirtualKey.MediaPreviousTrack: return KeyType.MediaPreviousTrack;
            case VirtualKey.MediaStop: return KeyType.MediaStop;
            case VirtualKey.MediaPlayPause: return KeyType.MediaPlayPause;
            case VirtualKey.LaunchMail: return KeyType.LaunchMail;
            case VirtualKey.SelectMedia: return KeyType.SelectMedia;
            case VirtualKey.LaunchApplication1: return KeyType.LaunchApplication1;
            case VirtualKey.LaunchApplication2: return KeyType.LaunchApplication2;
        }

        // OEM punctuation is reported numerically even though the WinRT enum has no names.
        return (int)key switch
        {
            0xBA => KeyType.Oem1,          // VK_OEM_1 (semicolon)
            0xBB => KeyType.OemPlus,       // VK_OEM_PLUS
            0xBC => KeyType.OemComma,      // VK_OEM_COMMA
            0xBD => KeyType.OemMinus,      // VK_OEM_MINUS
            0xBE => KeyType.OemPeriod,     // VK_OEM_PERIOD
            0xBF => KeyType.Oem2,          // VK_OEM_2 (slash)
            0xC0 => KeyType.Oem3,          // VK_OEM_3 (tilde)
            0xC1 => KeyType.AbntC1,        // VK_ABNT_C1
            0xC2 => KeyType.AbntC2,        // VK_ABNT_C2
            0xDB => KeyType.Oem4,          // VK_OEM_4 (open bracket)
            0xDC => KeyType.Oem5,          // VK_OEM_5 (pipe)
            0xDD => KeyType.Oem6,          // VK_OEM_6 (close bracket)
            0xDE => KeyType.Oem7,          // VK_OEM_7 (quotes)
            0xDF => KeyType.Oem8,          // VK_OEM_8
            0xE2 => KeyType.Oem102,        // VK_OEM_102 (backslash)
            0xE5 => KeyType.ImeProcessed,  // VK_PROCESSKEY
            0xF0 => KeyType.OemAttn,       // VK_OEM_ATTN
            0xF1 => KeyType.OemFinish,     // VK_OEM_FINISH
            0xF2 => KeyType.OemCopy,       // VK_OEM_COPY
            0xF3 => KeyType.OemAuto,       // VK_OEM_AUTO
            0xF4 => KeyType.OemEnlw,       // VK_OEM_ENLW
            0xF5 => KeyType.OemBackTab,    // VK_OEM_BACKTAB
            0xF6 => KeyType.Attn,          // VK_ATTN
            0xF7 => KeyType.CrSel,         // VK_CRSEL
            0xF8 => KeyType.ExSel,         // VK_EXSEL
            0xF9 => KeyType.EraseEof,      // VK_EREOF
            0xFA => KeyType.Play,          // VK_PLAY
            0xFB => KeyType.Zoom,          // VK_ZOOM
            0xFC => KeyType.NoName,        // VK_NONAME
            0xFD => KeyType.Pa1,           // VK_PA1
            0xFE => KeyType.OemClear,      // VK_OEM_CLEAR
            _ => KeyType.None,
        };
    }

    /// <summary>
    /// The virtual key for a binding, or null when Windows has no equivalent. <c>System</c>
    /// and the DBE-only aliases are intentionally unmapped.
    /// </summary>
    public static VirtualKey? ToVirtualKey(KeyType key)
    {
        if (key >= KeyType.A && key <= KeyType.Z)
        {
            return (VirtualKey)((int)VirtualKey.A + ((int)key - (int)KeyType.A));
        }

        if (key >= KeyType.D0 && key <= KeyType.D9)
        {
            return (VirtualKey)((int)VirtualKey.Number0 + ((int)key - (int)KeyType.D0));
        }

        if (key >= KeyType.NumPad0 && key <= KeyType.NumPad9)
        {
            return (VirtualKey)((int)VirtualKey.NumberPad0 + ((int)key - (int)KeyType.NumPad0));
        }

        if (key >= KeyType.F1 && key <= KeyType.F24)
        {
            return (VirtualKey)((int)VirtualKey.F1 + ((int)key - (int)KeyType.F1));
        }

        return key switch
        {
            KeyType.None => VirtualKey.None,
            KeyType.Cancel => VirtualKey.Cancel,
            KeyType.Back => VirtualKey.Back,
            KeyType.Tab => VirtualKey.Tab,
            KeyType.Clear => VirtualKey.Clear,
            KeyType.Return => VirtualKey.Enter,
            KeyType.Pause => VirtualKey.Pause,
            KeyType.Capital => VirtualKey.Capital,
            KeyType.KanaMode => VirtualKey.Kana,
            KeyType.JunjaMode => VirtualKey.Junja,
            KeyType.FinalMode => VirtualKey.Final,
            KeyType.HanjaMode => VirtualKey.Hanja,
            KeyType.Escape => VirtualKey.Escape,
            KeyType.ImeConvert => VirtualKey.Convert,
            KeyType.ImeNonConvert => VirtualKey.NonConvert,
            KeyType.ImeAccept => VirtualKey.Accept,
            KeyType.ImeModeChange => VirtualKey.ModeChange,
            KeyType.Space => VirtualKey.Space,
            KeyType.Prior => VirtualKey.PageUp,
            KeyType.Next => VirtualKey.PageDown,
            KeyType.End => VirtualKey.End,
            KeyType.Home => VirtualKey.Home,
            KeyType.Left => VirtualKey.Left,
            KeyType.Up => VirtualKey.Up,
            KeyType.Right => VirtualKey.Right,
            KeyType.Down => VirtualKey.Down,
            KeyType.Select => VirtualKey.Select,
            KeyType.Print => VirtualKey.Print,
            KeyType.Execute => VirtualKey.Execute,
            KeyType.Snapshot => VirtualKey.Snapshot,
            KeyType.Insert => VirtualKey.Insert,
            KeyType.Delete => VirtualKey.Delete,
            KeyType.Help => VirtualKey.Help,
            KeyType.LWin => VirtualKey.LeftWindows,
            KeyType.RWin => VirtualKey.RightWindows,
            KeyType.Apps => VirtualKey.Application,
            KeyType.Sleep => VirtualKey.Sleep,
            KeyType.Multiply => VirtualKey.Multiply,
            KeyType.Add => VirtualKey.Add,
            KeyType.Separator => VirtualKey.Separator,
            KeyType.Subtract => VirtualKey.Subtract,
            KeyType.Decimal => VirtualKey.Decimal,
            KeyType.Divide => VirtualKey.Divide,
            KeyType.NumLock => VirtualKey.NumberKeyLock,
            KeyType.Scroll => VirtualKey.Scroll,
            KeyType.LeftShift => VirtualKey.LeftShift,
            KeyType.RightShift => VirtualKey.RightShift,
            KeyType.LeftCtrl => VirtualKey.LeftControl,
            KeyType.RightCtrl => VirtualKey.RightControl,
            KeyType.LeftAlt => VirtualKey.LeftMenu,
            KeyType.RightAlt => VirtualKey.RightMenu,
            KeyType.BrowserBack => VirtualKey.GoBack,
            KeyType.BrowserForward => VirtualKey.GoForward,
            KeyType.BrowserRefresh => VirtualKey.Refresh,
            KeyType.BrowserStop => VirtualKey.Stop,
            KeyType.BrowserSearch => VirtualKey.Search,
            KeyType.BrowserFavorites => VirtualKey.Favorites,
            KeyType.BrowserHome => VirtualKey.GoHome,
            KeyType.VolumeMute => VirtualKey.VolumeMute,
            KeyType.VolumeDown => VirtualKey.VolumeDown,
            KeyType.VolumeUp => VirtualKey.VolumeUp,
            KeyType.MediaNextTrack => VirtualKey.MediaNextTrack,
            KeyType.MediaPreviousTrack => VirtualKey.MediaPreviousTrack,
            KeyType.MediaStop => VirtualKey.MediaStop,
            KeyType.MediaPlayPause => VirtualKey.MediaPlayPause,
            KeyType.LaunchMail => VirtualKey.LaunchMail,
            KeyType.SelectMedia => VirtualKey.SelectMedia,
            KeyType.LaunchApplication1 => VirtualKey.LaunchApplication1,
            KeyType.LaunchApplication2 => VirtualKey.LaunchApplication2,
            KeyType.Oem1 => (VirtualKey)0xBA,
            KeyType.OemPlus => (VirtualKey)0xBB,
            KeyType.OemComma => (VirtualKey)0xBC,
            KeyType.OemMinus => (VirtualKey)0xBD,
            KeyType.OemPeriod => (VirtualKey)0xBE,
            KeyType.Oem2 => (VirtualKey)0xBF,
            KeyType.Oem3 => (VirtualKey)0xC0,
            KeyType.AbntC1 => (VirtualKey)0xC1,
            KeyType.AbntC2 => (VirtualKey)0xC2,
            KeyType.Oem4 => (VirtualKey)0xDB,
            KeyType.Oem5 => (VirtualKey)0xDC,
            KeyType.Oem6 => (VirtualKey)0xDD,
            KeyType.Oem7 => (VirtualKey)0xDE,
            KeyType.Oem8 => (VirtualKey)0xDF,
            KeyType.Oem102 => (VirtualKey)0xE2,
            KeyType.ImeProcessed => (VirtualKey)0xE5,
            KeyType.Attn => (VirtualKey)0xF6,
            KeyType.CrSel => (VirtualKey)0xF7,
            KeyType.ExSel => (VirtualKey)0xF8,
            KeyType.EraseEof => (VirtualKey)0xF9,
            KeyType.Play => (VirtualKey)0xFA,
            KeyType.Zoom => (VirtualKey)0xFB,
            KeyType.NoName => (VirtualKey)0xFC,
            KeyType.Pa1 => (VirtualKey)0xFD,
            KeyType.OemClear => (VirtualKey)0xFE,
            _ => null,
        };
    }

    public static KeyModifiers FromKeyModifiers(VirtualKeyModifiers modifiers)
    {
        var result = KeyModifiers.None;
        if ((modifiers & VirtualKeyModifiers.Control) != 0) result |= KeyModifiers.Control;
        if ((modifiers & VirtualKeyModifiers.Menu) != 0) result |= KeyModifiers.Alt;
        if ((modifiers & VirtualKeyModifiers.Shift) != 0) result |= KeyModifiers.Shift;
        if ((modifiers & VirtualKeyModifiers.Windows) != 0) result |= KeyModifiers.Windows;
        return result;
    }

    public static VirtualKeyModifiers ToVirtualKeyModifiers(KeyModifiers modifiers)
    {
        var result = VirtualKeyModifiers.None;
        if ((modifiers & KeyModifiers.Control) != 0) result |= VirtualKeyModifiers.Control;
        if ((modifiers & KeyModifiers.Alt) != 0) result |= VirtualKeyModifiers.Menu;
        if ((modifiers & KeyModifiers.Shift) != 0) result |= VirtualKeyModifiers.Shift;
        if ((modifiers & KeyModifiers.Windows) != 0) result |= VirtualKeyModifiers.Windows;
        return result;
    }
}
