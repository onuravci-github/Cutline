#!/bin/bash
# Runs a command with a time limit and writes its output to a file as well (macOS has no "timeout"):
#   limit.sh <seconds> <log file> <command…>
# If the limit is reached it prints the command, what its programs are doing (macOS's "sample"), ends them and returns 124.
sec=$1; log=$2; shift 2
mkdir -p "$(dirname "$log")"; echo "[$(date +%T)] $*" >> "$log"
"$@" > >(tee -a "$log") 2>&1 < /dev/null &
p=$!; end=$((SECONDS + sec))
while kill -0 $p 2>/dev/null; do
  if [ $SECONDS -ge $end ]; then
    {
      echo "TOO LONG  after $sec s: $*"
      uptime
      if command -v sample >/dev/null; then
        vm_stat | head -4
        ps -axo pid,ppid,stat,etime,time,rss,command | grep -iE "PID|cutline|ffmpeg|ffprobe" | grep -vE "grep|limit.sh" | cut -c1-300
        for q in $p $(pgrep -P $p); do sample $q 2 -mayDie 2>&1 | head -150; done
      fi
    } 2>&1 | tee -a "$log"
    pkill -9 -P $p 2>/dev/null; kill -9 $p 2>/dev/null; wait $p 2>/dev/null
    exit 124
  fi
  sleep 0.2
done
wait $p; code=$?
[ $code = 0 ] || echo "[$(date +%T)] exit code $code: $*" | tee -a "$log"
exit $code
