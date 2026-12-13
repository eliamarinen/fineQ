#!/bin/sh
# Full verification for the macOS app: Rust tests, app build, audio smoke test and signature.
# Keeps the existing target/macos/fineQ.app output path used by build.sh.
set -eu

cd "$(dirname "$0")/../.."

cargo test --locked --workspace -q
sh apps/macos/build.sh
sh apps/macos/tests/output-smoke.sh
codesign --verify --strict target/macos/fineQ.app
printf 'Verified %s\n' "$PWD/target/macos/fineQ.app"
