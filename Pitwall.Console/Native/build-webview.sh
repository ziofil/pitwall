#!/usr/bin/env bash
# Builds the webview library that draws the F1 TV login window, for ARM Linux, which
# SharpWebview ships no build of. linux-arm64 builds of Pitwall.Console run this (see the
# project file); it can also be run by hand.
#
# The library is webview/webview at the commit SharpWebview.Aot 0.13.0 builds its own from (see
# the CMakeLists.txt at https://github.com/webview/webview_csharp), compiled against GTK 3 and
# WebKitGTK 4.1, as theirs is. Needs curl, g++, pkg-config and WebKitGTK 4.1's headers
# (webkit2gtk-4.1 on Arch, libwebkit2gtk-4.1-dev on Debian and Ubuntu).
#
# Usage: build-webview.sh <where to write libwebview.so>
set -euo pipefail

output=${1:?usage: build-webview.sh <where to write libwebview.so>}

commit=adbb85d0f54537b8034ece0bab67c7d1438e3cda
declare -A sha256=(
  [webview.h]=1acbbd06d758f917f26cc6937b5fb61b3a691e60aa849c3aa85dd3c457cdf04a
  [webview.cc]=37b3381fa4bcf4232c3f9ad99ad5d352cd4116f5773e727dea506535a3b83eaf
)

source=$(mktemp -d)
trap 'rm -rf "$source"' EXIT

for file in webview.h webview.cc; do
  curl -fsSL "https://raw.githubusercontent.com/webview/webview/$commit/$file" -o "$source/$file"
  echo "${sha256[$file]}  $source/$file" | sha256sum --check --quiet
done

mkdir -p "$(dirname "$output")"
# shellcheck disable=SC2046 # pkg-config's flags are meant to split
g++ -std=c++17 -O2 -shared -fPIC -s -DWEBVIEW_BUILD_SHARED "$source/webview.cc" \
  $(pkg-config --cflags --libs gtk+-3.0 webkit2gtk-4.1) -o "$output"
