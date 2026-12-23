#!/bin/sh
# Build the release artifacts named in the README:
#
#   artifacts/UAM-<version>-win-x64.exe      Windows desktop self-contained single file
#   artifacts/UAM-Cli-<version>-win-x64.zip  small Windows CLI archive (UAM.Cli.exe)
#   artifacts/uam_<version>_amd64.deb        Debian package with the Linux desktop tree
#                                            and the CLI at /opt/uam/cli (uam-cli)
#   artifacts/SHA256SUMS.txt                 checksums for the three files above
#   artifacts/release-provenance.json        commit, toolchain, flags and hashes
#
# Usage: scripts/package.sh [output-directory]
#
# The version comes from Directory.Build.props, so bump it there first. The
# Linux packaging files are in packaging/linux; the Debian control file is
# generated from packaging/linux/control.in.
#
# Requirements: the .NET 10 SDK (see global.json), dpkg-deb, zip, and the Linux
# desktop dependencies of the app for a smoke run. The Windows build is a
# cross-publish; it needs no Windows machine, but it is not run here.

set -eu

repo=$(cd "$(dirname "$0")/.." && pwd)
out=$(cd "$repo" && mkdir -p "${1:-artifacts}" && cd "${1:-artifacts}" && pwd)
dotnet=${DOTNET:-dotnet}
project=src/UAM.Desktop/UAM.Desktop.csproj
cli_project=src/UAM.Cli/UAM.Cli.csproj

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/Directory.Build.props" | head -n 1)
if [ -z "$version" ]; then
    echo "error: no <Version> in Directory.Build.props" >&2
    exit 1
fi

echo "UAM $version -> $out"
rm -rf "$out/win-x64" "$out/linux-x64" "$out/deb" \
    "$out/cli-win-x64" "$out/cli-linux-x64"
rm -f "$out"/UAM-*-win-x64.exe "$out"/UAM-Cli-*-win-x64.zip \
    "$out"/uam_*_amd64.deb \
    "$out/LICENSE" "$out/THIRD-PARTY-NOTICES.md" \
    "$out/SHA256SUMS.txt" "$out/release-provenance.json" \
    "$out"/SHA256SUMS.txt.sig "$out"/SHA256SUMS.txt.asc

# Reproducible build settings: deterministic IL and single-file bundles,
# stable source-path mapping, and no debug symbols. Override the path map via
# UAM_PATH_MAP if a different source root is needed.
path_map=${UAM_PATH_MAP:-"$repo=/_/uam"}
publish_uam() {
    "$dotnet" publish "$repo/$project" -c Release "$@" \
        -p:ContinuousIntegrationBuild=true \
        -p:Deterministic=true \
        -p:PathMap="$path_map" \
        -p:DebugType=none \
        -p:IncludeSourceRevisionInInformationalVersion=false
}

publish_cli() {
    "$dotnet" publish "$repo/$cli_project" -c Release "$@" \
        -p:ContinuousIntegrationBuild=true \
        -p:Deterministic=true \
        -p:PathMap="$path_map" \
        -p:DebugType=none \
        -p:IncludeSourceRevisionInInformationalVersion=false
}

# Windows: one self-contained file, no debug symbols in the release.
publish_uam -r win-x64 --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true \
    -o "$out/win-x64"
rm -f "$out"/win-x64/*.pdb
mv "$out/win-x64/UAM.Desktop.exe" "$out/UAM-$version-win-x64.exe"
rm -rf "$out/win-x64"

# Windows CLI: one self-contained single file in a small archive. It is kept
# out of the desktop installer on purpose; command-line users extract the zip.
publish_cli -r win-x64 --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true \
    -o "$out/cli-win-x64"
rm -f "$out"/cli-win-x64/*.pdb
(cd "$out/cli-win-x64" && zip -X -q "$out/UAM-Cli-$version-win-x64.zip" UAM.Cli.exe)
rm -rf "$out/cli-win-x64"

# Linux: a directory tree, which becomes /opt/uam in the package.
publish_uam -r linux-x64 --self-contained true \
    -o "$out/linux-x64"
find "$out/linux-x64" -name '*.pdb' -delete

# Linux CLI: a self-contained tree under /opt/uam/cli with a `uam-cli`
# launcher, so the existing features work from a packaged install.
publish_cli -r linux-x64 --self-contained true \
    -o "$out/cli-linux-x64"
find "$out/cli-linux-x64" -name '*.pdb' -delete

# Debian package tree. The launcher, desktop entry, icon and control template
# are version controlled; the licence is installed as the Debian copyright
# file, and the udev rule comes from the input adapter.
root="$out/deb"
install -d "$root/DEBIAN" \
    "$root/opt/uam" \
    "$root/opt/uam/cli" \
    "$root/usr/bin" \
    "$root/usr/share/applications" \
    "$root/usr/share/icons/hicolor/256x256/apps" \
    "$root/usr/lib/udev/rules.d" \
    "$root/usr/share/doc/uam"
cp -a "$out/linux-x64/." "$root/opt/uam/"
cp -a "$out/cli-linux-x64/." "$root/opt/uam/cli/"
install -m 755 "$repo/packaging/linux/uam" "$root/usr/bin/uam"
install -m 755 "$repo/packaging/linux/uam-cli" "$root/usr/bin/uam-cli"
install -m 644 "$repo/packaging/linux/uam.desktop" "$root/usr/share/applications/uam.desktop"
install -m 644 "$repo/packaging/linux/uam.png" "$root/usr/share/icons/hicolor/256x256/apps/uam.png"
install -m 644 "$repo/src/UAM.Input.Linux/99-uam-input.rules" "$root/usr/lib/udev/rules.d/99-uam-input.rules"
install -m 644 "$repo/LICENSE" "$root/usr/share/doc/uam/copyright"
install -m 644 "$repo/THIRD-PARTY-NOTICES.md" "$root/usr/share/doc/uam/THIRD-PARTY-NOTICES.md"
install -d "$root/usr/share/doc/uam/licenses"
cp -a "$repo/licenses/." "$root/usr/share/doc/uam/licenses/"

installed_size=$(du -sk "$root/opt/uam" | cut -f1)
sed -e "s/@VERSION@/$version/" -e "s/@INSTALLED_SIZE@/$installed_size/" \
    "$repo/packaging/linux/control.in" > "$root/DEBIAN/control"
chmod 644 "$root/DEBIAN/control"

dpkg-deb --root-owner-group -Zxz -b "$root" "$out/uam_${version}_amd64.deb"
rm -rf "$root"

# The same licence and notice texts that the app embeds are attached beside
# the binaries, so the release assets carry them for any download.

cp "$repo/LICENSE" "$out/LICENSE"
cp "$repo/THIRD-PARTY-NOTICES.md" "$out/THIRD-PARTY-NOTICES.md"

# Checksums, in the order the README names the files.
(cd "$out" && sha256sum "UAM-$version-win-x64.exe" \
    "uam_${version}_amd64.deb" \
    "UAM-Cli-$version-win-x64.zip" > SHA256SUMS.txt)

# Provenance so a release artifact can be traced to a commit, toolchain and
# exact build inputs without trusting the release notes.
commit=$(git -C "$repo" rev-parse HEAD 2>/dev/null || echo unknown)
tag=$(git -C "$repo" describe --tags --exact-match 2>/dev/null || true)
ref=${GITHUB_REF:-$(git -C "$repo" symbolic-ref -q --short HEAD 2>/dev/null || echo unknown)}
dotnet_version=$("$dotnet" --version)
package_sha=$(sha256sum "$repo/scripts/package.sh" | cut -d' ' -f1)
if [ -n "${SOURCE_DATE_EPOCH:-}" ]; then
    built_at=$(date -u -d "@$SOURCE_DATE_EPOCH" +%Y-%m-%dT%H:%M:%SZ 2>/dev/null ||
        date -u -r "$SOURCE_DATE_EPOCH" +%Y-%m-%dT%H:%M:%SZ)
else
    built_at=$(date -u +%Y-%m-%dT%H:%M:%SZ)
fi
printf '%s\n' \
    "{" \
    "  \"schemaVersion\": \"1.0\"," \
    "  \"product\": \"UAM\"," \
    "  \"version\": \"$version\"," \
    "  \"commit\": \"$commit\"," \
    "  \"tag\": \"$tag\"," \
    "  \"ref\": \"$ref\"," \
    "  \"builtAtUtc\": \"$built_at\"," \
    "  \"sourceDateEpoch\": \"${SOURCE_DATE_EPOCH:-}\"," \
    "  \"dotnetVersion\": \"$dotnet_version\"," \
    "  \"runnerOs\": \"${RUNNER_OS:-$(uname -s)}\"," \
    "  \"packageScriptSha256\": \"$package_sha\"," \
    "  \"reproducibleBuild\": {\"deterministic\": true, \"pathMap\": \"$path_map\", \"continuousIntegrationBuild\": true, \"debugType\": \"none\"}," \
    "  \"artifacts\": {" \
    "    \"UAM-$version-win-x64.exe\": {\"sha256\": \"$(sha256sum "$out/UAM-$version-win-x64.exe" | cut -d' ' -f1)\", \"bytes\": $(stat -c%s "$out/UAM-$version-win-x64.exe")}," \
    "    \"uam_${version}_amd64.deb\": {\"sha256\": \"$(sha256sum "$out/uam_${version}_amd64.deb" | cut -d' ' -f1)\", \"bytes\": $(stat -c%s "$out/uam_${version}_amd64.deb")}," \
    "    \"UAM-Cli-$version-win-x64.zip\": {\"sha256\": \"$(sha256sum "$out/UAM-Cli-$version-win-x64.zip" | cut -d' ' -f1)\", \"bytes\": $(stat -c%s "$out/UAM-Cli-$version-win-x64.zip")}" \
    "  }," \
    "  \"checksumsFile\": {\"name\": \"SHA256SUMS.txt\", \"sha256\": \"$(sha256sum "$out/SHA256SUMS.txt" | cut -d' ' -f1)\"}" \
    "}" > "$out/release-provenance.json"

echo
(cd "$out" && sha256sum -c SHA256SUMS.txt && ls -l "UAM-$version-win-x64.exe" "uam_${version}_amd64.deb" "UAM-Cli-$version-win-x64.zip" SHA256SUMS.txt)
