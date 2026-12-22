#!/bin/bash
# Builds a project with cutline-cli and exports it in several formats:
#   test-cli.sh <cutline-cli command> <folder with the test clips> <ffprobe> [log file]
# Leaves test.cutline there for the editor's tests. Every command has a time limit; one that hangs is named and ended, the rest still runs.
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
cli="$1"; dir="$2"; probe="$3"; cd "$dir"; bad=0; log="${4:-$PWD/test-cli.log}"; mkdir -p "$(dirname "$log")"; : > "$log"
L() { local s=$1; shift; bash "$here/limit.sh" $s "$log" $cli "$@" --quiet || { echo "FAIL  $*" | tee -a "$log"; bad=1; }; }
C() { L 60 "$@"; }      # changes to the project: about 1 s each
X() { L 240 "$@"; }     # exports: 15 to 30 s on GitHub's Mac
P=test.cutline
if [ "${CUTLINE_TEST_FAIL:-}" = 1 ]; then C cut-range missing.cutline 2 3; exit $bad; fi   # to see that the step turns red
C new $P a.mp4 tall.mp4 b.mp4 --mp3 song.mp3 --force
C set-trans $P 1 fade 0.6
C cut-range $P 2 3
C add-text $P "Başlık ÇĞİŞ" --at 0.5 --dur 4 --y 0.3
C add-title $P lower_third "Onur" --sub "Cutline" --at 5 --dur 2
C add-image $P pic.png --at 1 --dur 4 --layout pip --mask heart
C add-video $P b.mp4 --at 1.5 --dur 5 --in 1 --layout pip
C layer-set $P 4 --x 0.2 --y 0.75
C add-sub $P 1 2.5 "Bir altyazı"
C music $P --volume 40% --fade-out 1
C set $P FxKey cinema
C validate $P
X frames $P frames 0.7 2 6
X export $P out.mp4 --height 360
X export $P out-cpu.mp4 --height 360 --cpu
X export $P out.mkv --height 360 --codec hevc
X export $P out.mp3
for f in out.mp4 out-cpu.mp4 out.mkv out.mp3; do
  d=$("$probe" -v error -show_entries format=duration -of csv=p=0 "$f" 2>/dev/null || echo 0)
  if awk "BEGIN{exit !($d > 16.8 && $d < 17.2)}"; then echo "ok    $f  $d s  $("$probe" -v error -select_streams v -show_entries stream=codec_name,width,height -of csv=p=0 "$f")"; else echo "FAIL  $f: $d s"; bad=1; fi
done | tee -a "$log"
[ $(grep -c "^FAIL" "$log") = 0 ] || bad=1
exit $bad
