#!/usr/bin/env bash
#
# Static verification for the Windows port.
#
# This script does not build anything: macOS has no .NET/WPF SDK, so compilation and
# runtime checks are deferred to Windows. Instead it proves that the pieces the
# shared contract (apps/windows/CONTRACT.md) promises are actually present:
#
#   1. generated UniFFI bindings exist and expose the types the app uses,
#   2. the WPF project and its entry files exist,
#   3. every contract ViewModel property, command and method is declared,
#   4. every contract View exists,
#   5. Platform.WindowsOutputSink implements the generated OutputSink,
#   6. no macOS-only API leaked into Windows sources,
#   7. the error and crash report windows, the structured app log and their wiring exist.
#
# "Documented interop" is a source line that contains the marker
#     macos-interop: <reason>
# The marker is deliberately explicit and local: a global allow-list would let a
# new macOS dependency slip in after the documentation was written.
#
# Usage:
#   bash apps/windows/tests/verify-port.sh [--help]
#
# Exit status: 0 when every check passes, 1 when any check fails.
set -u

ROOT=$(cd "$(dirname "$0")/../../.." && pwd)
APP="$ROOT/apps/windows"
BINDINGS="$APP/bindings/fineq_ffi.cs"

passes=0
failures=0
warnings=0

usage() {
    cat <<'EOF'
Usage: bash apps/windows/tests/verify-port.sh

Static checks for the fineQ Windows port. Does not require .NET or Windows.

Environment:
  VERIFY_PORT_VERBOSE=1  print every successful check (default prints failures and summary)
EOF
}

case "${1:-}" in
    -h|--help) usage; exit 0 ;;
    "") ;;
    *) echo "unknown argument: $1" >&2; usage >&2; exit 2 ;;
esac

verbose=0
[ "${VERIFY_PORT_VERBOSE:-0}" = "1" ] && verbose=1

section_passes=0
section_failures=0
have_section=0

close_section() {
    [ "$have_section" -eq 1 ] || return 0
    local delta_pass=$((passes - section_passes))
    local delta_fail=$((failures - section_failures))
    printf '  %d passed, %d failed\n' "$delta_pass" "$delta_fail"
}

section() {
    close_section
    section_passes=$passes
    section_failures=$failures
    have_section=1
    printf '\n== %s ==\n' "$1"
}

pass() {
    passes=$((passes + 1))
    [ "$verbose" -eq 1 ] && printf 'PASS  %s\n' "$1"
    return 0
}

fail() {
    failures=$((failures + 1))
    printf 'FAIL  %s\n' "$1"
}

warn() {
    warnings=$((warnings + 1))
    printf 'WARN  %s\n' "$1"
}

rel() {
    printf '%s' "${1#"$ROOT/"}"
}

# All C#/XAML owned by the Windows app, excluding generated bindings, build output,
# and the test harness (tests may legitimately mention platform names in assertions).
app_sources() {
    find "$APP" -type f \( -name '*.cs' -o -name '*.xaml' \) \
        -not -path '*/bindings/*' \
        -not -path '*/obj/*' \
        -not -path '*/bin/*' \
        -not -path '*/tests/*' \
        -print 2>/dev/null | sort
}

app_cs_sources() {
    find "$APP" -type f -name '*.cs' \
        -not -path '*/bindings/*' \
        -not -path '*/obj/*' \
        -not -path '*/bin/*' \
        -not -path '*/tests/*' \
        -print 2>/dev/null | sort
}

file_named() {
    # file_named <basename-without-extension> [extension]
    local base="$1" ext="${2:-}"
    if [ -n "$ext" ]; then
        find "$APP" -type f -iname "$base.$ext" \
            -not -path '*/bindings/*' -not -path '*/obj/*' -not -path '*/bin/*' \
            -not -path '*/tests/*' -print -quit 2>/dev/null
    else
        find "$APP" -type f \( -iname "$base.cs" -o -iname "$base.xaml" \) \
            -not -path '*/bindings/*' -not -path '*/obj/*' -not -path '*/bin/*' \
            -not -path '*/tests/*' -print -quit 2>/dev/null
    fi
}

# Declaration search. Properties and commands are declared with "{", "=>", ";"
# or "=" after the name; methods with "(". The name must not be part of a longer
# identifier. Partial classes are supported by scanning every ViewModel source in
# the requested scope (Workspace or CueRow), never the union of both: otherwise a
# CueRow property could accidentally satisfy a Workspace contract member.
vm_files() {
    find "$APP" -type f -name '*WorkspaceViewModel*.cs' \
        -not -path '*/bindings/*' -not -path '*/obj/*' -not -path '*/bin/*' \
        -not -path '*/tests/*' -print 2>/dev/null | sort
}

cue_row_files() {
    find "$APP" -type f -name '*CueRowViewModel*.cs' \
        -not -path '*/bindings/*' -not -path '*/obj/*' -not -path '*/bin/*' \
        -not -path '*/tests/*' -print 2>/dev/null | sort
}

has_declaration() {
    # has_declaration <name> <p|m> [workspace|cuerow|all]
    #
    # Properties/commands may put "{" or "=>" on the following line, so a line-based
    # grep is not enough: fall back to an awk lookahead for the name-at-end-of-line form.
    local name="$1" kind="$2" scope="${3:-workspace}" pattern file
    if [ "$kind" = "m" ]; then
        pattern="(^|[^A-Za-z0-9_])${name}[[:space:]]*\\("
    else
        pattern="(^|[^A-Za-z0-9_])${name}[[:space:]]*(\\{|=>|;|=)"
    fi
    while IFS= read -r file; do
        [ -n "$file" ] || continue
        if grep -Eq "$pattern" "$file"; then
            return 0
        fi
        if [ "$kind" = "p" ] && awk \
            -v name_re="(^|[^A-Za-z0-9_])${name}[[:space:]]*$" \
            -v open_re="^[[:space:]]*(\\{|=>)" '
            $0 ~ name_re { pending = 1; next }
            pending && $0 ~ open_re { found = 1; exit }
            pending && $0 !~ /^[[:space:]]*$/ { pending = 0 }
            END { exit found ? 0 : 1 }
        ' "$file"; then
            return 0
        fi
    done < <(if [ "$scope" = "cuerow" ]; then cue_row_files; elif [ "$scope" = "all" ]; then app_cs_sources; else vm_files; fi)
    return 1
}

# ---------------------------------------------------------------------------
section "Generated bindings"
if [ ! -f "$BINDINGS" ]; then
    fail "$(rel "$BINDINGS") is missing (run apps/windows/scripts/generate-bindings.sh on a Mac)"
else
    if [ ! -s "$BINDINGS" ]; then
        fail "$(rel "$BINDINGS") exists but is empty"
    else
        pass "$(rel "$BINDINGS") exists"
        for symbol in \
            "class Core" \
            "interface OutputSink" \
            "record CueDto" \
            "record Snapshot" \
            "record LiveState" \
            "record RunningDto" \
            "record OutputEvent" \
            "enum KindDto" \
            "enum ControlActionDto" \
            "enum ContinueDto" \
            "enum ColorDto" \
            "enum CurveDto" \
            "enum GroupModeDto" \
            "enum MidiCommand" \
            "enum PhaseDto"; do
            if grep -Fq "$symbol" "$BINDINGS"; then
                pass "bindings expose $symbol"
            else
                fail "bindings are missing '$symbol'"
            fi
        done
        if grep -Fq "public static Core Live(OutputSink" "$BINDINGS"; then
            pass "bindings expose Core.Live(OutputSink)"
        else
            fail "bindings are missing Core.Live(OutputSink)"
        fi
    fi
fi

# ---------------------------------------------------------------------------
section "Project and entry files"
project_count=$(find "$APP" -type f -name '*.csproj' \
    -not -path '*/tests/*' -not -path '*/obj/*' -print 2>/dev/null | wc -l | tr -d ' ')
if [ "$project_count" -eq 0 ]; then
    fail "no .csproj under $(rel "$APP")"
else
    pass "found $project_count project file(s)"
    while IFS= read -r project; do
        [ -n "$project" ] || continue
        if grep -Eiq '<TargetFramework>[^<]*net[0-9.]+-windows' "$project"; then
            pass "$(rel "$project") targets Windows"
        else
            warn "$(rel "$project") does not declare a -windows TargetFramework"
        fi
        if grep -Eiq '<UseWPF>[[:space:]]*true' "$project" || grep -Fq 'Microsoft.NET.Sdk.WindowsDesktop' "$project"; then
            pass "$(rel "$project") enables WPF"
        else
            fail "$(rel "$project") does not enable WPF (UseWPF or WindowsDesktop SDK)"
        fi
        if grep -Eiq 'apps/macos|\.swift|xcrun|Xcode' "$project"; then
            fail "$(rel "$project") references macOS sources or tooling"
        fi
    done < <(find "$APP" -type f -name '*.csproj' -not -path '*/tests/*' -not -path '*/obj/*' -print 2>/dev/null)
fi

for entry in App.xaml App.xaml.cs; do
    if [ -n "$(file_named "App" "${entry#App.}")" ]; then
        pass "entry file $entry exists"
    else
        fail "entry file $entry is missing"
    fi
done

# ---------------------------------------------------------------------------
section "Contract ViewModel members"
if [ -z "$(vm_files)" ]; then
    fail "no ViewModel source found (expected apps/windows/ViewModels/WorkspaceViewModel.cs)"
else
    for property in \
        Core Snapshot Live Cues SelectedCue EditingCue ShowMode ShowsWelcome OutputError \
        Title IsDirty IsPanicking RunningCount AuditionDevice; do
        if has_declaration "$property" p workspace; then
            pass "property $property is declared"
        else
            fail "contract property $property is not declared in the ViewModel sources"
        fi
    done

    for property in \
        Number Name Target PreWaitText DurationText PostWaitText ContinueGlyph \
        ColorBrush StatusGlyph IsStandby IsRunning IsPaused IsBroken; do
        if has_declaration "$property" p cuerow; then
            pass "CueRow property $property is declared"
        else
            fail "contract CueRow property $property is not declared in CueRowViewModel"
        fi
    done

    for command in \
        GoCommand PanicCommand StopAllCommand PauseAllCommand ResumeAllCommand ResetAllCommand \
        PreviewCommand AuditionCommand StartSelectedCommand PauseSelectedCommand \
        StopSelectedCommand SetStandbyCommand EditSelectedCommand DeleteSelectedCommand \
        MoveCueUpCommand MoveCueDownCommand AddCueCommand AddTransportCueCommand \
        SaveCommand OpenCommand NewCommand ShowSettingsCommand ShowWarningsCommand \
        ToggleShowModeCommand; do
        if has_declaration "$command" p; then
            pass "command $command is declared"
        else
            fail "contract command $command is not declared in the ViewModel sources"
        fi
    done

    for method in \
        Refresh StartPolling StopPolling OpenShow ImportFiles SetAuditionDevice; do
        if has_declaration "$method" m; then
            pass "method $method is declared"
        else
            fail "contract method $method is not declared in the ViewModel sources"
        fi
    done
fi

# ---------------------------------------------------------------------------
section "Contract views"
views_ok=1
for view in MainWindow TransportBar WelcomeView CueListView InspectorView SettingsView KeyboardSettingsView; do
    found=$(file_named "$view")
    if [ -n "$found" ]; then
        pass "view $view exists ($(rel "$found"))"
        case "$found" in
            *.xaml) ;;
            *) warn "view $view is code-only; the contract describes WPF views and XAML is expected" ;;
        esac
    else
        views_ok=0
        fail "view $view is missing (expected $view.xaml or $view.cs)"
    fi
done

# ---------------------------------------------------------------------------
section "Platform OutputSink"
sink_file=$(grep -Rl --include='*.cs' -E 'class[[:space:]]+WindowsOutputSink' "$APP" \
    --exclude-dir=bindings --exclude-dir=obj --exclude-dir=bin --exclude-dir=tests 2>/dev/null | head -1)
if [ -z "$sink_file" ]; then
    fail "Platform.WindowsOutputSink is missing (expected apps/windows/Platform/WindowsOutputSink.cs)"
else
    pass "WindowsOutputSink is defined ($(rel "$sink_file"))"
    if grep -Eq 'class[[:space:]]+WindowsOutputSink[^\{]*OutputSink' "$sink_file"; then
        pass "WindowsOutputSink implements OutputSink"
    else
        fail "WindowsOutputSink does not implement uniffi.fineq_ffi.OutputSink"
    fi
    if grep -Eq 'void[[:space:]]+Enqueue[[:space:]]*\([[:space:]]*OutputEvent' "$sink_file"; then
        pass "WindowsOutputSink.Enqueue(OutputEvent) is implemented"
    else
        fail "WindowsOutputSink.Enqueue(OutputEvent) is missing"
    fi
    # The contract forbids calling back into Core from inside Enqueue; a textual
    # check cannot prove that, but it can catch the obvious mistake.
    if awk '/void[[:space:]]+Enqueue[[:space:]]*\(/,/^[[:space:]]*}/' "$sink_file" | grep -Eq '\bCore\b|\.Snapshot\(|\.LiveState\(' ; then
        fail "WindowsOutputSink.Enqueue appears to call into Core synchronously"
    else
        pass "Enqueue does not visibly call into Core"
    fi
fi

for output in AudioOutput MidiOutput OscOutput; do
    if grep -Rlq --include='*.cs' -E "class[[:space:]]+$output" "$APP" \
        --exclude-dir=bindings --exclude-dir=obj --exclude-dir=bin --exclude-dir=tests 2>/dev/null; then
        pass "Platform type $output exists"
    else
        fail "Platform type $output is missing"
    fi
done

# ---------------------------------------------------------------------------
section "Required integration wiring"
app_code=$(find "$APP" -type f -name 'App.xaml.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)
core_service=$(find "$APP" -type f -name 'FineQCoreService.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)
main_window_code=$(find "$APP" -type f -name 'MainWindow*.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)

# WindowsOutputSink must learn the Core; otherwise AudioFinished, meters and
# device reports never reach the engine and running cues never clear.
if [ -z "$app_code" ] && [ -z "$core_service" ]; then
    fail "neither App.xaml.cs nor FineQCoreService.cs was found for the AttachCore check"
else
    attach_call=""
    for candidate in "$app_code" "$core_service"; do
        [ -n "$candidate" ] || continue
        if grep -Fq 'AttachCore(' "$candidate"; then
            attach_call="$candidate"
            break
        fi
    done
    if [ -n "$attach_call" ]; then
        pass "sink.AttachCore(core) is called from $(rel "$attach_call")"
    else
        fail "App.xaml.cs/FineQCoreService.cs never calls AttachCore(core); audio cues will not clear"
    fi
fi

if grep -Rlq --include='*.cs' -E 'void[[:space:]]+AttachCore[[:space:]]*\(' "$APP" \
    --exclude-dir=bindings --exclude-dir=obj --exclude-dir=bin --exclude-dir=tests 2>/dev/null; then
    pass "WindowsOutputSink.AttachCore is defined"
else
    fail "WindowsOutputSink.AttachCore is not defined"
fi

# The sink owns output workers that call back into Core when audio finishes.
# Dispose the sink first, then Core, or AudioFinished can hit a freed Core.
dispose_order_ok() {
    local file="$1" sink_line core_line
    [ -n "$file" ] && [ -f "$file" ] || return 1
    sink_line=$(grep -nE '[A-Za-z0-9_]*[Ss]ink[[:space:]]*\??\.Dispose\(' "$file" \
        | grep -v '^[0-9]*:[[:space:]]*//' | head -1 | cut -d: -f1)
    core_line=$(grep -nE '[A-Za-z0-9_]*[Cc]ore[[:space:]]*\??\.Dispose\(' "$file" \
        | grep -v '^[0-9]*:[[:space:]]*//' | head -1 | cut -d: -f1)
    [ -n "$sink_line" ] && [ -n "$core_line" ] && [ "$sink_line" -lt "$core_line" ]
}

if dispose_order_ok "$app_code" || dispose_order_ok "$core_service"; then
    pass "the output sink is disposed before Core"
else
    fail "output sink disposal is missing or happens after Core disposal"
fi

# The OSC loopback guard must be seeded (startup) and updated when the operator
# changes OSC settings. A definition alone means cues can feed back into input.
osc_definition=$(grep -Rl --include='*.cs' -E 'void[[:space:]]+ConfigureOscListener[[:space:]]*\(' "$APP" \
    --exclude-dir=bindings --exclude-dir=obj --exclude-dir=bin --exclude-dir=tests 2>/dev/null | head -1)
if [ -n "$osc_definition" ]; then
    pass "ConfigureOscListener is defined ($(rel "$osc_definition"))"
    osc_callers=$(grep -Rl --include='*.cs' -F 'ConfigureOscListener(' "$APP" \
        --exclude-dir=bindings --exclude-dir=obj --exclude-dir=bin --exclude-dir=tests 2>/dev/null \
        | grep -v -F "$osc_definition" || true)
    if [ -n "$osc_callers" ]; then
        pass "ConfigureOscListener is called from app code"
    else
        fail "ConfigureOscListener is defined but never called; OSC loopback guard is unset"
    fi
else
    fail "WindowsOutputSink.ConfigureOscListener is not defined"
fi

if has_declaration "MidiInputEnabled" p all; then
    pass "MidiInputEnabled is declared"
else
    fail "MidiInputEnabled is not declared in any Windows source"
fi

for requested_event in ShowSettingsRequested ShowWarningsRequested; do
    if has_declaration "$requested_event" p workspace; then
        pass "WorkspaceViewModel declares $requested_event"
    else
        fail "WorkspaceViewModel does not declare $requested_event"
    fi
done

if [ -z "$main_window_code" ]; then
    fail "MainWindow code-behind was not found; cannot verify event subscriptions"
else
    for requested_event in ShowSettingsRequested ShowWarningsRequested; do
        if grep -Eq "${requested_event}[[:space:]]*\+=" "$main_window_code"; then
            pass "MainWindow subscribes to $requested_event"
        else
            fail "MainWindow does not subscribe to $requested_event; the command raises an event with no handler"
        fi
    done
fi

# ---------------------------------------------------------------------------
section "Packaging and auto-update"

release_project="$APP/FineQ.csproj"
if [ ! -f "$release_project" ]; then
    fail "apps/windows/FineQ.csproj is missing"
else
    if grep -Eq '<Version>[0-9]+\.[0-9]+\.[0-9]+</Version>' "$release_project"; then
        pass "csproj declares a three-part <Version>"
    else
        fail "csproj has no semver <Version>; vpk needs one and rejects four-part versions"
    fi

    if grep -Eq '<PackageReference[^>]*Include="Velopack"[^>]*Version="1\.2\.161"' "$release_project"; then
        pass "Velopack 1.2.161 is referenced"
    else
        fail "Velopack PackageReference 1.2.161 is missing; updates cannot bootstrap"
    fi

    if grep -Fq '<StartupObject>FineQ.Windows.App</StartupObject>' "$release_project"; then
        pass "StartupObject selects the custom App.Main"
    else
        fail "StartupObject is not FineQ.Windows.App; WPF's generated Main skips Velopack"
    fi

    # The custom Main only wins if the SDK stops generating one from App.xaml.
    if grep -Eq '<ApplicationDefinition[[:space:]]+Remove="App.xaml"' "$release_project" &&
        grep -Eq '<Page[[:space:]]+Include="App.xaml"' "$release_project"; then
        pass "App.xaml is compiled as Page (no generated Main)"
    else
        fail "App.xaml must be removed from ApplicationDefinition and included as Page"
    fi

    if grep -Eq '<None[^>]*Include="\$\(FineqNativeLibrary\)"[^>]*CopyToPublishDirectory="PreserveNewest"' "$release_project"; then
        pass "fineq_ffi.dll is copied into the publish output"
    else
        fail "csproj does not copy fineq_ffi.dll to the publish output"
    fi

    if grep -Eiq '<PublishSingleFile>[[:space:]]*true' "$release_project"; then
        fail "PublishSingleFile is enabled; Velopack and the native FFI DLL need loose files"
    else
        pass "PublishSingleFile is not enabled"
    fi
fi

if [ -z "$app_code" ]; then
    fail "App.xaml.cs is missing; cannot verify the Velopack bootstrap"
else
    main_line=$(grep -nE 'static[[:space:]]+void[[:space:]]+Main[[:space:]]*\(' "$app_code" | head -1 | cut -d: -f1)
    boot_line=$(grep -nF 'VelopackApp.Build().Run()' "$app_code" | head -1 | cut -d: -f1)
    app_line=$(grep -nE 'new[[:space:]]+App\(\)' "$app_code" | head -1 | cut -d: -f1)
    if [ -n "$main_line" ] && [ -n "$boot_line" ] && [ -n "$app_line" ] &&
        [ "$main_line" -lt "$boot_line" ] && [ "$boot_line" -lt "$app_line" ]; then
        pass "custom Main runs VelopackApp.Build().Run() before WPF"
    else
        fail "custom Main is missing or does not call VelopackApp.Build().Run() before new App()"
    fi

    if grep -Fq 'CheckForUpdatesAsync()' "$app_code" &&
        grep -Fq 'GithubSource(' "$app_code" &&
        grep -Fq 'https://github.com/eliamarinen/fineQ' "$app_code"; then
        pass "App checks GitHub releases for updates"
    else
        fail "App does not check the fineQ GitHub release feed"
    fi

    if grep -Fq 'IsInstalled' "$app_code" && grep -Fq 'catch (Exception error)' "$app_code"; then
        pass "update checks are guarded outside a Velopack install and by catch"
    else
        fail "update check is not guarded with IsInstalled/catch; startup could break"
    fi

    if grep -Fq 'MessageBoxButton.YesNo' "$app_code"; then
        pass "operator is prompted before an update is downloaded"
    else
        fail "no update prompt; updates must not apply silently"
    fi

    if grep -Fq 'RunningCount' "$app_code" &&
        grep -Fq 'ApplyUpdatesAndRestart' "$app_code" &&
        grep -Fq 'WaitExitThenApplyUpdates' "$app_code"; then
        pass "running cues defer the update to exit (WaitExitThenApplyUpdates)"
    else
        fail "no running-cue guard or exit-time apply; update can restart live audio"
    fi
fi

release_workflow="$ROOT/.github/workflows/windows-release.yml"
if [ ! -f "$release_workflow" ]; then
    fail ".github/workflows/windows-release.yml is missing"
else
    pass "release workflow exists"
    for expected in \
        "tags:" \
        "windows-latest" \
        "contents: write" \
        "x86_64-pc-windows-msvc" \
        "v0.12.1+v0.32.2" \
        "cargo build --locked --release -p fineq-ffi" \
        "FineQ.WinUI/FineQ.WinUI.csproj" \
        'dotnet publish "$APP_PROJECT"' \
        "--self-contained true" \
        "-p:Version=" \
        "vpk pack" \
        "vpk download github" \
        "vpk upload github" \
        '--channel "$CHANNEL"' \
        '--tag "$RELEASE_TAG"' \
        "--merge" \
        "--publish" \
        "VPK_TOKEN" \
        "continue-on-error: true" \
        'dotnet tool install --global vpk --version "$VPK_VERSION"'; do
        if grep -Fq -- "$expected" "$release_workflow"; then
            pass "workflow contains '$expected'"
        else
            fail "workflow is missing '$expected'"
        fi
    done
fi

build_script="$APP/scripts/build-windows.ps1"
if [ ! -f "$build_script" ]; then
    fail "apps/windows/scripts/build-windows.ps1 is missing"
else
    for expected in \
        "[switch]\$Publish" \
        "[string]\$Version" \
        "dotnet publish" \
        "--self-contained true" \
        "vpk pack" \
        "--packId 'FineQ'" \
        "--mainExe 'FineQ.exe'" \
        "--channel 'win'"; do
        if grep -Fq -- "$expected" "$build_script"; then
            pass "build script contains '$expected'"
        else
            fail "build script is missing '$expected'"
        fi
    done
fi

if [ -f "$ROOT/docs/windows-release.md" ]; then
    pass "docs/windows-release.md exists"
else
    fail "docs/windows-release.md is missing"
fi

# ---------------------------------------------------------------------------
section "Error and crash windows"

error_window_xaml=$(file_named ErrorWindow xaml)
error_window_code=$(find "$APP" -type f -name 'ErrorWindow.xaml.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)
crash_window_xaml=$(file_named CrashReportWindow xaml)
crash_window_code=$(find "$APP" -type f -name 'CrashReportWindow.xaml.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)
app_log_code=$(find "$APP" -type f -name 'AppLog.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)
crash_reporter_code=$(find "$APP" -type f -name 'CrashReporter.cs' \
    -not -path '*/obj/*' -not -path '*/tests/*' -print -quit 2>/dev/null)

for pair in \
    "error window XAML:$error_window_xaml" \
    "error window code-behind:$error_window_code" \
    "crash report window XAML:$crash_window_xaml" \
    "crash report window code-behind:$crash_window_code" \
    "app log service:$app_log_code"; do
    label=${pair%%:*}
    path=${pair#*:}
    if [ -n "$path" ]; then
        pass "$label exists ($(rel "$path"))"
    else
        fail "$label is missing"
    fi
done

if [ -n "$error_window_xaml" ]; then
    for expected in "Copy details" "Open logs folder" "Send report" "Recent events (redacted)"; do
        if grep -Fq "$expected" "$error_window_xaml"; then
            pass "ErrorWindow offers '$expected'"
        else
            fail "ErrorWindow is missing '$expected'"
        fi
    done

    if grep -Fq "CodeText" "$error_window_xaml" && grep -Fq "MessageText" "$error_window_xaml"; then
        pass "ErrorWindow shows a code and a plain-language message"
    else
        fail "ErrorWindow does not show both the error code and the message"
    fi
fi

if [ -n "$error_window_code" ]; then
    if grep -Fq "AppLog.ReadExcerpt" "$error_window_code"; then
        pass "ErrorWindow shows the redacted log excerpt"
    else
        fail "ErrorWindow does not read the redacted log excerpt"
    fi

    if grep -Fq "RequestSend" "$error_window_code" &&
        grep -Fq "ConsentEnabled" "$error_window_code"; then
        pass "ErrorWindow sends only through opt-in consent"
    else
        fail "ErrorWindow send path is missing the consent check"
    fi

    if grep -Fq "Quit fineQ" "$error_window_code"; then
        pass "fatal errors offer Quit"
    else
        fail "fatal errors do not offer Quit"
    fi
fi

if [ -n "$crash_window_xaml" ]; then
    for expected in "Copy details" "Open logs folder" "Send report" "Continue"; do
        if grep -Fq "$expected" "$crash_window_xaml"; then
            pass "CrashReportWindow offers '$expected'"
        else
            fail "CrashReportWindow is missing '$expected'"
        fi
    done

    if grep -Fq "WhenText" "$crash_window_xaml" && grep -Fq "VersionText" "$crash_window_xaml"; then
        pass "CrashReportWindow shows when it happened and the version/build"
    else
        fail "CrashReportWindow does not show time/version details"
    fi
fi

if [ -n "$crash_window_code" ]; then
    if grep -Fq "AppLog.ReadExcerpt" "$crash_window_code"; then
        pass "CrashReportWindow shows the redacted log excerpt"
    else
        fail "CrashReportWindow does not read the redacted log excerpt"
    fi

    if grep -Fq "RequestSend" "$crash_window_code" &&
        grep -Fq "ConsentEnabled" "$crash_window_code"; then
        pass "CrashReportWindow sends only through opt-in consent"
    else
        fail "CrashReportWindow send path is missing the consent check"
    fi
fi

if [ -n "$app_log_code" ]; then
    if grep -Fq "SpecialFolder.LocalApplicationData" "$app_log_code" &&
        grep -Fq '"FineQ"' "$app_log_code" &&
        grep -Fq '"logs"' "$app_log_code"; then
        pass "app log lives under %LOCALAPPDATA%\\FineQ\\logs"
    else
        fail "app log path is not %LOCALAPPDATA%\\FineQ\\logs"
    fi

    if grep -Fq "NormalizeDetail" "$app_log_code" && grep -Fq "LinePattern" "$app_log_code"; then
        pass "app log accepts only token details and re-validates excerpts"
    else
        fail "app log does not restrict entries to structured tokens"
    fi
fi

if [ -n "$crash_reporter_code" ]; then
    if grep -Fq "TakeCrashReportNotice" "$crash_reporter_code" &&
        grep -Fq "RequestSend" "$crash_reporter_code"; then
        pass "CrashReporter exposes the next-launch notice and send request"
    else
        fail "CrashReporter is missing the crash notice or send request"
    fi
fi

if [ -z "$app_code" ]; then
    fail "App.xaml.cs is missing; cannot verify error window wiring"
else
    if grep -Fq "new ErrorWindow(" "$app_code" && grep -Fq "new CrashReportWindow(" "$app_code"; then
        pass "App shows both error and crash report windows"
    else
        fail "App does not show the error and crash report windows"
    fi

    if grep -Fq "ErrorWindowDedupe" "$app_code"; then
        pass "App deduplicates repeated error codes"
    else
        fail "App has no error window dedupe; a fault loop would stack windows"
    fi

    if grep -Fq "FailureReported += OnWorkspaceFailure" "$app_code" &&
        grep -Fq "OutputFailure += OnOutputError" "$app_code" &&
        grep -Fq "ENGINE_FAULTED" "$app_code"; then
        pass "workspace output errors and engine faults reach the error window"
    else
        fail "workspace output error or engine fault path is not wired"
    fi

    if grep -Fq "TakeCrashReportNotice" "$app_code"; then
        pass "App checks for a previous crash report on launch"
    else
        fail "App never checks for a previous crash report"
    fi
fi

# The Windows style rules forbid U+2014 outside the main window title.
em_dash=$(printf '\342\200\224')
em_dash_count=0
for new_source in "$error_window_xaml" "$error_window_code" "$crash_window_xaml" \
    "$crash_window_code" "$app_log_code"; do
    [ -n "$new_source" ] || continue
    if grep -Fq "$em_dash" "$new_source"; then
        fail "$(rel "$new_source") contains U+2014"
        em_dash_count=$((em_dash_count + 1))
    fi
done
[ "$em_dash_count" -eq 0 ] && pass "new error and log sources contain no U+2014"

# ---------------------------------------------------------------------------
section "macOS-only API leakage"
leak_pattern='(^|[^A-Za-z0-9_])(AppKit|SwiftUI|AVFoundation|AVAudio[A-Za-z]*|CoreMIDI|CoreAudio|AudioToolbox|UniformTypeIdentifiers|UTType|CFString|NS[A-Z][A-Za-z]*|UserDefaults|MIDIPacketList|MIDIClientRef|MIDIEndpointRef|MIDIPortRef|Darwin\.[A-Za-z]+|Xcode|xcrun|@MainActor|@Published|\.swift)([^A-Za-z0-9_]|$)'
leak_count=0
while IFS= read -r file; do
    [ -n "$file" ] || continue
    hits=$(awk '
        BEGIN { block = 0; xml = 0 }
        {
            original = $0
            if (original ~ /macos-interop:/) next
            line = $0
            sub(/\/\/.*/, "", line)

            if (xml) {
                if (line ~ /-->/) { sub(/^.*-->/, "", line); xml = 0 }
                else next
            }
            if (line ~ /<!--/) {
                if (line ~ /-->/) sub(/<!--.*-->/, "", line)
                else { sub(/<!--.*/, "", line); xml = 1 }
            }

            if (block) {
                if (line ~ /\*\//) { sub(/^.*\*\//, "", line); block = 0 }
                else next
            }
            if (line ~ /\/\*/) {
                if (line ~ /\*\//) sub(/\/\*.*\*\//, "", line)
                else { sub(/\/\*.*/, "", line); block = 1 }
            }

            if (line ~ /^[[:space:]]*(\*|\/\/|<!--)/) next
            gsub(/\r/, "", line)
            print FNR ":" line
        }
    ' "$file" | grep -E "$leak_pattern" || true)
    if [ -n "$hits" ]; then
        leak_count=$((leak_count + 1))
        fail "$(rel "$file") uses macOS-only API without a macos-interop marker"
        printf '%s\n' "$hits" | head -5 | sed 's/^/       /'
    fi
done < <(app_sources)
[ "$leak_count" -eq 0 ] && pass "no undocumented macOS-only APIs in Windows sources"

# Also reject project-level references to the macOS tree, which a source scan
# would not see (e.g. a linked Compile item).
while IFS= read -r file; do
    [ -n "$file" ] || continue
    case "$file" in
        *.csproj|*.props|*.targets|*.sln)
            if grep -Eiq 'apps[\\/]macos|\.swift\b|xcrun|Xcode' "$file"; then
                fail "$(rel "$file") references macOS sources or tooling"
            fi
            ;;
    esac
done < <(find "$APP" -type f \( -name '*.csproj' -o -name '*.props' -o -name '*.targets' -o -name '*.sln' \) \
    -not -path '*/obj/*' -not -path '*/bin/*' -not -path '*/tests/*' -print 2>/dev/null)

# ---------------------------------------------------------------------------
section "Smoke-test sources"
smoke_source="$APP/tests/SmokeTests.cs"
if [ -f "$smoke_source" ]; then
    pass "SmokeTests.cs exists"
    if grep -Fq 'FINEQ_WINDOWS_SMOKE_TEST' "$smoke_source"; then
        pass "SmokeTests.cs is guarded by FINEQ_WINDOWS_SMOKE_TEST"
    else
        fail "SmokeTests.cs is not guarded and may break the app build when globbed"
    fi
else
    fail "apps/windows/tests/SmokeTests.cs is missing"
fi

if [ -f "$APP/tests/FineQ.Windows.SmokeTests.csproj" ]; then
    pass "smoke-test project exists"
else
    warn "no tests/FineQ.Windows.SmokeTests.csproj; compile SmokeTests.cs manually on Windows"
fi

# ---------------------------------------------------------------------------
close_section
printf '\n----------------------------------------\n'
printf 'Checks: %d passed, %d failed, %d warning(s)\n' "$passes" "$failures" "$warnings"
if [ "$failures" -gt 0 ]; then
    printf 'RESULT: FAIL (static checks only; nothing was compiled)\n'
    exit 1
fi
printf 'RESULT: PASS (static checks only; nothing was compiled)\n'
