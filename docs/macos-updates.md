# macOS updates

fineQ ships an ad-hoc signed app, so it uses a small in-app updater instead of embedding
Sparkle. `apps/macos/Updater.swift` reads a static manifest from the latest GitHub release:

```
https://github.com/eliamarinen/fineQ/releases/latest/download/updates.json
```

The request bypasses caches. The manifest names the version, build, minimum macOS, zip
URL, byte length, SHA-256 and Ed25519 signature:

```json
{
  "version": "0.2.0",
  "build": 42,
  "minOS": "13.0",
  "url": "https://github.com/eliamarinen/fineQ/releases/download/v0.2.0/fineQ-0.2.0-macos-arm64.zip",
  "length": 12345678,
  "sha256": "…",
  "edSignature": "…",
  "notes": "fineQ 0.2.0 for macOS 13.0 or later."
}
```

The updater downloads the zip, verifies its length, SHA-256 and signature with the public
key in `Info.plist` (`SUPublicEDKey`), then unpacks it with `ditto`. It refuses to update
when running from `/AppTranslocation/`, from a read-only volume, or from a directory it
cannot write. The old bundle is moved to `fineQ.app.old`; if the replacement cannot be
moved into place it is moved back. Quarantine is removed from the new bundle, a detached
script waits for the old process to exit, and `open -n` relaunches the app.

The updater prompts before installing. At launch it checks in the background and only
shows a prompt when a newer build exists; it never installs silently. "Check for
Updates…" in the app menu runs the same check and reports when the app is current.

## Signing keys

The Ed25519 keypair is a Sparkle key. The public key lives in `Info.plist` as
`SUPublicEDKey`. The private key is stored only as the repository secret
`SPARKLE_PRIVATE_KEY`; it is never committed. To rotate or recreate it with the Sparkle
2.10.1 tools:

```sh
curl -fsSLO https://github.com/sparkle-project/Sparkle/releases/download/2.10.1/Sparkle-2.10.1.tar.xz
tar -xf Sparkle-2.10.1.tar.xz
./bin/generate_keys --account app.fineq          # prints SUPublicEDKey
./bin/generate_keys --account app.fineq -x /secure/path/private-key.txt
gh secret set SPARKLE_PRIVATE_KEY < /secure/path/private-key.txt
```

Change the public key in `apps/macos/Info.plist` whenever the key changes, then release.

## Releases

`.github/workflows/macos-release.yml` runs on tags matching `v*` and on manual dispatch.
It stamps `CFBundleShortVersionString` from the tag and `CFBundleVersion` from
`git rev-list --count HEAD`, builds with `apps/macos/build.sh`, packages the app as a zip
and DMG, generates `appcast.xml`, `updates.json` and the signature, then creates the
release if needed and uploads with `--clobber`. Existing releases such as `v0.1` are
updated in place rather than failing.

## Gatekeeper and TCC caveats

- The app is ad-hoc signed and not notarized. The updater removes
  `com.apple.quarantine` from the replacement bundle it installs, so the normal update
  path relaunches without a Gatekeeper prompt. A DMG downloaded and opened by hand still
  needs right-click → Open or an approval in System Settings → Privacy & Security.
- Ad-hoc signatures change with every build. macOS may treat the updated app as a new
  app for TCC permissions: microphone, audio input, Accessibility, Automation, local
  network and files-and-folders grants can be reset, and the operator may need to
  re-approve them after an update. Notarized Developer ID signing would avoid this.
- Updating in place requires a writable install location. `/Applications` is writable by
  an administrator; a copy in `~/Downloads` or on a read-only disk image is not.
- Launch Services can briefly keep the old `fineQ.app.old` bundle visible. It is a backup
  and can be removed manually once the new version is confirmed working.
