# Anonymous crash reporting on macOS

fineQ can send anonymous crash and error reports to
`https://reports.fineq.puriteum.com`. Reporting is **off by default** and is controlled in
**Settings → Privacy**. The client is implemented in `apps/macos/CrashReporter.swift` and
`apps/macos/ReportConsentView.swift`; the wire format is defined by
`services/fineq-reports/PROTOCOL.md`.

## Consent model

- No network request is made before the Settings toggle is enabled. Launching, crashing and
  writing local files never contacts the reporting service.
- Turning consent on enrolls this Mac: the app asks for a challenge, generates a P-256
  device key, signs the enrollment proof and stores the returned `install_id` and `key_id`.
- Turning consent off stops enrollment and uploads immediately. Local reports continue to be
  written so a crash is not lost before the operator decides; they stay on the Mac until
  deleted or sent after consent is re-enabled.
- Reports are queued and sent on later launches as well as when consent is enabled.

The Settings section shows the enrollment state, the number of queued reports and the local
folder path. It offers:

| Control | Effect |
| --- | --- |
| **Preview Local Reports…** | Shows the redacted JSON that would be uploaded, one file at a time. |
| **Delete Local Reports** | Removes every queued report from this Mac. |
| **Reset Install ID** | Deletes the device key and install ID from the Keychain and starts a new anonymous installation on the next consented run. |
| **Send Now** | Retries enrollment and queued uploads while consent is on. |

## Local files

Reports are written to:

```text
~/Library/Application Support/fineQ/crashes/
```

Each file is `report-<uuid>.json` and contains exactly the payload that will be uploaded;
the file bytes are what gets hashed and signed. The folder is created with `0700`
permissions and files are written atomically with `0600`. A `heartbeat.json` file records the
current session and is not a report.

Files are pruned when read or enqueued:

- reports older than 7 days are deleted unsent;
- at most 50 reports are kept;
- one payload may not exceed 24 KB; if it does, the stack is shortened first;
- malformed files are deleted.

## What a report contains

The schema is strict and mirrors PROTOCOL.md: `schema_version`, `report_id`, `occurred_at`,
`kind`, `app_version`, `app_build`, `os_name`, `os_version`, `arch`, `locale`, `cue_kind`,
`error_code`, `stack`, `uptime_s`, `session_id` and `consent_version`.

Never included: cue names, show titles, file names, paths, user names, URLs, free-text
failure messages or file contents. Stack frames are capped at 40, symbols are stripped to a
safe alphabet, and `file` is always empty. `error_code` is an uppercase identifier such as
`UNEXPECTED_EXCEPTION`, `UNEXPECTED_TERMINATION`, `ENGINE_FAULTED` or `OUTPUT_ERROR`.

## Crash and error capture

`CrashReporter.start()` runs at app launch and installs:

1. `NSSetUncaughtExceptionHandler`, which writes a `crash` report with error code
   `UNEXPECTED_EXCEPTION` from the exception's call stack.
2. A heartbeat file, rewritten every 20 seconds. A clean quit marks the heartbeat as clean.
   On the next launch, an unclean heartbeat that did not already capture an exception emits
   a `crash` report with error code `UNEXPECTED_TERMINATION`.

Swift `fatalError`, `precondition` failures and fatal signals cannot all be trapped without a
new dependency, so the heartbeat is the fallback for those terminations. No third-party
crash framework is used.

`CrashReporter` exposes a small API for engine and output failures:

```swift
CrashReporter.shared.report(code: "ENGINE_FAULTED", cueKind: "other")
CrashReporter.shared.report(code: "AUDIO_OUTPUT_FAILED", cueKind: "audio")
```

`FineQApp` wires this to transitions of `snapshot.engineFaulted` and `workspace.lastFailure`.
Failure sites pass an explicit stable code alongside the banner text; messages are never
classified. The API only accepts a typed code and one of the protocol's cue kinds; callers
cannot attach a message.

### Error window

`apps/macos/ErrorWindow.swift` owns one native window for nonfatal failures:

| Code | Meaning |
| --- | --- |
| `AUDIO_DEVICE_LOST` | The selected output device stopped responding. |
| `AUDIO_OUTPUT_FAILED` | A cue could not be played through the audio output. |
| `ENGINE_FAULTED` | The audio engine reported a fault. |
| `SHOW_LOAD_FAILED` | A show could not be opened or read. |
| `SHOW_SAVE_FAILED` | A show could not be written. |
| `INVALID_OPERATION` | The current command or input operation could not complete. |
| `STARTUP_FAILED` | A required part of the app did not load. |
| `UNEXPECTED` | Any other unexpected condition. |

The window shows the stable uppercase code, a short plain-language title and message, the
version and build, and the redacted log excerpt. The raw engine, file or service message is
never shown, copied, logged or inspected to choose the code.

Buttons are **Copy Details**, **Show Logs in Finder**, **Send Report** (only while anonymous
reporting is on), and **Close**. A fatal notice labels the last button **Quit fineQ** and ends
the process after it is dismissed.

The same code inside 30 seconds is ignored, so a failing device cannot stack windows. Every
presented failure also writes one local report, so the Send Report button acts on the report
the operator is reading. A notice raised before the launch screen has handed over to a real
window is queued and shown after that window is visible.

### Crash report window

`apps/macos/CrashReportWindow.swift` runs on the next launch when `CrashReporter` finds an
unshown `crash` or `hang` report from an earlier session, including the missed-heartbeat
report. It shows the stable code, the local event time, the version and build recorded in the
report, the report kind, and the same redacted log excerpt.

Shown report IDs are persisted in `UserDefaults` under
`fineq.reports.shownCrashReports`. The newest unshown report opens once; every earlier-run
crash report is marked as shown at the same time so the window does not return on every
launch. A crash captured during the current run is not presented by the startup scan; it
stays in the local queue.

Buttons are **Copy Details**, **Show Logs in Finder**, **Send Report** (only while anonymous
reporting is on), and **Continue**. Requesting a send only queues or retries the background
upload; the window never says the report was delivered.

### Local application log

`apps/macos/AppLog.swift` writes a small structured log to:

```text
~/Library/Application Support/fineQ/logs/app-YYYY-MM-DD.log
```

Each line has exactly this shape:

```text
2026-12-13T12:34:56.789Z ERROR AUDIO_DEVICE_LOST audio
```

The fields are a UTC timestamp, a level (`INFO`, `WARN`, `ERROR`), a normalized uppercase code
made of `[A-Z0-9_]`, and an optional cue-kind token. The only accepted detail tokens are
`audio`, `fade`, `group`, `wait`, `control`, `network`, `midi`, `memo` and `other`. A caller
cannot attach a path, show or cue name, URL, user name, exception message or free text.

The log holds at most 2 MB per daily file, keeps the newest five files, and deletes files
older than seven days. Repeated identical events within five seconds collapse to one line.

Before a line appears in the error or crash report window, `readExcerpt` re-reads it and
checks it again against the exact write pattern and the cue-kind allow-list. A hand-edited or
foreign line, or one longer than 160 characters, is skipped. Only the newest three daily files,
at most 40 lines and 4000 characters, are shown.

### Fatal startup notices

A fatal startup notice (code `STARTUP_FAILED`) is written as a `crash` report and shown in the
error window with the dismiss button labelled **Quit fineQ**. Dismissing it calls `exit(1)`
after the local report has been written, so a broken UI or a dirty show cannot leave a
half-dead process running.

## Device key and signatures

The preferred key is a P-256 key in the Secure Enclave with private-key usage, stored under
the application tag `app.fineq.reports.device-key`. If Secure Enclave key creation or
Keychain persistence is unavailable (for example an ad-hoc signed development build), the
client falls back to a CryptoKit P-256 key whose raw private bytes are stored in the login
Keychain as a generic password. No private key is ever written to UserDefaults, the report
folder or the app bundle.

Only the `install_id`, `key_id`, a key-storage marker and the report sequence number live in
UserDefaults. Both identifiers are public lookup values, not secrets.

Requests use the canonical strings from PROTOCOL.md, including the trailing newline on the
last line. Signatures are raw IEEE P1363 `r || s` (64 bytes) encoded as base64url without
padding. Secure Enclave returns DER, which the client converts to `r || s`; CryptoKit returns
the raw form directly.

The enrollment body is the strict five-field JSON documented in PROTOCOL.md. The enrollment
proof is sent in the `X-FQ-Sig` header, because the documented body has no signature field
and unknown JSON keys are rejected. If the service adopts a different carrier for the proof,
this header is the only client change needed.

## Upload and retry

Reports are sent in `occurred_at` order with headers `X-FQ-Install`, `X-FQ-Key-Id`,
`X-FQ-Ts`, `X-FQ-Nonce`, `X-FQ-Seq`, `Idempotency-Key` and `X-FQ-Sig`.

- `2xx` and `409` remove the local file.
- Transport failures, `429`, `5xx` are retried up to three times per pass with exponential
  backoff; the file stays queued for a later launch.
- `400`, `413`, `422` drop the report, because the schema will not become valid by retrying.
- `401`/`403` clear the installation and ask the operator to reset the install ID.

The URLSession is ephemeral: no cookies, no shared cache, no persisted credentials. The
service URL and host are public constants; no server secret ships in the app or in
`Info.plist`.

## Verifying a build

```sh
sh apps/macos/build.sh
codesign --verify --strict target/macos/fineQ.app
```

The reporter uses only AppKit, Foundation, CryptoKit and Security. It has no package
dependencies and targets macOS 13.
