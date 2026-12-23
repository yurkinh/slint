#!/bin/bash
# Copyright © SixtyFPS GmbH <info@slint.dev>
# SPDX-License-Identifier: GPL-3.0-only OR LicenseRef-Slint-Royalty-free-2.0 OR LicenseRef-Slint-Software-4.0

# Builds slint-dotnet as a static library for wasm32-unknown-emscripten into target/browser/slint_dotnet.a,
# which Slint.targets links into browser-wasm apps.
# Needs rustup's wasm32-unknown-emscripten target.
# Usage: build_dotnet_browser.sh [cargo profile, release by default]

set -eu

profile=${1:-release}
cd "$(dirname "$0")/.."
dir=$profile
[ "$profile" = dev ] && dir=debug
export CARGO_TARGET_DIR=target/emscripten
# The app links every import of Slint.dll statically, so the library needs the testing exports too.
cargo rustc --profile "$profile" -p slint-dotnet --target wasm32-unknown-emscripten \
    --no-default-features --features testing --crate-type staticlib

mkdir -p target/browser
cp "$CARGO_TARGET_DIR/wasm32-unknown-emscripten/$dir/libslint_dotnet.a" target/browser/slint_dotnet.a
