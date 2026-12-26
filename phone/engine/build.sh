#!/usr/bin/env bash
# Builds the engine into engine/out:
#   engine/build.sh          for phones, arm64-v8a and x86_64 (needs the Android NDK; CI has it)
#   engine/build.sh here     for this computer, to try the app with the phone kit's dev.py
set -euo pipefail
cd "$(dirname "$0")"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [[ ${1:-} == here ]]; then
  dotnet publish -c Release -r linux-x64 -o out/here
  exit
fi
SKIA=$(sed -n 's/.*"SkiaSharp" Version="\([^"]*\)".*/\1/p' engine.csproj)
ndk=${ANDROID_NDK_LATEST_HOME:-${ANDROID_NDK_HOME:?The Android NDK is needed}}
export PATH="$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin:$PATH"
curl -sSfL --retry 5 -o /tmp/skia.nupkg "https://api.nuget.org/v3-flatcontainer/skiasharp.nativeassets.android/$SKIA/skiasharp.nativeassets.android.$SKIA.nupkg"
for pair in arm64-v8a:arm64:aarch64 x86_64:x64:x86_64; do
  IFS=: read -r abi rid arch <<<"$pair"
  dotnet publish -c Release -r "linux-bionic-$rid" -o "/tmp/an-$rid" \
    -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true -p:CppCompilerAndLinker="$arch-linux-android29-clang" -p:SysRoot="$ndk/toolchains/llvm/prebuilt/linux-x86_64/sysroot" -p:ObjCopyName=llvm-objcopy
  mkdir -p "out/$abi"
  cp "$(find "/tmp/an-$rid" -name '*audionodes.so' | head -1)" "out/$abi/libaudionodes.so"
  unzip -p /tmp/skia.nupkg "runtimes/android-$rid/native/libSkiaSharp.so" > "out/$abi/libSkiaSharp.so"
done
ls -l out/*
