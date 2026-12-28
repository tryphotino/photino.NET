#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
rid=iossimulator-arm64
if [[ $(uname -m) == x86_64 ]]; then rid=iossimulator-x64; fi
dotnet build iOSHelloWorld.csproj -r "$rid" -c Debug
device=$(xcrun simctl list devices available -j | python3 -c '
import json,sys
print(next(d["udid"] for runtime, devices in json.load(sys.stdin)["devices"].items()
           if ".iOS-" in runtime for d in devices if d["name"].startswith("iPhone")))')
xcrun simctl bootstatus "$device" -b
xcrun simctl install "$device" "bin/Debug/net10.0-ios/$rid/iOSHelloWorld.app"
log=$(mktemp)
SIMCTL_CHILD_PHOTINO_SMOKE=1 xcrun simctl launch --console "$device" org.tryphotino.ioshello > "$log" 2>&1 &
trap 'cat "$log"; xcrun simctl terminate "$device" org.tryphotino.ioshello || true' EXIT
for i in {1..90}; do
  if grep -q PHOTINO_FAIL "$log"; then exit 1; fi
  if grep -q PHOTINO_PASS "$log"; then exit 0; fi
  sleep 1
done
exit 1
