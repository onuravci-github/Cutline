#!/bin/bash
# Builds a project with cutline-cli and exports it in several formats:  test-cli.sh <cutline-cli command> <folder with the test clips> <ffprobe>
# Leaves test.cutline there for the editor's tests.
set -uo pipefail
cli="$1"; dir="$2"; probe="$3"; cd "$dir"; bad=0
C() { $cli "$@" --quiet || { echo "FAIL  $*"; bad=1; }; }
P=test.cutline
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
C frames $P frames 0.7 2 6
C export $P out.mp4 --height 360
C export $P out-cpu.mp4 --height 360 --cpu
C export $P out.mkv --height 360 --codec hevc
C export $P out.mp3
for f in out.mp4 out-cpu.mp4 out.mkv out.mp3; do
  d=$("$probe" -v error -show_entries format=duration -of csv=p=0 "$f" 2>/dev/null || echo 0)
  if awk "BEGIN{exit !($d > 16.8 && $d < 17.2)}"; then echo "ok    $f  $d s  $("$probe" -v error -select_streams v -show_entries stream=codec_name,width,height -of csv=p=0 "$f")"; else echo "FAIL  $f: $d s"; bad=1; fi
done
exit $bad
