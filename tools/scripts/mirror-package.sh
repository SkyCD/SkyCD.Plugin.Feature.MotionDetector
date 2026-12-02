#!/usr/bin/env bash
# Mirror the canonical release asset; never rebuild, repack, or overwrite it.
set -euo pipefail

tag=${1:?Usage: mirror-package.sh v3.MINOR.PATCH}
if [[ ! "$tag" =~ ^v3\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]]; then
  echo 'Expected a canonical v3.MINOR.PATCH release tag.' >&2
  exit 1
fi
: "${GITHUB_REPOSITORY:?GITHUB_REPOSITORY is required}"
: "${GH_TOKEN:?GH_TOKEN is required}"
version=${tag#v}
package_id=SkyCD.Plugin.Feature.MotionDetector
asset="$package_id.$version.nupkg"
workspace=$(mktemp -d)
trap 'rm -rf "$workspace"' EXIT

# Check the remote tag rather than the workflow_dispatch checkout's HEAD.
git fetch --no-tags origin "+refs/heads/main:refs/remotes/origin/main" "+refs/tags/$tag:refs/tags/$tag"
git merge-base --is-ancestor "$tag^{commit}" origin/main

gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json tagName,isDraft,isPrerelease > "$workspace/release.json"
python3 - "$workspace/release.json" "$tag" <<'PY'
import json, sys
with open(sys.argv[1]) as source:
    release = json.load(source)
if release['tagName'] != sys.argv[2] or release['isDraft'] or release['isPrerelease']:
    raise SystemExit('Only a published stable release with the exact requested tag may be mirrored.')
PY
gh release download "$tag" --repo "$GITHUB_REPOSITORY" --pattern "$asset" --dir "$workspace"

# Validate identity as well as payload layout before exposing the package to NuGet clients.
python3 - "$workspace/$asset" "$package_id" "$version" <<'PY'
import sys, zipfile, xml.etree.ElementTree as ET
with zipfile.ZipFile(sys.argv[1]) as package:
    manifests = [entry for entry in package.namelist() if entry.endswith('.nuspec')]
    if len(manifests) != 1:
        raise SystemExit('Expected exactly one NuGet manifest.')
    root = ET.fromstring(package.read(manifests[0]))
    metadata = next((node for node in root if node.tag.rsplit('}', 1)[-1] == 'metadata'), None)
    values = {} if metadata is None else {node.tag.rsplit('}', 1)[-1]: node.text for node in metadata}
    if values.get('id') != sys.argv[2] or values.get('version') != sys.argv[3]:
        raise SystemExit('Release package identity does not match the requested tag.')
PY
dotnet run --project tools/SkyCD.MotionDetector.CheckPackage -c Release -- "$workspace/$asset" all
# HTTP 409 is safe only when the registry serves the same bytes. Verify after
# every push, including duplicate skips, so conflicts and unreadable content fail closed.
dotnet nuget push "$workspace/$asset" \
  --source "https://nuget.pkg.github.com/${GITHUB_REPOSITORY%%/*}/index.json" \
  --api-key "$GH_TOKEN" --skip-duplicate

bash tools/scripts/verify-registry-package.sh "$workspace/$asset" "${GITHUB_REPOSITORY%%/*}" "$package_id" "$version"
