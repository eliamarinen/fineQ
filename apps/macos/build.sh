#!/bin/sh
set -eu

cd "$(dirname "$0")/../.."

export CARGO_TARGET_DIR="$PWD/target"
build="$CARGO_TARGET_DIR/macos"
bindings="$build/bindings"
bundle="$build/fineQ.app/Contents"
library="$CARGO_TARGET_DIR/release/libfineq_ffi"

cargo build --locked --release -p fineq-ffi
cargo run --locked -p fineq-ffi --features bindgen --bin uniffi-bindgen -- \
    generate --language swift --no-format --out-dir "$bindings" "$library.dylib"

mkdir -p "$bundle/MacOS" "$bundle/Resources"
# Ship a classic .icns bundle icon so macOS 15 CI runners (Xcode 16) and older macOS
# releases display it; Icon Composer .icon packages are unsupported on macos-15.
cp apps/macos/fineq.icns "$bundle/Resources/fineq.icns"
# The launch screen draws the transparent mark directly from the source PNG.
cp apps/macos/fineq.icon/Assets/icon.png "$bundle/Resources/icon.png"
mkdir -p "$bundle/Resources/Locales"
cp locales/*.json "$bundle/Resources/Locales/"
xcrun swiftc -target "$(uname -m)-apple-macosx13.0" \
    -Xcc "-fmodule-map-file=$bindings/fineq_ffiFFI.modulemap" \
    "$bindings/fineq_ffi.swift" apps/macos/*.swift apps/macos/CueList/*.swift "$library.a" \
    -o "$bundle/MacOS/fineQ"
cp apps/macos/Info.plist "$bundle/Info.plist"
codesign --force --sign - "$build/fineQ.app"
printf 'Built %s\n' "$build/fineQ.app"
