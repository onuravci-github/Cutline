#!/bin/bash
# Generated clips for the tests (never real videos):  make-test-clips.sh <ffmpeg> <folder>
set -euo pipefail
ff="$1"; mkdir -p "$2"; cd "$2"
clip() { "$ff" -y -loglevel error -f lavfi -i "$2" -f lavfi -i "sine=f=$3:r=48000" -t $4 -c:v libx264 -preset veryfast -crf 26 -pix_fmt yuv420p -g 30 -c:a aac -b:a 96k "$1"; }
clip a.mp4 "testsrc2=s=1280x720:r=30" 440 6
clip b.mp4 "testsrc=s=1280x720:r=30" 660 8
clip tall.mp4 "testsrc2=s=720x1280:r=30" 880 4
"$ff" -y -loglevel error -f lavfi -i "aevalsrc='0.4*sin(2*PI*220*t)*(0.5+0.5*sin(4*PI*t))':s=44100" -t 20 -c:a libmp3lame song.mp3
"$ff" -y -loglevel error -f lavfi -i "gradients=s=800x600:c0=red:c1=blue" -frames:v 1 -update 1 pic.png
