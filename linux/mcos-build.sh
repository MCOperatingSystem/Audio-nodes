#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# The MCOS Store's "Build from source" (see mcos-build.json): builds Audio Nodes' package for this system and
# this computer's processor from this code, with linux/package.sh like the release workflow does.
# Needs MCOS_SYSTEM (rpm, deb or pacman), MCOS_VERSION and MCOS_OUT.
set -euo pipefail
here=$(cd "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
version=${MCOS_VERSION:?} out=${MCOS_OUT:?}
mkdir -p "$out"

case $(uname -m) in
    x86_64)          rid=x64 ;;
    aarch64|arm64)   rid=arm64 ;;
    armv7l|armv7*)   rid=arm ;;
    *) echo "Audio Nodes can't be built for $(uname -m) (.NET doesn't exist for it)" >&2; exit 2 ;;
esac
case ${MCOS_SYSTEM:?} in
    deb)    kind=deb ;;
    rpm)    kind=rpm ;;
    pacman) kind=arch ;;
    *) echo "unknown system: $MCOS_SYSTEM" >&2; exit 2 ;;
esac

# .NET 10 SDK: the system's own if it has one, otherwise Microsoft's install script into this user's cache
# (Debian has no .NET package, and some distributions' are older)
has_sdk() { command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -qE '^(1[0-9]|[2-9][0-9])\.'; }
if ! has_sdk; then
    sdk="${XDG_CACHE_HOME:-$HOME/.cache}/audionodes-build/dotnet"
    if [ ! -x "$sdk/dotnet" ]; then
        mkdir -p "$sdk"
        curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$sdk/dotnet-install.sh"
        bash "$sdk/dotnet-install.sh" --channel 10.0 --install-dir "$sdk"
    fi
    export PATH="$sdk:$PATH" DOTNET_ROOT="$sdk"
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1

rm -rf "$here/dist"
ARCHES=$rid PACKAGES=$kind bash "$here/package.sh" "$version"
cp "$here"/dist/*.deb "$here"/dist/*.rpm "$here"/dist/*.pkg.tar.zst "$out/" 2>/dev/null || true
ls -l "$out"
ls "$out" | grep -qE '\.(deb|rpm|pkg\.tar\.zst)$' || { echo "no package was built" >&2; exit 1; }
