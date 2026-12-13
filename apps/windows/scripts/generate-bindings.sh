#!/bin/sh
set -eu

# Regenerates the C# UniFFI bindings from the macOS release library.
# Run from anywhere; paths are resolved from this script's location.
cd "$(dirname "$0")/../../.."

bindgen=".tools/bin/uniffi-bindgen-cs"
library="target/release/libfineq_ffi.dylib"
output="apps/windows/bindings"

if [ ! -x "$bindgen" ]; then
    printf 'error: %s is missing or not executable\n' "$bindgen" >&2
    printf 'Install uniffi-bindgen-cs v0.12.1 under .tools/bin first.\n' >&2
    exit 1
fi

if [ ! -f "$library" ]; then
    printf 'error: %s is missing\n' "$library" >&2
    printf 'Build it first: cargo build --release -p fineq-ffi\n' >&2
    exit 1
fi

mkdir -p "$output"
"$bindgen" --library --no-format -o "$output" "$library"

printf 'Generated C# bindings in %s\n' "$output"
