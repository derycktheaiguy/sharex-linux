#!/usr/bin/env bash
# Reproducible self-contained AppImage build for ShareX Linux.
# Requirements: dotnet 11 SDK, mksquashfs, appimagetool (APPIMAGETOOL env or PATH).
set -euo pipefail
cd "$(dirname "$0")"

export PATH="$HOME/.dotnet:$PATH"
VERSION="2.0.0"
ARCH="x86_64"
OUT="build/ShareX-Linux-${VERSION}-${ARCH}.AppImage"
APPIMAGETOOL="${APPIMAGETOOL:-appimagetool}"

echo "==> publish self-contained linux-x64"
rm -rf build/publish
dotnet publish vendor/ShareX/ShareX.csproj \
  -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false \
  -o build/publish --nologo

echo "==> assemble AppDir"
rm -rf build/AppDir
mkdir -p build/AppDir/usr/bin \
         build/AppDir/usr/share/icons/hicolor/256x256/apps \
         build/AppDir/usr/share/applications \
         build/AppDir/usr/share/metainfo \
         build/AppDir/usr/share/doc/sharex-linux
cp -a build/publish/. build/AppDir/usr/bin/
cp assets/sharex.png build/AppDir/sharex-linux.png
cp packaging/AppRun build/AppDir/AppRun
cp packaging/sharex-linux.desktop build/AppDir/sharex-linux.desktop
cp packaging/sharex-linux.desktop build/AppDir/usr/share/applications/sharex-linux.desktop
cp assets/sharex.png build/AppDir/usr/share/icons/hicolor/256x256/apps/sharex-linux.png
cp packaging/io.github.sharex_linux.ShareXLinux.appdata.xml build/AppDir/usr/share/metainfo/io.github.sharex_linux.ShareXLinux.appdata.xml
cp COPYING build/AppDir/usr/share/doc/sharex-linux/LICENSE
cp vendor/ShareX.OCR/Models/LICENSE-PaddleOCR.txt build/AppDir/usr/share/doc/sharex-linux/PaddleOCR_license.txt
cp vendor/ShareX.OCR/Models/LICENSE-OnnxRuntime.txt build/AppDir/usr/share/doc/sharex-linux/OnnxRuntime_license.txt
cp vendor/Licenses/*.txt build/AppDir/usr/share/doc/sharex-linux/
cp README.md CREDITS.md docs/SECURITY.md docs/THIRD_PARTY.md packaging/SOURCE.txt build/AppDir/usr/share/doc/sharex-linux/
mkdir -p build/AppDir/usr/share/doc/sharex-linux/docs/screenshots
cp docs/screenshots/*.png docs/screenshots/*.jpg build/AppDir/usr/share/doc/sharex-linux/docs/screenshots/
chmod +x build/AppDir/AppRun
chmod -R a+rX build/AppDir

echo "==> build AppImage"
ARCH="${ARCH}" "$APPIMAGETOOL" --appimage-extract-and-run build/AppDir "$OUT"

sha256sum "$OUT" > "$OUT.sha256"
echo "==> $OUT"
cat "$OUT.sha256"
