// Smoke tests for the Windows port. Compile/run on Windows only.
//
// Wrapped in FINEQ_WINDOWS_SMOKE_TEST so the app project's default source glob
// (apps/windows/FineQ.csproj) compiles an empty file. The test project
// (FineQ.Windows.SmokeTests.csproj) defines the symbol and links the generated
// bindings into this assembly, because the bindings declare their types as internal.
//
// No QLab, audio device, MIDI port or WPF window is used.
#if FINEQ_WINDOWS_SMOKE_TEST
#nullable enable

using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using uniffi.fineq_ffi;

namespace FineQ.Windows.Smoke;

internal static class Program
{
    private const BindingFlags InstanceFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private const BindingFlags StaticFlags =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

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
            ("Cue list multi-select and drag wiring", CueListWiring),
            ("SystemColors XAML references are valid", SystemColorsReferencesAreValid),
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
                var cause = Unwrap(error);
                Console.WriteLine($"FAIL  {test.Name}");
                Console.WriteLine($"      {cause.Message}");
                if (_verbose)
                {
                    Console.WriteLine(cause);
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

        var actions = (ControlActionDto[])Enum.GetValues(typeof(ControlActionDto));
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

        foreach (var kind in (KindDto[])Enum.GetValues(typeof(KindDto)))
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
        var bindingsType = FindAppType(
            "FineQ.Windows.Services.KeyboardBindings",
            "KeyboardBindings");
        var chordType = FindAppType(
            "FineQ.Windows.Services.KeyChord",
            "KeyChord");

        var directory = CreateTempDirectory("keyboard");
        try
        {
            var storagePath = Path.Combine(directory, "keyboard-bindings.json");
            var bindings = CreateInstanceWithPath(bindingsType, storagePath);
            InvokeIfPresent(bindings, "ResetToDefaults");

            var entries = ReadKeyboardBindings(bindings);
            AssertEx.True(
                entries.Count >= 30,
                $"expected the 35 command defaults, found {entries.Count}");
            AssertEx.True(
                entries.Any(entry => entry.Command == "Go" && entry.Display == "Space"),
                "the default GO binding is not Space");
            AssertEx.True(
                entries.Any(entry => entry.Command == "Panic" && entry.Display == "Esc"),
                "the default Panic binding is not Esc");

            var duplicate = entries
                .GroupBy(entry => entry.Display, StringComparer.Ordinal)
                .FirstOrDefault(group => group.Count() > 1);
            AssertEx.True(
                duplicate is null,
                $"default bindings share the chord {duplicate?.Key}");

            var set = bindingsType.GetMethod("Set", InstanceFlags)
                ?? throw new SmokeFailure(
                    "KeyboardBindings.Set(KeyChord?, KeyboardCommand) is missing");

            var go = entries.First(entry => entry.Command == "Go");
            var other = entries.First(entry => entry.Command != "Go");

            AssertEx.False(
                InvokeSet(set, bindings, go.Chord, other.CommandObject),
                $"Set accepted {go.Display} for both GO and {other.Command}");
            var duplicateMessage = ReadString(bindings, "ConflictMessage");
            AssertEx.True(
                !string.IsNullOrWhiteSpace(duplicateMessage),
                "rejecting a duplicate chord must set ConflictMessage");
            AssertEx.True(
                duplicateMessage!.Contains("already used", StringComparison.OrdinalIgnoreCase),
                $"ConflictMessage does not explain the duplicate: {duplicateMessage}");

            var reservedChord = CreateChord(chordType, Key.N, ModifierKeys.Control);
            AssertEx.False(
                InvokeSet(set, bindings, reservedChord, go.CommandObject),
                "Set accepted Ctrl+N, which Windows reserves for New");
            var reservedMessage = ReadString(bindings, "ConflictMessage");
            AssertEx.True(
                reservedMessage?.Contains("reserved", StringComparison.OrdinalIgnoreCase) == true,
                $"ConflictMessage does not explain the reserved chord: {reservedMessage}");

            var freeChord = CreateChord(
                chordType,
                Key.F12,
                ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift);
            var freeDisplay = ReadString(freeChord, "Display") ?? string.Empty;
            AssertEx.Equal(
                "Ctrl+Alt+Shift+F12",
                freeDisplay,
                "KeyChord.Display formatting changed");

            AssertEx.True(
                InvokeSet(set, bindings, freeChord, other.CommandObject),
                $"Set rejected the free chord {freeDisplay}");
            AssertEx.True(
                string.IsNullOrEmpty(ReadString(bindings, "ConflictMessage")),
                "a successful Set did not clear ConflictMessage");

            var reloaded = CreateInstanceWithPath(bindingsType, storagePath);
            var restored = ReadKeyboardBindings(reloaded)
                .FirstOrDefault(entry => entry.Command == other.Command);
            AssertEx.NotNull(restored, $"{other.Command} disappeared after reload");
            AssertEx.Equal(
                freeDisplay,
                restored!.Display,
                "the accepted binding was not persisted to disk");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static void FileClassificationBehavior()
    {
        var serviceType = FindAppType(
            "FineQ.Windows.Services.FileImportService",
            "FileImportService");

        var directory = CreateTempDirectory("files");
        try
        {
            var audioPath = Path.Combine(directory, "tone.wav");
            File.WriteAllBytes(audioPath, Array.Empty<byte>());

            var showPath = Path.Combine(directory, "smoke.fineq");
            Directory.CreateDirectory(showPath);

            var textPath = Path.Combine(directory, "notes.txt");
            File.WriteAllText(textPath, "not audio");

            var isAudio = serviceType.GetMethod("IsAudioFile", StaticFlags)
                ?? throw new SmokeFailure("FileImportService.IsAudioFile(string) is missing");
            var isShow = serviceType.GetMethod("IsShowPackage", StaticFlags)
                ?? throw new SmokeFailure("FileImportService.IsShowPackage(string) is missing");

            AssertEx.True(
                (bool)isAudio.Invoke(null, new object[] { audioPath })!,
                "a .wav file was not classified as audio");
            AssertEx.True(
                (bool)isAudio.Invoke(null, new object[] { audioPath.ToUpperInvariant() })!,
                "audio extension classification must be case-insensitive");
            AssertEx.False(
                (bool)isAudio.Invoke(null, new object[] { textPath })!,
                "a .txt file was classified as audio");
            AssertEx.True(
                (bool)isShow.Invoke(null, new object[] { showPath })!,
                "a .fineq bundle was not classified as a show");
            AssertEx.False(
                (bool)isShow.Invoke(null, new object[] { textPath })!,
                "a .txt file was classified as a show");

            var classify = serviceType.GetMethod("Classify", StaticFlags)
                ?? throw new SmokeFailure(
                    "FileImportService.Classify(IEnumerable<string>) is missing");
            var result = classify.Invoke(
                null,
                new object[] { new[] { audioPath, showPath, textPath } });
            AssertEx.NotNull(result, "Classify returned null");

            AssertEx.Equal(1, CountCollection(result!, "Shows"), "wrong show count from Classify");
            AssertEx.Equal(1, CountCollection(result!, "Audio"), "wrong audio count from Classify");
            AssertEx.Equal(
                1,
                CountCollection(result!, "Unsupported"),
                "wrong unsupported count from Classify");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    // ------------------------------------------------------------------
    // Reflection helpers for the frontend helpers.
    // ------------------------------------------------------------------

    /// <summary>
    /// Static wiring check for the cue list. It never constructs the WPF view; it asserts the
    /// view model selection/move surface and the code-behind gesture handlers exist, and reads
    /// the XAML when the repository checkout is reachable from the test output directory.
    /// </summary>
    private static void CueListWiring()
    {
        var viewModelType = FindAppType(
            "FineQ.Windows.ViewModels.WorkspaceViewModel",
            "WorkspaceViewModel");
        var viewType = FindAppType(
            "FineQ.Windows.Views.CueListView",
            "CueListView");

        var selectedCues = viewModelType.GetProperty("SelectedCues", InstanceFlags)
            ?? throw new SmokeFailure("WorkspaceViewModel.SelectedCues is missing");
        var selectedCuesType = selectedCues.PropertyType;
        AssertEx.True(
            selectedCuesType.IsGenericType
            && selectedCuesType.GetGenericTypeDefinition() == typeof(ObservableCollection<>),
            "SelectedCues must be an ObservableCollection<CueRowViewModel>");
        AssertEx.Equal(
            "CueRowViewModel",
            selectedCuesType.GetGenericArguments()[0].Name,
            "SelectedCues holds the wrong row type");

        var selectedCue = viewModelType.GetProperty("SelectedCue", InstanceFlags)
            ?? throw new SmokeFailure("WorkspaceViewModel.SelectedCue is missing");
        AssertEx.Equal("CueRowViewModel", selectedCue.PropertyType.Name, "SelectedCue changed type");

        var setSelection = viewModelType.GetMethod("SetSelection", InstanceFlags)
            ?? throw new SmokeFailure(
                "WorkspaceViewModel.SetSelection(rows, primary) is missing");
        AssertEx.Equal(
            2,
            setSelection.GetParameters().Length,
            "SetSelection must take rows and a primary row");

        var moveCues = viewModelType.GetMethod("MoveCues", InstanceFlags)
            ?? throw new SmokeFailure(
                "WorkspaceViewModel.MoveCues(string[], string?, string?) is missing");
        var moveParameters = moveCues.GetParameters();
        AssertEx.Equal(3, moveParameters.Length, "MoveCues must take three arguments");
        AssertEx.Equal(typeof(string[]), moveParameters[0].ParameterType, "MoveCues cue ids must be string[]");
        AssertEx.Equal(typeof(string), moveParameters[1].ParameterType, "MoveCues parent must be a string");
        AssertEx.Equal(typeof(string), moveParameters[2].ParameterType, "MoveCues before must be a string");

        var canReorder = viewModelType.GetProperty("CanReorderCues", InstanceFlags)
            ?? throw new SmokeFailure("WorkspaceViewModel.CanReorderCues is missing");
        AssertEx.Equal(typeof(bool), canReorder.PropertyType, "CanReorderCues must be a bool");

        // Duration progress fill: the custom element must expose the live progress and paused
        // state it renders, and the cue-list XAML must use it in the Duration column.
        var durationBarType = FindAppType(
            "FineQ.Windows.Views.CueDurationBar",
            "CueDurationBar");
        AssertEx.NotNull(
            durationBarType.GetProperty("CueId", InstanceFlags),
            "CueDurationBar.CueId is missing");
        AssertEx.NotNull(
            durationBarType.GetProperty("Progress", InstanceFlags),
            "CueDurationBar.Progress is missing");
        AssertEx.NotNull(
            durationBarType.GetProperty("IsPaused", InstanceFlags),
            "CueDurationBar.IsPaused is missing");

        AssertMethod(viewType, "OnSelectionChanged");
        AssertMethod(viewType, "OnPreviewMouseLeftButtonDown");
        AssertMethod(viewType, "OnPreviewMouseMove");
        AssertMethod(viewType, "OnDrop");
        AssertMethod(viewType, "OnDurationTick");
        AssertMethod(viewType, "OnPreviewMouseRightButtonDown");

        var format = viewType.GetField("CueRowDataFormat", StaticFlags)
            ?? throw new SmokeFailure("CueListView.CueRowDataFormat is missing");
        AssertEx.Equal(
            "FineQ.CueRow",
            format.GetRawConstantValue() as string,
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
            text.Contains("PreviewMouseMove=\"OnPreviewMouseMove\"", StringComparison.Ordinal),
            "CueListView.xaml does not start cue-row drag");
        AssertEx.True(
            text.Contains("<views:CueDurationBar", StringComparison.Ordinal),
            "CueListView.xaml does not render the duration progress bar");
        AssertEx.True(
            text.Contains("DurationProgressFillBrush", StringComparison.Ordinal),
            "CueListView.xaml does not define the duration progress colour");
        AssertEx.False(
            text.Contains("<DataGridTextColumn Header=\"Duration\"", StringComparison.Ordinal),
            "the Duration column must use the progress template, not a text column");
    }

    /// <summary>
    /// Guards the "System colour bridge" in Brushes.xaml. A member used inside
    /// x:Key="{x:Static SystemColors.*}" is resolved when the resource dictionary
    /// loads, not by the markup compiler, so a name that does not exist builds
    /// cleanly and then aborts App.InitializeComponent before any window opens.
    /// This checks the XAML text without creating a WPF window; when the checkout
    /// is not reachable it is skipped, like the XAML assertions in CueListWiring.
    /// </summary>
    private static void SystemColorsReferencesAreValid()
    {
        var cueList = FindCueListXaml();
        if (cueList is null)
        {
            return;
        }

        var windowsDirectory = Directory.GetParent(cueList)?.Parent
            ?? throw new SmokeFailure("Could not locate apps/windows from CueListView.xaml");

        var valid = new HashSet<string>(
            typeof(SystemColors).GetProperties(StaticFlags).Select(property => property.Name),
            StringComparer.Ordinal);

        var invalid = new List<string>();
        foreach (var file in Directory.EnumerateFiles(
                     windowsDirectory.FullName, "*.xaml", SearchOption.AllDirectories)
                     .Where(path => path.Split(Path.DirectorySeparatorChar)
                         .All(part => part is not ("bin" or "obj"))))
        {
            var lineNumber = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;
                foreach (Match match in Regex.Matches(line, @"SystemColors\.([A-Za-z0-9_]+)"))
                {
                    var name = match.Groups[1].Value;
                    if (!valid.Contains(name))
                    {
                        invalid.Add($"{file}:{lineNumber}  SystemColors.{name}");
                    }
                }
            }
        }

        AssertEx.True(
            invalid.Count == 0,
            "XAML references SystemColors members that do not exist: " + string.Join(", ", invalid));
    }

    private static void AssertMethod(Type type, string methodName)
    {
        if (type.GetMethod(methodName, InstanceFlags) is null)
        {
            throw new SmokeFailure($"{type.FullName}.{methodName} is missing");
        }
    }

    /// <summary>
    /// Walks up from the test output directory (target/windows-smoke/...) to the checkout so
    /// the XAML assertions can run without a hard-coded repository path. Null when the file is
    /// not reachable, in which case only the reflection checks above apply.
    /// </summary>
    private static string? FindCueListXaml()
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

        for (var depth = 0; depth < 8 && directory != null; depth++)
        {
            var candidate = Path.Combine(
                directory.FullName,
                "apps",
                "windows",
                "Views",
                "CueListView.xaml");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private sealed record KeyboardEntry(string Command, object CommandObject, object Chord, string Display);

    private static Type FindAppType(string fullName, string simpleName)
    {
        var assemblies = LoadedAssemblies();

        foreach (var assembly in assemblies)
        {
            var exact = assembly.GetType(fullName, throwOnError: false, ignoreCase: false);
            if (exact != null)
            {
                return exact;
            }
        }

        foreach (var assembly in assemblies)
        {
            foreach (var type in SafeGetTypes(assembly))
            {
                if (string.Equals(type.Name, simpleName, StringComparison.Ordinal))
                {
                    return type;
                }
            }
        }

        throw new SmokeFailure(
            $"Could not find {fullName}. Build the app project (../FineQ.csproj) and run on Windows.");
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException error)
        {
            return error.Types.Where(type => type != null).Cast<Type>();
        }
        catch
        {
            return Array.Empty<Type>();
        }
    }

    private static List<Assembly> LoadedAssemblies()
    {
        var assemblies = new List<Assembly>();

        void Add(Assembly assembly)
        {
            if (!assemblies.Any(existing => existing.FullName == assembly.FullName))
            {
                assemblies.Add(assembly);
            }
        }

        var entry = Assembly.GetEntryAssembly();
        if (entry != null)
        {
            foreach (var name in entry.GetReferencedAssemblies())
            {
                try
                {
                    Add(Assembly.Load(name));
                }
                catch
                {
                    // Optional dependencies are probed by name below.
                }
            }
        }

        foreach (var name in new[] { "FineQ", "FineQ.Windows" })
        {
            try
            {
                Add(Assembly.Load(new AssemblyName(name)));
            }
            catch
            {
                // The app project may not be referenced during a partial checkout.
            }
        }

        var appPath = Path.Combine(AppContext.BaseDirectory, "FineQ.dll");
        if (File.Exists(appPath))
        {
            try
            {
                Add(Assembly.LoadFrom(appPath));
            }
            catch
            {
                // Already loaded under another path.
            }
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Add(assembly);
        }

        return assemblies;
    }

    private static object CreateInstanceWithPath(Type type, string path)
    {
        var constructor = type.GetConstructor(InstanceFlags, null, new[] { typeof(string) }, null)
            ?? throw new SmokeFailure(
                $"{type.FullName} needs a constructor accepting a storage path for the smoke test");
        return constructor.Invoke(new object?[] { path });
    }

    private static object CreateChord(Type chordType, Key key, ModifierKeys modifiers)
    {
        var constructor = chordType.GetConstructor(
            InstanceFlags,
            null,
            new[] { typeof(Key), typeof(ModifierKeys) },
            null) ?? throw new SmokeFailure(
                $"{chordType.FullName} needs a (Key, ModifierKeys) constructor");
        return constructor.Invoke(new object[] { key, modifiers });
    }

    private static List<KeyboardEntry> ReadKeyboardBindings(object bindings)
    {
        var property = bindings.GetType().GetProperty("Bindings", InstanceFlags)
            ?? throw new SmokeFailure(
                $"{bindings.GetType().FullName}.Bindings is missing");

        if (!(property.GetValue(bindings) is IEnumerable map))
        {
            throw new SmokeFailure(
                $"{bindings.GetType().FullName}.Bindings is not enumerable");
        }

        var entries = new List<KeyboardEntry>();
        foreach (var item in map)
        {
            if (item is null)
            {
                continue;
            }

            var itemType = item.GetType();
            var key = itemType.GetProperty("Key", InstanceFlags)?.GetValue(item);
            var value = itemType.GetProperty("Value", InstanceFlags)?.GetValue(item);
            if (key is null || value is null)
            {
                continue;
            }

            var display = ReadString(value, "Display")
                ?? value.ToString()
                ?? string.Empty;
            entries.Add(new KeyboardEntry(key.ToString() ?? string.Empty, key, value, display));
        }

        return entries;
    }

    private static bool InvokeSet(MethodInfo set, object instance, object chord, object command)
    {
        var parameters = set.GetParameters();
        if (parameters.Length != 2)
        {
            throw new SmokeFailure("KeyboardBindings.Set must take exactly two arguments");
        }

        object?[] arguments;
        if (parameters[0].ParameterType.IsInstanceOfType(chord))
        {
            arguments = new object?[] { chord, command };
        }
        else if (parameters[0].ParameterType.IsInstanceOfType(command))
        {
            arguments = new object?[] { command, chord };
        }
        else
        {
            throw new SmokeFailure(
                "KeyboardBindings.Set parameters are neither (KeyChord, KeyboardCommand) "
                + "nor (KeyboardCommand, KeyChord)");
        }

        return set.Invoke(instance, arguments) is true;
    }

    private static string? ReadString(object target, string memberName)
    {
        var type = target.GetType();
        var property = type.GetProperty(memberName, InstanceFlags);
        if (property?.GetValue(target) is string text)
        {
            return text;
        }

        var field = type.GetField(memberName, InstanceFlags);
        return field?.GetValue(target) as string;
    }

    private static void InvokeIfPresent(object instance, string methodName)
    {
        instance.GetType().GetMethod(methodName, InstanceFlags)?.Invoke(instance, null);
    }

    private static int CountCollection(object target, string memberName)
    {
        var member = target.GetType().GetProperty(memberName, InstanceFlags)
            ?? throw new SmokeFailure(
                $"{target.GetType().Name}.{memberName} is missing");
        var value = member.GetValue(target);
        return value switch
        {
            ICollection collection => collection.Count,
            IEnumerable sequence => sequence.Cast<object>().Count(),
            _ => throw new SmokeFailure(
                $"{target.GetType().Name}.{memberName} is not a collection"),
        };
    }

    // ------------------------------------------------------------------
    // Small utilities.
    // ------------------------------------------------------------------

    private static string CreateTempDirectory(string purpose)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"fineq-smoke-{purpose}-{Guid.NewGuid():N}");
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

    private static Exception Unwrap(Exception error)
    {
        while (error is TargetInvocationException { InnerException: not null } wrapped)
        {
            error = wrapped.InnerException;
        }

        return error;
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
