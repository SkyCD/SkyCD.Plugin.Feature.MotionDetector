#!/usr/bin/env bash
# NuGet PackageBaseAddress discovery follows the official v3 package-content API.
# Never print credentials or registry response bodies (which may contain signed URLs).
set -euo pipefail

package=${1:?Usage: verify-registry-package.sh package.nupkg owner package-id version}
owner=${2:?owner is required}
package_id=${3:?package-id is required}
version=${4:?version is required}
: "${GH_TOKEN:?GH_TOKEN is required}"
: "${GITHUB_ACTOR:?GITHUB_ACTOR is required}"
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT

fetch() {
  # curl strips HTTP authentication on cross-host redirects. Retry eventual
  # consistency errors after a successful push, but fail closed if unreadable.
  curl --silent --show-error --fail --location --proto '=https' --proto-redir '=https' \
    --retry 4 --retry-delay 2 --retry-all-errors \
    --user "$GITHUB_ACTOR:$GH_TOKEN" --output "$2" "$1"
}
fetch "https://nuget.pkg.github.com/$owner/index.json" "$workspace/index.json"
content_url=$(dotnet run --project tools/SkyCD.MotionDetector.CheckPackage -c Release --no-build -- --registry-url "$workspace/index.json" "$package_id" "$version")
fetch "$content_url" "$workspace/registry.nupkg"
dotnet run --project tools/SkyCD.MotionDetector.CheckPackage -c Release --no-build -- --hash "$package" "$workspace/registry.nupkg"
