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
content_url=$(python3 - "$workspace/index.json" "$package_id" "$version" <<'PY'
import json, sys
from urllib.parse import urlsplit
with open(sys.argv[1]) as source:
    index = json.load(source)
resources = [resource['@id'] for resource in index.get('resources', [])
             if resource.get('@type') == 'PackageBaseAddress/3.0.0']
if len(resources) != 1:
    raise SystemExit('Registry must expose exactly one NuGet package-content resource.')
root = resources[0]
uri = urlsplit(root)
if (uri.scheme != 'https' or uri.hostname != 'nuget.pkg.github.com'
        or uri.username or uri.password or uri.port not in (None, 443)
        or uri.query or uri.fragment):
    raise SystemExit('Registry package-content resource is not a trusted HTTPS endpoint.')
package_id, version = sys.argv[2].lower(), sys.argv[3].lower()
print(f'{root.rstrip("/")}/{package_id}/{version}/{package_id}.{version}.nupkg')
PY
)
fetch "$content_url" "$workspace/registry.nupkg"
python3 - "$package" "$workspace/registry.nupkg" <<'PY'
import hashlib, sys

def digest(path):
    with open(path, 'rb') as source:
        return hashlib.file_digest(source, 'sha256').digest()

if digest(sys.argv[1]) != digest(sys.argv[2]):
    raise SystemExit('Registry package bytes differ from the immutable release asset; refusing success.')
print('Registry package SHA-256 matches the immutable release asset.')
PY
