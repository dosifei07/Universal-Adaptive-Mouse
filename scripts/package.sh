#!/bin/sh
# Build the two release artifacts named in the README:
#
#   artifacts/UAM-<version>-win-x64.exe   Windows self-contained single file
#   artifacts/uam_<version>_amd64.deb     Debian package with the Linux tree
#   artifacts/SHA256SUMS.txt              checksums for the two files above
#
# Usage: scripts/package.sh [output-directory]
#
# The version comes from Directory.Build.props, so bump it there first. The
# Linux packaging files are in packaging/linux; the Debian control file is
# generated from packaging/linux/control.in.
#
# Requirements: the .NET 10 SDK (see global.json), dpkg-deb, and the Linux
# desktop dependencies of the app for a smoke run. The Windows build is a
# cross-publish; it needs no Windows machine, but it is not run here.

set -eu

repo=$(cd "$(dirname "$0")/.." && pwd)
out=$(cd "$repo" && mkdir -p "${1:-artifacts}" && cd "${1:-artifacts}" && pwd)
dotnet=${DOTNET:-dotnet}
project=src/UAM.Desktop/UAM.Desktop.csproj

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/Directory.Build.props" | head -n 1)
if [ -z "$version" ]; then
    echo "error: no <Version> in Directory.Build.props" >&2
    exit 1
fi

echo "UAM $version -> $out"
rm -rf "$out/win-x64" "$out/linux-x64" "$out/deb"
rm -f "$out"/UAM-*-win-x64.exe "$out"/uam_*_amd64.deb "$out/SHA256SUMS.txt"

# Windows: one self-contained file, no debug symbols in the release.
"$dotnet" publish "$repo/$project" -c Release -r win-x64 --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=none \
    -o "$out/win-x64"
rm -f "$out"/win-x64/*.pdb
mv "$out/win-x64/UAM.Desktop.exe" "$out/UAM-$version-win-x64.exe"
rm -rf "$out/win-x64"

# Linux: a directory tree, which becomes /opt/uam in the package.
"$dotnet" publish "$repo/$project" -c Release -r linux-x64 --self-contained true \
    -p:DebugType=none \
    -o "$out/linux-x64"
find "$out/linux-x64" -name '*.pdb' -delete

# Debian package tree. The launcher, desktop entry, icon and control template
# are version controlled; the licence is installed as the Debian copyright
# file, and the udev rule comes from the input adapter.
root="$out/deb"
install -d "$root/DEBIAN" \
    "$root/opt/uam" \
    "$root/usr/bin" \
    "$root/usr/share/applications" \
    "$root/usr/share/icons/hicolor/256x256/apps" \
    "$root/usr/lib/udev/rules.d" \
    "$root/usr/share/doc/uam"
cp -a "$out/linux-x64/." "$root/opt/uam/"
install -m 755 "$repo/packaging/linux/uam" "$root/usr/bin/uam"
install -m 644 "$repo/packaging/linux/uam.desktop" "$root/usr/share/applications/uam.desktop"
install -m 644 "$repo/packaging/linux/uam.png" "$root/usr/share/icons/hicolor/256x256/apps/uam.png"
install -m 644 "$repo/src/UAM.Input.Linux/99-uam-input.rules" "$root/usr/lib/udev/rules.d/99-uam-input.rules"
install -m 644 "$repo/LICENSE" "$root/usr/share/doc/uam/copyright"

installed_size=$(du -sk "$root/opt/uam" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@INSTALLED_SIZE@/$installed_size/" \
    "$repo/packaging/linux/control.in" > "$root/DEBIAN/control"
chmod 644 "$root/DEBIAN/control"

dpkg-deb --root-owner-group -Zxz -b "$root" "$out/uam_${version}_amd64.deb"
rm -rf "$root"

# Checksums, in the order the README names the files.
(cd "$out" && sha256sum "UAM-$version-win-x64.exe" "uam_${version}_amd64.deb" > SHA256SUMS.txt)

echo
(cd "$out" && sha256sum -c SHA256SUMS.txt && ls -l "UAM-$version-win-x64.exe" "uam_${version}_amd64.deb" SHA256SUMS.txt)
