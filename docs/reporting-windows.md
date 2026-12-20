# Anonymous error reporting on Windows

fineQ for Windows can upload anonymous crash and error reports to
`https://reports.fineq.puriteum.com`. Uploading is **opt-in** and off by default. The local
report writer is always active; the network code never runs before consent.

The wire contract is defined in
[`services/fineq-reports/PROTOCOL.md`](https://github.com/eliamarinen/fineQ/blob/main/services/fineq-reports/PROTOCOL.md). This document
covers the Windows client around it: consent, local storage, key handling, queueing, and the
places App wires engine and output errors.

**Status:** this code was written on macOS without a .NET SDK. It has not been compiled or
run. Treat the first Windows build as the first compile.

## Consent and the Settings UI

`SettingsView` has a **Privacy** tab that hosts `ReportConsentView`. The tab contains:

- an opt-in checkbox ("Send anonymous crash and error reports");
- the current enrollment state and local report count;
- **Preview latest report**, which reads the newest local file and displays the exact
  redacted JSON that would be uploaded;
- **Delete local reports**, which removes every local report file;
- **Reset install ID**, which forgets the install ID, the device key and the request
  sequence, without deleting reports or changing consent.

All three actions are local. Confirmation appears before deletion or reset. There is no
network request from this view. Turning consent off stops new upload work immediately;
turning it on starts enrollment in the background.

## Local reports

Reports are written to:

```text
%LOCALAPPDATA%\FineQ\crashes\report-<utc-stamp>-<report-id>.json
```

Each file is the strict report payload from the protocol, with a compact JSON body. The
client keeps at most **10** reports and deletes anything older than **7 days**, both at
startup and after writing a new report. The count and age limits apply whether consent is on
or off.

Reports are written for:

| Event | Kind | Error code |
| --- | --- | --- |
| `DispatcherUnhandledException` | `crash` | `UNEXPECTED` |
| `AppDomain.UnhandledException` | `crash` | `UNEXPECTED` |
| `TaskScheduler.UnobservedTaskException` | `error` | `UNEXPECTED` |
| Startup composition failure | `crash` | `UNEXPECTED` |
| Missed heartbeat from the previous run | `crash` | `UNEXPECTED` |
| Output device lost / offline | `error` | `AUDIO_DEVICE_LOST` |
| Engine fault (`Snapshot.EngineFaulted`) | `error` | `ENGINE_FAULTED` |
| Other output fault | `error` | `UNEXPECTED` |

The heartbeat file is `%LOCALAPPDATA%\FineQ\reporting-heartbeat.json`. A timer rewrites it
every 30 seconds. A normal exit deletes it. If the next launch finds a heartbeat that was
never marked clean, it writes one crash report for the previous session and then removes the
file. The report uses the previous session ID and last heartbeat time.

### Redaction

The payload contains only:

- app version/build, Windows version, CPU architecture, locale;
- the protocol cue kind (audio, fade, group, wait, control, network, midi, memo, other);
- a fixed error code;
- up to 40 stack frames with assembly name, type/method symbol, source file **basename**,
  line number and an `in_app` flag;
- a random session ID, report ID, uptime and consent version.

It never includes `Exception.Message`, cue or show names, file paths, usernames, URLs, file
contents, or free text. The `error_code` is normalised to uppercase letters, digits and
underscores before it is written. Server-side retention is controlled by the reporting
service, not this client.

## Device identity and keys

State is stored in `%LOCALAPPDATA%\FineQ\reporting.json`:

```json
{
  "consent": false,
  "consentVersion": 1,
  "installId": null,
  "keyId": null,
  "publicKey": null,
  "keyStore": null,
  "keyName": null,
  "sequence": 0,
  "enrolledAt": null
}
```

The private key is never written to this file.

On the first consented launch the client:

1. Tries to create a **non-exportable P-256 CNG key** with
   `CngProvider.MicrosoftSoftwareKeyStorageProvider`, `CngAlgorithm.ECDsaP256`,
   `CngExportPolicies.None` and `CngKeyUsages.Signing`. The key name is stored in
   `reporting.json`; the private key stays in the CNG key store.
2. If CNG is unavailable, creates `ECDsa.Create(ECCurve.NamedCurves.nistP256)` and wraps the
   PKCS#8 private key with **DPAPI for the current Windows user** before writing it to
   `%LOCALAPPDATA%\FineQ\reporting-key.bin`. The file is never plaintext.
3. Requests `POST /v1/enroll/challenge` with `app_id`, `os_name`, `os_version` and `arch`.
4. Solves the server's proof of work: find a lowercase hex `candidate` whose
   `SHA-256("<challenge_id>:<candidate>")` has `difficulty` leading zero bits. The solve
   runs on the background flush task and stops if consent is turned off.
5. Signs the protocol enrollment proof with the new key and posts `/v1/enroll` with the
   signed proof in `X-FQ-Sig`. The enrollment body stays an exact five-key object:
   `challenge_id`, `candidate`, `app_id`, `public_key`, `alg`.
6. Stores `install_id`, `key_id` and the public key in `reporting.json`.

Existing keys are reopened by `CngKey.Open` or by DPAPI-unprotecting the fallback file. If a
key cannot be opened, the client clears the old identity and creates a new one.

### Signature format

Signing uses:

```csharp
ecdsa.SignData(
    Encoding.UTF8.GetBytes(canonical),
    HashAlgorithmName.SHA256,
    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
```

The result is the raw 64-byte `r || s` value, encoded as base64url without padding. Canonical
strings end every line with `\n`, including the last line, and use
`reports.fineq.puriteum.com` as the host.

Report signing uses the exact body bytes that are posted. `body_sha256_b64url` is
base64url(SHA-256(body)). The signed headers are `X-FQ-Install`, `X-FQ-Key-Id`, `X-FQ-Ts`,
`X-FQ-Nonce`, `X-FQ-Seq`, `Idempotency-Key` and `X-FQ-Sig`.

The enrollment body is a closed schema, so the signed proof travels only in the `X-FQ-Sig`
header. The client sends `challenge_id`, `candidate`, `app_id`, `public_key` and `alg`, and
nothing else. `candidate` is the lowercase hex proof-of-work solution, not a server-provided
value.

## Queue and upload

Each local report is queued by file name. Uploads run in the background after consent, after
startup, or after a new report. A report is marked uploaded in
`%LOCALAPPDATA%\FineQ\reporting-sent.json` by its `report_id`; the server's idempotency key is
the same report ID, so a lost response or a lost `reporting-sent.json` re-uploads safely.

The client:

- caps each report body at **32 KiB**, trimming the stack from 40 frames if needed;
- retries transport failures, 408, 429 and 5xx with exponential backoff (1, 2, 4, 8, 16
  seconds; at most 5 attempts per report);
- does not retry other 4xx responses;
- stops a flush on the first unrecoverable failure so a broken server does not get hammered;
- increments the per-install sequence before each signed attempt and persists it, so a
  retry can use a fresh timestamp, nonce and sequence;
- checks consent before every attempt.

The HTTP client is created lazily and has a 20 second timeout. No request is made while
consent is off.

## API and wiring

`FineQ.Windows.Services.CrashReporter` is the process-wide reporter:

```csharp
CrashReporter.Current.Initialize();      // App.OnStartup
CrashReporter.Current.Shutdown();        // App.OnExit, normal exit
CrashReporter.Current.Report(code, cueKind);
CrashReporter.Current.CaptureException(exception, kind, code, cueKind);
CrashReporter.Current.SetConsent(true);
```

`Report(code, cueKind)` is internal to the app assembly. It writes the local JSON and, when
consent is on, schedules an upload.

`App.xaml.cs` wires:

- the three unhandled-exception events;
- startup failure;
- `WindowsOutputSink.OutputFailure`, whose explicit error code (`AUDIO_DEVICE_LOST`,
  `ENGINE_FAULTED` or `AUDIO_OUTPUT_FAILED`) is forwarded with the cue ID used to look up
  the cue kind on the UI dispatcher;
- `WorkspaceViewModel.FailureReported`, whose explicit code is logged and presented for
  reportable workspace failures;
- `WorkspaceViewModel.PropertyChanged` for the `Snapshot` property, reporting
  `ENGINE_FAULTED` once when `Snapshot.EngineFaulted` transitions to true;
- a starting `Snapshot.EngineFaulted` state, so a restored faulted show is reported once.

Output errors are throttled per code and cue ID for 10 seconds to avoid spamming the local
queue when an audio worker repeats the same failure.

## Project hooks

No `.csproj` change is required. The SDK default compile globs include
`Services/CrashReporter.cs` and `Views/ReportConsentView.xaml(.cs)`. `SettingsView.xaml`
references the new view in the `FineQ.Windows.Views` namespace, and `App.xaml.cs` adds the
event handlers described above. The app remains on .NET 8 WPF with no new NuGet packages:
`System.Text.Json`, `System.Net.Http`, `System.Security.Cryptography` and DPAPI/CNG through
P/Invoke are in-box.

## Verification

Because there is no .NET SDK on the authoring machine, only static checks were run:

```sh
bash apps/windows/tests/verify-port.sh
xmllint --noout apps/windows/Views/ReportConsentView.xaml
git diff --check
```

`verify-port.sh` still passes. Windows compilation, CNG/DPAPI behavior, enrollment response
shapes, and the live `reports.fineq.puriteum.com` endpoint remain unverified until they are
run on Windows hardware.
