#!/bin/sh
set -eu
cd "$(dirname "$0")/../../.."
bindings="$PWD/target/macos/bindings"
xcrun swiftc -target "$(uname -m)-apple-macosx13.0" \
    -Xcc "-fmodule-map-file=$bindings/fineq_ffiFFI.modulemap" \
    "$bindings/fineq_ffi.swift" apps/macos/ShowWorkspace.swift \
    apps/macos/AppLog.swift apps/macos/ShowInput.swift apps/macos/ShowOutput.swift \
    apps/macos/LaunchScreen.swift apps/macos/TransportCueActions.swift \
    apps/macos/KeyboardBindings.swift apps/macos/FadeCurveMath.swift \
    apps/macos/tests/OutputSmoke.swift target/release/libfineq_ffi.a \
    -o target/macos/output-smoke
target/macos/output-smoke
