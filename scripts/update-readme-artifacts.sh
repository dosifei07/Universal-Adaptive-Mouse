#!/bin/sh
# Regenerate the download block in README.md from the files scripts/package.sh
# produced. Run it after packaging and before tagging:
#
#   scripts/package.sh artifacts
#   scripts/update-readme-artifacts.sh
#
# It only replaces the text between the release-artifacts markers, so the rest
# of the README stays hand-written. With --check it reports whether the README
# is stale without changing it.

set -eu

repo=$(cd "$(dirname "$0")/.." && pwd)
readme="$repo/README.md"
out=${1:-artifacts}
check=false

if [ "$out" = "--check" ]; then
    check=true
    out=artifacts
fi

version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$repo/Directory.Build.props" | head -n 1)
exe="$out/UAM-$version-win-x64.exe"
deb="$out/uam_${version}_amd64.deb"
cli_zip="$out/UAM-Cli-$version-win-x64.zip"

if [ ! -f "$exe" ] || [ ! -f "$deb" ] || [ ! -f "$cli_zip" ]; then
    echo "error: run scripts/package.sh first; missing $exe, $deb or $cli_zip" >&2
    exit 1
fi

size_mb() {
    bytes=$(wc -c < "$1")
    echo $(( (bytes + 524288) / 1048576 ))
}

exe_mb=$(size_mb "$exe")
deb_mb=$(size_mb "$deb")
cli_mb=$(size_mb "$cli_zip")
exe_sha=$(sha256sum "$exe" | cut -c1-8)
deb_sha=$(sha256sum "$deb" | cut -c1-8)
cli_sha=$(sha256sum "$cli_zip" | cut -c1-8)

block=$(mktemp)
trap 'rm -f "$block" "$block.new"' EXIT

cat > "$block" <<EOF
<!-- release-artifacts:start -->
## Download and install (v$version)

The v$version desktop binaries are published at
**[github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v$version](https://github.com/dosifei07/Universal-Adaptive-Mouse/releases/tag/v$version)**:

| Platform | Asset | Size |
| --- | --- | --- |
| Windows 10/11 x64 | \`UAM-$version-win-x64.exe\` | $exe_mb MB |
| Linux x64 (Debian/Ubuntu/Kali) | \`uam_${version}_amd64.deb\` | $deb_mb MB |
| Windows CLI x64 | \`UAM-Cli-$version-win-x64.zip\` | $cli_mb MB |

\`SHA256SUMS.txt\` ships beside them and checks out on the published files:

\`\`\`bash
sha256sum -c SHA256SUMS.txt   # $exe_sha… UAM-$version-win-x64.exe, $deb_sha… uam_${version}_amd64.deb, $cli_sha… UAM-Cli-$version-win-x64.zip
\`\`\`
<!-- release-artifacts:end -->
EOF

if ! grep -q '<!-- release-artifacts:start -->' "$readme"; then
    echo "error: README.md has no release-artifacts markers" >&2
    exit 1
fi

awk -v blockfile="$block" '
    /<!-- release-artifacts:start -->/ {
        while ((getline line < blockfile) > 0) print line
        skip = 1
        next
    }
    /<!-- release-artifacts:end -->/ { skip = 0; next }
    !skip { print }
' "$readme" > "$block.new"

if $check; then
    if diff -q "$readme" "$block.new" >/dev/null; then
        echo "README artifact block is current for v$version."
    else
        echo "README artifact block is stale for v$version; run scripts/update-readme-artifacts.sh." >&2
        exit 1
    fi
else
    mv "$block.new" "$readme"
    echo "Updated README artifact block for v$version ($exe_mb MB, $deb_mb MB)."
fi
