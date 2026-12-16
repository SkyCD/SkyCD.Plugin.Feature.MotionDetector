#!/usr/bin/env bash
# Mirror the canonical release asset; never rebuild, repack, or overwrite it.
set -euo pipefail

tag=${1:?Usage: mirror-package.sh v3.MINOR.PATCH[-alpha.N]}
if [[ ! "$tag" =~ ^v3\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-alpha\.(0|[1-9][0-9]*))?$ ]]; then
  echo 'Expected a canonical v3.MINOR.PATCH or v3.MINOR.PATCH-alpha.N release tag.' >&2
  exit 1
fi
: "${GITHUB_REPOSITORY:?GITHUB_REPOSITORY is required}"
: "${GH_TOKEN:?GH_TOKEN is required}"
: "${VALIDATED_PACKAGE_SHA256:?The host validation digest is required}"
version=${tag#v}
package_id=SkyCD.Plugin.Feature.MotionDetector
asset="$package_id.$version.nupkg"
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT

# Check the remote tag rather than the workflow_dispatch checkout's HEAD.
git fetch --no-tags origin "+refs/heads/main:refs/remotes/origin/main" "+refs/tags/$tag:refs/tags/$tag"
git merge-base --is-ancestor "$tag^{commit}" origin/main

gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json tagName,isDraft,isPrerelease > "$workspace/release.json"
dotnet run --project tools/SkyCD.MotionDetector.CheckPackage -c Release -- --release "$workspace/release.json" "$tag"
gh release download "$tag" --repo "$GITHUB_REPOSITORY" --pattern "$asset" --dir "$workspace"

actual_sha256=$(sha256sum "$workspace/$asset")
if [[ "${actual_sha256%% *}" != "$VALIDATED_PACKAGE_SHA256" ]]; then
  echo 'The published asset differs from the package tested on the host.' >&2
  exit 1
fi

# Validate identity as well as payload layout before exposing the package to NuGet clients.
dotnet run --project tools/SkyCD.MotionDetector.CheckPackage -c Release --no-build -- --identity "$workspace/$asset" "$package_id" "$version"
dotnet run --project tools/SkyCD.MotionDetector.CheckPackage -c Release --no-build -- "$workspace/$asset" all
# HTTP 409 is safe only when the registry serves the same bytes. Verify after
# every push, including duplicate skips, so conflicts and unreadable content fail closed.
dotnet nuget push "$workspace/$asset" \
  --source "https://nuget.pkg.github.com/${GITHUB_REPOSITORY%%/*}/index.json" \
  --api-key "$GH_TOKEN" --skip-duplicate

bash tools/scripts/verify-registry-package.sh "$workspace/$asset" "${GITHUB_REPOSITORY%%/*}" "$package_id" "$version"
