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
xcrun actool --compile "$bundle/Resources" --platform macosx \
    --minimum-deployment-target 13.0 --app-icon fineq \
    --output-partial-info-plist "$build/icon.plist" apps/macos/fineq.icon
# The launch screen draws the mark directly; the asset catalog still supplies the Dock icon.
cp apps/macos/fineq.icon/Assets/icon.png "$bundle/Resources/icon.png"
xcrun swiftc -target "$(uname -m)-apple-macosx13.0" \
    -Xcc "-fmodule-map-file=$bindings/fineq_ffiFFI.modulemap" \
    "$bindings/fineq_ffi.swift" apps/macos/*.swift apps/macos/CueList/*.swift "$library.a" \
    -o "$bundle/MacOS/fineQ"
cp apps/macos/Info.plist "$bundle/Info.plist"
/usr/libexec/PlistBuddy -c "Merge \"$build/icon.plist\"" "$bundle/Info.plist"
# actool supplies CFBundleIconName/CFBundleIconFile; keep a file fallback for older Finder
# versions when the asset catalog key is missing.
if ! /usr/libexec/PlistBuddy -c "Print :CFBundleIconFile" "$bundle/Info.plist" >/dev/null 2>&1; then
    /usr/libexec/PlistBuddy -c "Add :CFBundleIconFile string fineq" "$bundle/Info.plist"
fi
codesign --force --sign - "$build/fineQ.app"
printf 'Built %s\n' "$build/fineQ.app"
