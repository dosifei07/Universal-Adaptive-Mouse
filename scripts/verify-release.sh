#!/bin/sh
# Verify release artifacts before publishing or after download.
#
# Usage: scripts/verify-release.sh [artifact-directory]
#
# Always checks SHA256SUMS.txt against the files beside it and checks that
# release-provenance.json names the same artifact hashes. When a signing key
# is configured, a detached signature is verified too: SHA256SUMS.txt.sig
# (GPG) or SHA256SUMS.txt.asc (ASCII-armoured GPG). Set UAM_REQUIRE_SIGNATURE=1
# to fail when no signature file exists.
set -eu

out=$(cd "${1:-artifacts}" && pwd)
require_signature=${UAM_REQUIRE_SIGNATURE:-0}

if [ ! -f "$out/SHA256SUMS.txt" ]; then
    echo "error: $out/SHA256SUMS.txt is missing" >&2
    exit 1
fi

(cd "$out" && sha256sum -c SHA256SUMS.txt)

provenance="$out/release-provenance.json"
require_provenance=${UAM_REQUIRE_PROVENANCE:-0}
if [ "$require_provenance" = "1" ] && [ ! -f "$provenance" ]; then
    echo "error: UAM_REQUIRE_PROVENANCE=1 but $provenance is missing" >&2
    exit 1
fi

if [ -f "$provenance" ]; then
    python3 - "$out" "$provenance" <<'PY'
import hashlib, json, pathlib, sys
out = pathlib.Path(sys.argv[1])
data = json.loads(pathlib.Path(sys.argv[2]).read_text())
for name, meta in data.get("artifacts", {}).items():
    path = out / name
    if not path.is_file():
        raise SystemExit(f"error: provenance names missing artifact {name}")
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    if digest != meta.get("sha256"):
        raise SystemExit(
            f"error: provenance hash mismatch for {name}: {digest} != {meta.get('sha256')}")
    if path.stat().st_size != meta.get("bytes"):
        raise SystemExit(f"error: provenance size mismatch for {name}")
checksums = data.get("checksumsFile", {})
if checksums:
    path = out / checksums.get("name", "SHA256SUMS.txt")
    if not path.is_file():
        raise SystemExit("error: provenance names missing checksum file")
    digest = hashlib.sha256(path.read_bytes()).hexdigest()
    if digest != checksums.get("sha256"):
        raise SystemExit(
            f"error: provenance checksum file hash mismatch: {digest} != {checksums.get('sha256')}")
print("release-provenance.json: artifact hashes match")
PY
fi

verified_sig=0
for sig in SHA256SUMS.txt.sig SHA256SUMS.txt.asc; do
    if [ -f "$out/$sig" ]; then
        if ! command -v gpg >/dev/null 2>&1; then
            echo "error: $sig exists but gpg is not installed" >&2
            exit 1
        fi
        gpg --batch --verify "$out/$sig" "$out/SHA256SUMS.txt"
        verified_sig=1
    fi
done

if [ "$require_signature" = "1" ] && [ "$verified_sig" != "1" ]; then
    echo "error: UAM_REQUIRE_SIGNATURE=1 but no valid signature was verified" >&2
    exit 1
fi
