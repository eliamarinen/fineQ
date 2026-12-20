#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Services;

/// <summary>
/// One fineQ-defined shortcut that the operator may remap. Standard Windows File/Edit/Window
/// commands are deliberately absent: they keep their system shortcuts.
/// </summary>
internal enum KeyboardCommand
{
    Go,
    Panic,
    StopAll,
    PauseAll,
    ResumeAll,
    ResetAll,

    Preview,
    Audition,
    AuditionGo,
    Load,
    PauseSelected,
    FlagSelected,
    ContinueSelected,
    PanicSelected,
    StartCue,
    PauseCue,
    StopCue,
    EditNumber,
    EditName,
    EditNotes,
    EditTarget,
    EditPreWait,
    EditDuration,
    EditPostWait,
    DuplicateCue,
    MoveCueUp,
    MoveCueDown,

    SetStandby,
    RevealStandby,
    SelectCue,
    MovePlayhead,
    NextSequence,
    PreviousSequence,
    ExpandAllGroups,
    CollapseAllGroups,

    ShowWarnings,
    EnterShowMode,
    ExitShowMode,
    ShowInspector,

    AddTransportCue1,
    AddTransportCue2,
    AddTransportCue3,
    AddTransportCue4,
    AddTransportCue5,
}

internal static class KeyboardCommandInfo
{
    public const string TransportGroup = "Transport";
    public const string CueControlGroup = "Cue control";
    public const string StandbyGroup = "Standby and navigation";
    public const string ModesGroup = "Windows and modes";
    public const string AddTransportGroup = "Add transport cues";

    public static readonly string[] GroupOrder =
    {
        TransportGroup,
        CueControlGroup,
        StandbyGroup,
        ModesGroup,
        AddTransportGroup,
    };

    public static string Title(this KeyboardCommand command) => command switch
    {
        KeyboardCommand.Go => "GO",
        KeyboardCommand.Panic => "Panic",
        KeyboardCommand.StopAll => "Stop All",
        KeyboardCommand.PauseAll => "Pause All",
        KeyboardCommand.ResumeAll => "Resume All",
        KeyboardCommand.ResetAll => "Reset All",
        KeyboardCommand.Preview => "Preview Selected Cue",
        KeyboardCommand.Audition => "Audition Selected Cue",
        KeyboardCommand.AuditionGo => "Audition GO",
        KeyboardCommand.Load => "Load Last Selected Cue",
        KeyboardCommand.PauseSelected => "Pause/Resume Running Cue",
        KeyboardCommand.FlagSelected => "Flag Selected Cue",
        KeyboardCommand.ContinueSelected => "Cycle Continue Mode",
        KeyboardCommand.PanicSelected => "Panic Selected Cue",
        KeyboardCommand.StartCue => "Start Selected Cue",
        KeyboardCommand.PauseCue => "Pause/Resume Selected Cue",
        KeyboardCommand.StopCue => "Stop Selected Cue",
        KeyboardCommand.EditNumber => "Edit Cue Number",
        KeyboardCommand.EditName => "Edit Cue Name",
        KeyboardCommand.EditNotes => "Edit Cue Notes",
        KeyboardCommand.EditTarget => "Edit Cue Target",
        KeyboardCommand.EditPreWait => "Edit Cue Pre-Wait",
        KeyboardCommand.EditDuration => "Edit Cue Duration",
        KeyboardCommand.EditPostWait => "Edit Cue Post-Wait",
        KeyboardCommand.DuplicateCue => "Duplicate Cue",
        KeyboardCommand.MoveCueUp => "Move Cue Up",
        KeyboardCommand.MoveCueDown => "Move Cue Down",
        KeyboardCommand.SetStandby => "Set as Standby",
        KeyboardCommand.RevealStandby => "Reveal Standby",
        KeyboardCommand.SelectCue => "Select Cue…",
        KeyboardCommand.MovePlayhead => "Move Playhead to Cue…",
        KeyboardCommand.NextSequence => "Next Sequence",
        KeyboardCommand.PreviousSequence => "Previous Sequence",
        KeyboardCommand.ExpandAllGroups => "Expand All Groups",
        KeyboardCommand.CollapseAllGroups => "Collapse All Groups",
        KeyboardCommand.ShowWarnings => "Show Warnings…",
        KeyboardCommand.EnterShowMode => "Enter Show Mode",
        KeyboardCommand.ExitShowMode => "Exit Show Mode",
        KeyboardCommand.ShowInspector => "Show Inspector",
        KeyboardCommand.AddTransportCue1 => "Add Start Cue",
        KeyboardCommand.AddTransportCue2 => "Add Stop Cue",
        KeyboardCommand.AddTransportCue3 => "Add Pause Cue",
        KeyboardCommand.AddTransportCue4 => "Add Load Cue",
        KeyboardCommand.AddTransportCue5 => "Add Reset Cue",
        _ => command.ToString(),
    };

    public static string Group(this KeyboardCommand command) => command switch
    {
        KeyboardCommand.Go or KeyboardCommand.Panic or KeyboardCommand.StopAll
            or KeyboardCommand.PauseAll or KeyboardCommand.ResumeAll or KeyboardCommand.ResetAll
            => TransportGroup,
        KeyboardCommand.Preview or KeyboardCommand.Audition or KeyboardCommand.AuditionGo
            or KeyboardCommand.Load
            or KeyboardCommand.PauseSelected or KeyboardCommand.FlagSelected
            or KeyboardCommand.ContinueSelected or KeyboardCommand.PanicSelected
            or KeyboardCommand.StartCue or KeyboardCommand.PauseCue or KeyboardCommand.StopCue
            or KeyboardCommand.EditNumber or KeyboardCommand.EditName or KeyboardCommand.EditNotes
            or KeyboardCommand.EditTarget or KeyboardCommand.EditPreWait
            or KeyboardCommand.EditDuration or KeyboardCommand.EditPostWait
            or KeyboardCommand.DuplicateCue
            or KeyboardCommand.MoveCueUp or KeyboardCommand.MoveCueDown
            => CueControlGroup,
        KeyboardCommand.SetStandby or KeyboardCommand.RevealStandby
            or KeyboardCommand.SelectCue or KeyboardCommand.MovePlayhead
            or KeyboardCommand.NextSequence or KeyboardCommand.PreviousSequence
            or KeyboardCommand.ExpandAllGroups or KeyboardCommand.CollapseAllGroups
            => StandbyGroup,
        KeyboardCommand.ShowWarnings or KeyboardCommand.EnterShowMode
            or KeyboardCommand.ExitShowMode or KeyboardCommand.ShowInspector
            => ModesGroup,
        _ => AddTransportGroup,
    };

    /// <summary>Preset action for the five "Add Transport Cue 1–5" commands.</summary>
    public static ControlActionDto? TransportAction(this KeyboardCommand command) => command switch
    {
        KeyboardCommand.AddTransportCue1 => ControlActionDto.Start,
        KeyboardCommand.AddTransportCue2 => ControlActionDto.Stop,
        KeyboardCommand.AddTransportCue3 => ControlActionDto.Pause,
        KeyboardCommand.AddTransportCue4 => ControlActionDto.Load,
        KeyboardCommand.AddTransportCue5 => ControlActionDto.Reset,
        _ => null,
    };

    public static KeyboardCommand? ForTransportAction(ControlActionDto action) => action switch
    {
        ControlActionDto.Start => KeyboardCommand.AddTransportCue1,
        ControlActionDto.Stop => KeyboardCommand.AddTransportCue2,
        ControlActionDto.Pause => KeyboardCommand.AddTransportCue3,
        ControlActionDto.Load => KeyboardCommand.AddTransportCue4,
        ControlActionDto.Reset => KeyboardCommand.AddTransportCue5,
        _ => null,
    };
}

internal sealed record KeyboardCommandGroup(
    string Name,
    IReadOnlyList<KeyboardCommand> Commands);
