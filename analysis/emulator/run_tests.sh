#!/bin/bash
# Runs the firmware tests in Ghidra's emulator. Never touches a real keyboard. Takes about 15 to 20 minutes.
#   bash analysis/emulator/run_tests.sh <scratch folder> [custom|flash|app|sweep ...]      (default: all four)
# Needs Git Bash, Python, the .NET 10 SDK, Ghidra 12 and a JDK 25:  set GHIDRA_HOME and JAVA_HOME first.
# Needs firmware images in the repository's folder (they are not part of it): RT75PRO_official_251211.bin, and
# firmware/RT75PRO_custom_v6.bin from  python firmware/build.py RT75PRO_official_251211.bin.
#   custom  the live colour protocol and the polling rates on the custom firmware, compared with the official one
#   flash   firmware/flash/rt75_flash.py against the emulated keyboard (45 scenarios in 8 emulators)
#   app     the app's Flasher (app/Tools/FlashTest) against the emulated keyboard, the scenarios about flashing
#   sweep   all 256 YUNZII commands: the custom firmware must answer exactly like the official one
W=$(cd "$(dirname "$0")/../.." && pwd); mkdir -p "$1"; S=$(cd "$1" && pwd); shift
[ $# = 0 ] && set -- custom flash app sweep
[ -n "$GHIDRA_HOME" ] && [ -n "$JAVA_HOME" ] || { echo "Set GHIDRA_HOME and JAVA_HOME first."; exit 1; }
for f in RT75PRO_official_251211.bin firmware/RT75PRO_custom_v6.bin; do [ -f "$W/$f" ] || { echo "Missing: $f"; exit 1; }; done
export GHIDRA_HOME JAVA_HOME
cd "$W"; E=analysis/emulator
folder() { rm -rf "$S/$1"; mkdir -p "$S/$1"/{tools,emu,ghidra_out,ghidra_proj,ghidra_home/Roaming,ghidra_home/Local,ghidra_home/Temp}; cp $E/Ry*.java "$S/$1/tools/"; }
ps() { local f=$1 d=$2; shift 2
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$(cygpath -w "$E/$f")" -S "$(cygpath -w "$S/$d")" -W "$(cygpath -w "$W")" "$@"; }

custom() {
  for v in stock direct; do
    folder $v
    python -I $E/usbtest.py make "$(cygpath -w "$S/$v/emu/script.txt")"
    ps rundirect.ps1 $v -Only $v > "$S/$v/emu/run.txt" 2>&1 &
  done; wait
  python -I $E/usbtest.py check "$(cygpath -w "$S/stock/emu/script.txt")" "$(cygpath -w "$S/stock/emu/stock.tsv")" \
    "$(cygpath -w "$S/direct/emu/direct.tsv")" | cut -c1-400 | sed 's/^/custom: /'
}
scenarios() { local name=$1; shift              # name, then what to add to every command line
  for i in 1 2 3 4 5 6 7 8; do
    folder $name$i
    ps runkb.ps1 $name$i > "$S/$name$i/emu/run.txt" 2>&1 &
    python -I $E/test_flash.py "$(cygpath -w "$S/$name$i/emu/port.txt")" $i/8 "$@" > "$S/$name$i/emu/out.txt" 2>&1 &
  done; wait
  cat "$S"/$name[1-8]/emu/out.txt | cut -c1-400 | sort | sed "s/^/$name: /"
}
flash() { scenarios flash; }
app() {
  dotnet build app/Tools/FlashTest -v q --nologo || return
  scenarios app "$(cygpath -w app/Tools/FlashTest/bin/Debug/net10.0-windows/FlashTest.exe)"
}
sweep() {
  folder sweep
  ps runemu.ps1 sweep > "$S/sweep/emu/run.txt" 2>&1
  if [ -s "$S/sweep/emu/stock.tsv" ] && cmp "$S/sweep/emu/stock.tsv" "$S/sweep/emu/patched.tsv"; then echo "sweep: identical"; else echo "sweep: FAILED"; fi
}
for t in "$@"; do $t > "$S/$t.txt" 2>&1 & done; wait
for t in "$@"; do cat "$S/$t.txt"; done
find analysis firmware -name __pycache__ -prune -exec rm -r {} +
