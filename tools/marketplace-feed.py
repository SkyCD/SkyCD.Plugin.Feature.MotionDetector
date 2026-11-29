"""Generate a SkyCD publisher manifest and NuGet registration index from GitHub releases."""

import json
import re
import shutil
import sys
from pathlib import Path

PACKAGE = "SkyCD.Plugin.Feature.MotionDetector"
PROJECT = f"https://github.com/SkyCD/{PACKAGE}"
PLATFORMS = ["win-x64", "win-arm64", "linux-x64", "linux-arm64", "osx-x64", "osx-arm64"]


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, indent=2) + "\n", encoding="utf-8")


def build_feed(pages, output, base_url):
    base_url = base_url.rstrip("/")
    releases = {}
    for page in pages:
        for release in page:
            match = re.fullmatch(r"v([0-9]+\.[0-9]+\.[0-9]+)", release["tag_name"])
            if not match or release["draft"] or release["prerelease"]:
                continue
            assets = {asset["name"]: asset["browser_download_url"] for asset in release["assets"]}
            expected = {f"{match[1]}.{slot}": platform for slot, platform in enumerate(PLATFORMS, 1)}
            if not all(f"{PACKAGE}.{version}.nupkg" in assets for version in expected):
                continue
            for version, platform in expected.items():
                releases[version] = (platform, assets[f"{PACKAGE}.{version}.nupkg"])

    versions = sorted(releases, key=lambda value: tuple(map(int, value.split("."))))[-96:]
    registration = output / "registration" / PACKAGE.lower() / "index.json"
    entries = [
        {"catalogEntry": {"id": PACKAGE, "version": version, "listed": True}, "packageContent": releases[version][1]}
        for version in versions
    ]
    write_json(registration, {"count": 1, "items": [{"count": len(entries), "items": entries}]} if entries else {"count": 0, "items": []})
    write_json(output / "index.json", {
        "version": "3.0.0",
        "resources": [{"@id": f"{base_url}/registration/", "@type": "RegistrationsBaseUrl/3.6.0"}],
    })
    shutil.copyfile(Path("src") / PACKAGE / "Assets" / "icon.ico", output / "icon.ico")
    write_json(output / "plugins.json", {
        "schemaVersion": 1,
        "publisher": "SkyCD",
        "projectUrl": PROJECT,
        "feed": f"{base_url}/index.json",
        "packages": [{
            "id": PACKAGE,
            "displayName": "Motion Detector",
            "summary": "Captures images and video when motion is detected in cameras, files, or network streams.",
            "license": "MIT",
            "projectUrl": PROJECT,
            "icon": "./icon.ico",
            "releases": [
                {"version": version, "minHostVersion": "3.0.0", "platforms": [releases[version][0]]}
                for version in reversed(versions)
            ],
        }],
    })


if __name__ == "__main__":
    release_file, output_path, site_url = sys.argv[1:]
    build_feed(json.loads(Path(release_file).read_text(encoding="utf-8")), Path(output_path), site_url)
