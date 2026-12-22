#!/bin/bash
# Gets ffmpeg and ffprobe for the package:  Mac/get-ffmpeg.sh <arm64|x64> <folder>
# Static builds by Martin Riedl (GPLv3), the same ffmpeg version as the Windows package. Pinned addresses, checked with SHA-256.
# If an address is gone one day: pick a new build on https://ffmpeg.martin-riedl.de and change address and sums together.
set -euo pipefail
arch="$1"; to="$2"; mkdir -p "$to"
case "$arch" in
  arm64) base=https://ffmpeg.martin-riedl.de/download/macos/arm64/1795207104_9.1
         ffmpeg=1f66e9a690a7f1c9e60b012379f8869c11818d1797f45b21dbb2f2564ba61ae1; ffprobe=6ef2df5f575042923a28537ab37adf936f28bf3e7b85de23a1447ed447ec1dbd ;;
  x64)   base=https://ffmpeg.martin-riedl.de/download/macos/amd64/1795212433_9.1
         ffmpeg=35b3d82cccc2c1d644d49d15f5e57eb913a08ef68f798042c90eecec62c51f1e; ffprobe=41ca7b7cba7992e33f1da3f1bf54db8ec103a4d387b1bfac3162062e8b1074ad ;;
  *) echo "arm64 or x64" >&2; exit 2 ;;
esac
tmp=$(mktemp -d); trap 'rm -rf "$tmp"' EXIT
for n in ffmpeg ffprobe; do
  curl -fsSL --retry 3 -o "$tmp/$n.zip" "$base/$n.zip"
  echo "${!n}  $tmp/$n.zip" | shasum -a 256 -c - >/dev/null || { echo "$n: the checksum is wrong, not used" >&2; exit 1; }
  unzip -qo "$tmp/$n.zip" -d "$tmp/x"
  install -m 755 "$tmp/x/$n" "$to/$n"
done
echo "ffmpeg for $arch: $to"
