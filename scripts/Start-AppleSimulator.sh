#!/usr/bin/env bash
#
# Start-AppleSimulator.sh — boot a simulator for an Apple platform and print its UDID.
# Used by .github/workflows/platform-smoke.yml.
#
# Takes a device from the newest simulator runtime available to the selected Xcode, so the
# workflow does not name an OS version or device model that a runner image update can remove.
# Runners on the same image don't all list the same simulators, so when none is listed one is
# created from the newest runtime.
#
# Usage: Start-AppleSimulator.sh <iOS|tvOS>
#   On iOS an iPhone is preferred. Prints the booted device's UDID on stdout.

set -euo pipefail

platform="$1"
case "$platform" in
  iOS) family="iPhone" ;;
  tvOS) family="" ;;
  *) echo "Unsupported platform: $platform (expected iOS or tvOS)" >&2; exit 2 ;;
esac

# Runtimes newest first by the version simctl reports. A general runtime
# (com.apple.CoreSimulator.SimRuntime.iOS-27-2) ranks above a device-specific one of the same
# version (...iOS-27-2-iPhone19-4), which serves only that device.
runtimes_by_preference='
  [.runtimes[]
    | select(.isAvailable and .platform == $platform)
    | . + {general: (.identifier | test("\\.SimRuntime\\.[A-Za-z]+-[0-9]+(-[0-9]+)*$"))}]
  | sort_by([(.version | split(".") | map(tonumber)), (if .general then 1 else 0 end)])
  | reverse'

simulators=$(xcrun simctl list --json)

device=$(jq -r --arg platform "$platform" --arg family "$family" "
  .devices as \$devices
  | [$runtimes_by_preference[]
    | (\$devices[.identifier] // [])[]
    | select(.isAvailable and (\$family == \"\" or (.name | startswith(\$family))))
    | .udid]
  | first // empty" <<< "$simulators")

if [[ -z "$device" ]]; then
  runtime=$(jq -ec --arg platform "$platform" "
    $runtimes_by_preference | first
    // error(\"No \(\$platform) simulator runtime is available\")" <<< "$simulators")
  runtime_id=$(jq -er '.identifier' <<< "$runtime")
  device_type=$(jq -er --arg family "$family" '
    [.supportedDeviceTypes[] | select($family == "" or .productFamily == $family)] | first | .identifier
    // error("The runtime supports no \($family) device type")' <<< "$runtime")
  echo "No $platform simulator is listed; creating one ($device_type, $runtime_id)" >&2
  device=$(xcrun simctl create "TUnit $platform smoke" "$device_type" "$runtime_id")
fi

xcrun simctl list devices --json | jq -r --arg udid "$device" \
  '.devices | to_entries[] | .key as $runtime | .value[] | select(.udid == $udid) | "Booting \(.name) on \($runtime)"' >&2
xcrun simctl boot "$device" >&2
echo "$device"
