// Direct compile-time smoke tests for the WinUI port. Compile/run on Windows only.
//
// Wrapped in FINEQ_WINUI_SMOKE_TEST so the app project's compile glob and the explicit
// tests/**/*.cs exclusion leave this source out of FineQ.WinUI.csproj. Only
// FineQ.WinUI.SmokeTests.csproj defines the symbol. That project references FineQ.WinUI
// and receives internal access through InternalsVisibleTo, so renamed members fail at
// compile time instead of surfacing as reflection failures at runtime.
//
// No QLab, audio device, MIDI port or WinUI window is used.
#if FINEQ_WINUI_SMOKE_TEST
#nullable enable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FineQ.Windows.Controls;
using FineQ.Windows.Services;
using FineQ.Windows.ViewModels;
using FineQ.Windows.Views;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Smoke;

internal static class Program
{
    private static bool _verbose;

    private static int Main(string[] args)
    {
        _verbose = args.Any(argument =>
            string.Equals(argument, "--verbose", StringComparison.OrdinalIgnoreCase));

        var tests = new (string Name, Action Body)[]
        {
            ("Core.Live constructs with a stub OutputSink", LiveCoreConstructs),
            ("Snapshot/LiveState and transport calls work", SnapshotAndTransport),
            ("AddControlCue creates every preset action", AddControlCuePresets),
            ("AddCue creates every cue kind", AddCueKinds),
            ("Save/NewShow/Open round-trips a show", SaveOpenRoundTrip),
            ("KeyboardBindings defaults, conflicts and persistence", KeyboardBindingsBehavior),
            ("File classification helpers", FileClassificationBehavior),
            ("Cue list compile-time contract and XAML wiring", CueListWiring),
            ("WinUI XAML avoids WPF static resources", WinUiXamlAvoidsWpfStaticResources),
        };

        var failed = 0;
        foreach (var test in tests)
        {
            try
            {
                test.Body();
                Console.WriteLine($"PASS  {test.Name}");
            }
            catch (Exception error)
            {
                failed++;
                Console.WriteLine($"FAIL  {test.Name}");
                Console.WriteLine($"      {error.Message}");
                if (_verbose)
                {
                    Console.WriteLine(error);
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{tests.Length - failed}/{tests.Length} smoke tests passed.");
        if (failed > 0)
        {
            Console.WriteLine("RESULT: FAIL (nothing was played through an audio device)");
            return 1;
        }

        Console.WriteLine("RESULT: PASS (no QLab, audio hardware or MIDI hardware was used)");
        return 0;
    }

    private static void LiveCoreConstructs()
    {
        var sink = new RecordingOutputSink();
        using var core = Core.Live(sink);

        var snapshot = core.Snapshot();
        AssertEx.NotNull(snapshot, "Core.Snapshot() returned null");
        AssertEx.NotNull(snapshot.Cues, "Snapshot.Cues is null");

        var live = core.LiveState();
        AssertEx.NotNull(live, "Core.LiveState() returned null");
        AssertEx.NotNull(live.Running, "LiveState.Running is null");
        AssertEx.False(live.Panicking, "a freshly constructed core must not be panicking");
    }

    private static void SnapshotAndTransport()
    {
        using var core = Core.Live(new RecordingOutputSink());

        var waitId = core.AddCue(KindDto.Wait, null);
        AssertEx.NotBlank(waitId, "AddCue(Wait) returned an empty cue id");

        var snapshot = core.Snapshot();
        var waitCue = snapshot.Cues.FirstOrDefault(cue => cue.Id == waitId);
        AssertEx.NotNull(waitCue, "the new Wait cue is missing from Snapshot.Cues");
        AssertEx.Equal(KindDto.Wait, waitCue!.Kind, "the new cue is not a Wait cue");

        core.SetTitle("Smoke Show");
        AssertEx.Equal("Smoke Show", core.Snapshot().Title, "SetTitle did not reach the snapshot");

        core.SetPlayhead(waitId);
        AssertEx.Equal(waitId, core.Snapshot().Playhead, "SetPlayhead did not move the playhead");

        core.RearmGo();
        core.GoIfOnStandby(waitId);
        core.KeyGoIfOnStandby(waitId);
        core.TogglePause(waitId);
        core.StopCue(waitId);
        core.ResetCue(waitId);

        core.Panic();
        core.HardStop();
        core.StopAll();
        core.PauseAll();
        core.ResumeAll();
        core.ResetAll();

        AssertEx.NotNull(core.LiveState().Running, "LiveState.Running is null after transport calls");
    }

    private static void AddControlCuePresets()
    {
        using var core = Core.Live(new RecordingOutputSink());

        var actions = Enum.GetValues<ControlActionDto>();
        AssertEx.Equal(10, actions.Length, "the transport action enum changed");

        foreach (var action in actions)
        {
            var cueId = core.AddControlCue(action, null);
            AssertEx.NotBlank(cueId, $"AddControlCue({action}) returned an empty id");

            var cue = core.Snapshot().Cues.FirstOrDefault(item => item.Id == cueId);
            AssertEx.NotNull(cue, $"AddControlCue({action}) did not add a cue");
            AssertEx.Equal(KindDto.Control, cue!.Kind, $"{action} cue has the wrong kind");
            AssertEx.Equal(action, cue.ControlAction, $"{action} cue has the wrong preset action");
        }

        var snapshot = core.Snapshot();
        var first = snapshot.Cues.First(cue => cue.Kind == KindDto.Control);
        var insertedId = core.AddControlCue(ControlActionDto.Stop, first.Id);
        var cues = core.Snapshot().Cues;
        var firstIndex = Array.FindIndex(cues, cue => cue.Id == first.Id);
        var insertedIndex = Array.FindIndex(cues, cue => cue.Id == insertedId);
        AssertEx.True(
            firstIndex >= 0 && insertedIndex == firstIndex + 1,
            "AddControlCue(action, afterId) did not insert directly after the anchor cue");
    }

    private static void AddCueKinds()
    {
        using var core = Core.Live(new RecordingOutputSink());

        foreach (var kind in Enum.GetValues<KindDto>())
        {
            var cueId = core.AddCue(kind, null);
            AssertEx.NotBlank(cueId, $"AddCue({kind}) returned an empty id");

            var cue = core.Snapshot().Cues.FirstOrDefault(item => item.Id == cueId);
            AssertEx.NotNull(cue, $"AddCue({kind}) did not add a cue");
            AssertEx.Equal(kind, cue!.Kind, $"AddCue({kind}) produced a {cue.Kind} cue");
        }
    }

    private static void SaveOpenRoundTrip()
    {
        var directory = CreateTempDirectory("show");
        try
        {
            var showPath = Path.Combine(directory, "smoke.fineq");
            using var core = Core.Live(new RecordingOutputSink());

            core.SetTitle("Smoke Round Trip");
            var cueId = core.AddCue(KindDto.Memo, null);

            core.Save(showPath);
            core.NewShow();
            core.Open(showPath);

            var reopened = core.Snapshot();
            AssertEx.Equal("Smoke Round Trip", reopened.Title, "the saved title did not survive reopen");
            AssertEx.True(
                reopened.Cues.Any(cue => cue.Id == cueId),
                "the saved cue did not survive reopen");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static void KeyboardBindingsBehavior()
    {
        var directory = CreateTempDirectory("keyboard");
        try
        {
            var storagePath = Path.Combine(directory, "keyboard-bindings.json");
            var bindings = new KeyboardBindings(storagePath);
            bindings.ResetToDefaults();

            AssertEx.True(
                bindings.Bindings.Count >= 30,
                $"expected the operator defaults, found {bindings.Bindings.Count}");
            AssertEx.Equal(
                "Space",
                bindings.BindingFor(KeyboardCommand.Go)?.Display,
                "the default GO binding is not Space");
            AssertEx.Equal(
                "Esc",
                bindings.BindingFor(KeyboardCommand.Panic)?.Display,
                "the default Panic binding is not Esc");

            var duplicate = bindings.Bindings
                .GroupBy(pair => pair.Value.Display, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);
            AssertEx.True(
                duplicate is null,
                $"default bindings share the chord {duplicate?.Key}");

            var go = bindings.BindingFor(KeyboardCommand.Go)!;
            var otherCommand = bindings.Bindings.Keys.First(command => command != KeyboardCommand.Go);

            AssertEx.False(
                bindings.Set(go, otherCommand),
                $"Set accepted {go.Display} for both GO and {otherCommand}");
            var duplicateMessage = bindings.ConflictMessage;
            AssertEx.True(
                !string.IsNullOrWhiteSpace(duplicateMessage),
                "rejecting a duplicate chord must set ConflictMessage");
            AssertEx.True(
                duplicateMessage!.Contains("already used", StringComparison.OrdinalIgnoreCase),
                $"ConflictMessage does not explain the duplicate: {duplicateMessage}");

            var reservedChord = new KeyChord(KeyType.N, KeyModifiers.Control);
            AssertEx.False(
                bindings.Set(reservedChord, KeyboardCommand.Go),
                "Set accepted Ctrl+N, which Windows reserves for New");
            var reservedMessage = bindings.ConflictMessage;
            AssertEx.True(
                reservedMessage?.Contains("reserved", StringComparison.OrdinalIgnoreCase) == true,
                $"ConflictMessage does not explain the reserved chord: {reservedMessage}");

            var freeChord = new KeyChord(
                KeyType.F12,
                KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift);
            var freeDisplay = freeChord.Display;
            AssertEx.Equal(
                "Ctrl+Alt+Shift+F12",
                freeDisplay,
                "KeyChord.Display formatting changed");

            AssertEx.True(
                bindings.Set(freeChord, otherCommand),
                $"Set rejected the free chord {freeDisplay}");
            AssertEx.True(
                string.IsNullOrEmpty(bindings.ConflictMessage),
                "a successful Set did not clear ConflictMessage");

            AssertEx.True(
                KeyChord.FromKey(KeyType.LeftCtrl, KeyModifiers.Control) is null,
                "FromKey accepted a modifier-only key");

            var reloaded = new KeyboardBindings(storagePath);
            AssertEx.Equal(
                freeDisplay,
                reloaded.BindingFor(otherCommand)?.Display,
                "the accepted binding was not persisted to disk");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static void FileClassificationBehavior()
    {
        var directory = CreateTempDirectory("files");
        try
        {
            var audioPath = Path.Combine(directory, "tone.wav");
            File.WriteAllBytes(audioPath, Array.Empty<byte>());

            var showPath = Path.Combine(directory, "smoke.fineq");
            Directory.CreateDirectory(showPath);

            var textPath = Path.Combine(directory, "notes.txt");
            File.WriteAllText(textPath, "not audio");

            AssertEx.True(
                FileImportService.IsAudioFile(audioPath),
                "a .wav file was not classified as audio");
            AssertEx.True(
                FileImportService.IsAudioFile(audioPath.ToUpperInvariant()),
                "audio extension classification must be case-insensitive");
            AssertEx.False(
                FileImportService.IsAudioFile(textPath),
                "a .txt file was classified as audio");
            AssertEx.True(
                FileImportService.IsShowPackage(showPath),
                "a .fineq bundle was not classified as a show");
            AssertEx.False(
                FileImportService.IsShowPackage(textPath),
                "a .txt file was classified as a show");

            var result = FileImportService.Classify(new[] { audioPath, showPath, textPath });
            AssertEx.Equal(1, result.Shows.Count, "wrong show count from Classify");
            AssertEx.Equal(1, result.Audio.Count, "wrong audio count from Classify");
            AssertEx.Equal(1, result.Unsupported.Count, "wrong unsupported count from Classify");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    /// <summary>
    /// Compile-time contract for the cue list surface. The body is never executed; compiling
    /// it makes renames or type changes fail this test project's build against FineQ.WinUI.
    /// </summary>
    private static void CompileTimeContracts(
        WorkspaceViewModel viewModel,
        CueRowViewModel row,
        CueDurationBar durationBar)
    {
        ObservableCollection<CueRowViewModel> selectedCues = viewModel.SelectedCues;
        viewModel.SetSelection(new[] { row }, row);
        CueRowViewModel? selected = viewModel.SelectedCue;
        bool canReorder = viewModel.CanReorderCues;
        bool moved = viewModel.MoveCues(
            selectedCues.Select(item => item.Cue.Id).ToArray(),
            null,
            null);

        string cueId = durationBar.CueId;
        durationBar.CueId = cueId;
        double progress = durationBar.Progress;
        durationBar.Progress = progress;
        bool paused = durationBar.IsPaused;
        durationBar.IsPaused = paused;
        durationBar.SetProgress(progress, paused);
        string text = durationBar.Text;
        durationBar.Text = text;

        _ = selected;
        _ = canReorder && moved;
    }

    private static void CueListWiring()
    {
        AssertEx.Equal(
            "FineQ.CueRow",
            CueListView.CueRowDataFormat,
            "the cue-row drag format changed");

        var xaml = FindCueListXaml();
        if (xaml is null)
        {
            return;
        }

        var text = File.ReadAllText(xaml);
        AssertEx.True(
            text.Contains("SelectionMode=\"Extended\"", StringComparison.Ordinal),
            "CueListView.xaml does not enable extended multi-selection");
        AssertEx.True(
            text.Contains("SelectionChanged=\"OnSelectionChanged\"", StringComparison.Ordinal),
            "CueListView.xaml does not forward selection changes");
        AssertEx.True(
            text.Contains("Drop=\"OnDrop\"", StringComparison.Ordinal),
            "CueListView.xaml does not accept cue/file drops");
        AssertEx.True(
            text.Contains("DragItemsStarting=\"OnDragItemsStarting\"", StringComparison.Ordinal),
            "CueListView.xaml does not start cue-row drag");
        AssertEx.True(
            text.Contains("DragOver=\"OnDragOver\"", StringComparison.Ordinal),
            "CueListView.xaml does not track drag-over targets");
        AssertEx.True(
            text.Contains("ContextRequested=\"OnContextRequested\"", StringComparison.Ordinal),
            "CueListView.xaml does not forward row context menus");
        AssertEx.True(
            text.Contains("<controls:CueDurationBar", StringComparison.Ordinal),
            "CueListView.xaml does not render the duration progress bar");
        AssertEx.True(
            text.Contains("x:Name=\"EmptyStatePanel\"", StringComparison.Ordinal),
            "CueListView.xaml does not define the empty-state panel");
        AssertEx.False(
            text.Contains("<DataGrid", StringComparison.Ordinal),
            "CueListView.xaml regressed to the WPF DataGrid");
    }

    /// <summary>
    /// WinUI loads StaticResource/ThemeResource keys at runtime, not through a WPF
    /// SystemColors bridge. Guard that WPF-only static colour references were not copied into
    /// the WinUI tree; a missing member would otherwise only fail when a view loads.
    /// </summary>
    private static void WinUiXamlAvoidsWpfStaticResources()
    {
        var root = FindRepositoryRoot();
        if (root is null)
        {
            return;
        }

        var winUiDirectory = Path.Combine(root, "FineQ.WinUI");
        var invalid = new List<string>();
        var segments = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        foreach (var file in Directory.EnumerateFiles(
                     winUiDirectory, "*.xaml", SearchOption.AllDirectories)
                     .Where(path => path.Split(segments, StringSplitOptions.RemoveEmptyEntries)
                         .All(part => part is not ("bin" or "obj"))))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                if (Regex.IsMatch(line, @"SystemColors\.[A-Za-z0-9_]+")
                    || Regex.IsMatch(line, @"clr-namespace:System\.Windows"))
                {
                    invalid.Add($"{file}:{lineNumber}  {line.Trim()}");
                }
            }
        }

        AssertEx.True(
            invalid.Count == 0,
            "WinUI XAML references WPF-only resources: " + string.Join(", ", invalid));
    }

    private static string? FindCueListXaml()
    {
        var root = FindRepositoryRoot();
        return root is null
            ? null
            : Path.Combine(root, "FineQ.WinUI", "Views", "CueListView.xaml");
    }

    /// <summary>
    /// Walks up from the test output directory (target/windows-winui-smoke/...) to the
    /// checkout so XAML assertions can run without a hard-coded repository path. Null when
    /// the file is not reachable, in which case only the compile-time checks apply.
    /// </summary>
    private static string? FindRepositoryRoot()
    {
        DirectoryInfo? directory;
        try
        {
            directory = new DirectoryInfo(AppContext.BaseDirectory);
        }
        catch
        {
            return null;
        }

        for (var depth = 0; depth < 12 && directory != null; depth++)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "FineQ.WinUI",
                "Views",
                "CueListView.xaml");
            if (File.Exists(candidate))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }

    // ------------------------------------------------------------------
    // Small utilities.
    // ------------------------------------------------------------------

    private static string CreateTempDirectory(string purpose)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"fineq-winui-smoke-{purpose}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // A failed cleanup must not turn a passing smoke test red.
        }
    }
}

/// <summary>
/// Stub output sink: queues events instead of touching an audio device. It never calls
/// back into Core, which is the contract the real WindowsOutputSink must also follow.
/// </summary>
internal sealed class RecordingOutputSink : OutputSink
{
    private readonly ConcurrentQueue<OutputEvent> _events = new();

    public int Count => _events.Count;

    public void Enqueue(OutputEvent @event) => _events.Enqueue(@event);
}

internal sealed class SmokeFailure : Exception
{
    public SmokeFailure(string message)
        : base(message)
    {
    }
}

internal static class AssertEx
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new SmokeFailure(message);
        }
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void NotNull(object? value, string message)
    {
        if (value is null)
        {
            throw new SmokeFailure(message);
        }
    }

    public static void NotBlank(string? value, string message)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new SmokeFailure(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new SmokeFailure(
                $"{message} (expected: {Format(expected)}, actual: {Format(actual)})");
        }
    }

    private static string Format<T>(T value) =>
        value is null ? "<null>" : value.ToString() ?? "<null>";
}
#endif
