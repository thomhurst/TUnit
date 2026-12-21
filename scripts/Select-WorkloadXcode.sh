#!/usr/bin/env bash
#
# Select-WorkloadXcode.sh — select the Xcode that the installed .NET Apple workloads require.
# Used by .github/workflows/platform-smoke.yml.
#
# The .NET for iOS, tvOS and Mac Catalyst SDKs refuse to build unless the selected Xcode has
# the major.minor version they were built against (RecommendedXcodeVersion, error E0191). The
# workloads are unpinned and move with .NET servicing releases, so the required Xcode is read
# from them on every run instead of being hardcoded in the workflow.
#
# Usage: Select-WorkloadXcode.sh [--dry-run]
#   --dry-run  print the Xcode that would be selected, without running xcode-select.
# Environment:
#   XCODE_SEARCH_DIR  where to look for Xcode_*.app bundles (default /Applications).

set -euo pipefail

dry_run=false
if [[ "${1:-}" == "--dry-run" ]]; then
  dry_run=true
fi

search_dir="${XCODE_SEARCH_DIR:-/Applications}"
project="tests/TUnit.PlatformSmoke"

required=""
for platform in iOS tvOS MacCatalyst; do
  if ! output=$(SmokePlatform="$platform" dotnet msbuild "$project" -getProperty:RecommendedXcodeVersion 2>&1); then
    echo "::error::Could not evaluate $project for $platform to read the workload's required Xcode version:" >&2
    echo "$output" >&2
    exit 1
  fi
  version=$(tr -d '[:space:]' <<< "$output")
  if [[ ! "$version" =~ ^[0-9]+\.[0-9]+ ]]; then
    echo "::error::The $platform workload reported no usable RecommendedXcodeVersion (got '$output'). Is the $platform workload installed?" >&2
    exit 1
  fi
  major_minor=$(cut -d. -f1-2 <<< "$version")
  echo "$platform workload requires Xcode $major_minor"
  if [[ -z "$required" ]]; then
    required="$major_minor"
  elif [[ "$required" != "$major_minor" ]]; then
    echo "::error::The Apple workloads require different Xcode versions ($required and $major_minor for $platform), so no single Xcode can build them all." >&2
    exit 1
  fi
done

# A runner image lists the same Xcode under several names (for example Xcode_27.3.app as a link
# to Xcode_27.3_Release_Candidate.app), so match on the version each bundle reports. Prefer a
# final release to a beta or release candidate of the same version, going by the name of the
# bundle a link points to: the link's own name does not say that it is a prerelease.
selected=""
installed=()
shopt -s nullglob
for app in "$search_dir"/Xcode*.app; do
  plist="$app/Contents/version.plist"
  [[ -f "$plist" ]] || continue
  app_version=$(/usr/libexec/PlistBuddy -c "Print :CFBundleShortVersionString" "$plist" 2>/dev/null) || continue
  installed+=("$(basename "$app") ($app_version)")
  if [[ "$(cut -d. -f1-2 <<< "$app_version")" != "$required" ]]; then
    continue
  fi
  bundle=$(basename "$(cd -P "$app" && pwd)")
  if [[ "$bundle" =~ [Bb]eta|Release_Candidate|RC ]]; then
    [[ -n "$selected" ]] || selected="$app"
  else
    selected="$app"
    break
  fi
done

if [[ -z "$selected" ]]; then
  echo "::error::The Apple workloads require Xcode $required, which this runner image does not have. Installed: ${installed[*]:-none}. Move the job's runs-on to an image that has Xcode $required." >&2
  exit 1
fi

echo "Selecting $selected for Xcode $required"
if [[ "$dry_run" == false ]]; then
  sudo xcode-select --switch "$selected"
  xcodebuild -version
fi
