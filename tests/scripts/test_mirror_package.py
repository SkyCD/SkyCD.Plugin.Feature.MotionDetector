"""Exercise the mirror boundary with fake services and the real payload validator.

Run from any directory: python3 tests/scripts/test_mirror_package.py
No GitHub credentials or publishing operations are used.
"""

import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
import zipfile


REPOSITORY = Path(__file__).resolve().parents[2]
PACKAGE_ID = "SkyCD.Plugin.Feature.MotionDetector"
ASSET_NAME = f"{PACKAGE_ID}.3.0.2.nupkg"

# Only external services and publishing are substituted. The dotnet run command
# executes the repository's actual universal package validator.
FAKE_COMMANDS = {
    "git": '''#!/usr/bin/env python3
import os, sys
if sys.argv[1] == 'fetch':
    assert '+refs/tags/v3.0.2:refs/tags/v3.0.2' in sys.argv
elif sys.argv[1] == 'merge-base':
    assert sys.argv[2:] == ['--is-ancestor', 'v3.0.2^{commit}', 'origin/main']
    if os.environ.get('BAD_ANCESTOR'): sys.exit(1)
else: sys.exit(2)
''',
    "gh": '''#!/usr/bin/env python3
import json, os, shutil, sys
assert sys.argv[1] == 'release'
assert sys.argv[3] == 'v3.0.2'
assert sys.argv[sys.argv.index('--repo') + 1] == 'SkyCD/SkyCD.Plugin.Feature.MotionDetector'
if sys.argv[2] == 'view':
    print(json.dumps({'tagName': 'v3.0.2', 'isDraft': bool(os.environ.get('DRAFT')),
                     'isPrerelease': bool(os.environ.get('PRERELEASE'))}))
elif sys.argv[2] == 'download':
    asset = 'SkyCD.Plugin.Feature.MotionDetector.3.0.2.nupkg'
    assert sys.argv[sys.argv.index('--pattern') + 1] == asset
    shutil.copyfile(os.environ['FIXTURE'], sys.argv[sys.argv.index('--dir') + 1] + '/' + asset)
else: sys.exit(2)
''',
    "curl": '''#!/usr/bin/env python3
import json, os, shutil, sys
assert '--location' in sys.argv and '--location-trusted' not in sys.argv
assert sys.argv[sys.argv.index('--user') + 1] == 'test-actor:test-token'
assert sys.argv[sys.argv.index('--proto-redir') + 1] == '=https'
if os.environ.get('REGISTRY_UNREADABLE'):
    print('Registry content unavailable', file=sys.stderr)
    sys.exit(22)
output = sys.argv[sys.argv.index('--output') + 1]
url = sys.argv[-1]
if url == 'https://nuget.pkg.github.com/SkyCD/index.json':
    root = 'https://nuget.pkg.github.com/SkyCD/download/'
    if os.environ.get('UNTRUSTED_RESOURCE'): root = 'https://untrusted.example/'
    with open(output, 'w') as destination:
        json.dump({'resources': [{'@type': 'PackageBaseAddress/3.0.0', '@id': root}]}, destination)
else:
    assert url == ('https://nuget.pkg.github.com/SkyCD/download/'
                   'skycd.plugin.feature.motiondetector/3.0.2/skycd.plugin.feature.motiondetector.3.0.2.nupkg')
    shutil.copyfile(os.environ['FIXTURE'], output)
    if os.environ.get('REGISTRY_MISMATCH'):
        with open(output, 'ab') as destination: destination.write(b'different-registry-bytes')
''',
    "dotnet": '''#!/usr/bin/env python3
import hashlib, json, os, subprocess, sys
if sys.argv[1:3] == ['nuget', 'push']:
    assert '--skip-duplicate' in sys.argv
    assert sys.argv[sys.argv.index('--source') + 1] == 'https://nuget.pkg.github.com/SkyCD/index.json'
    assert sys.argv[sys.argv.index('--api-key') + 1] == 'test-token'
    digest = hashlib.sha256(open(sys.argv[3], 'rb').read()).hexdigest()
    with open(os.environ['PUSH_LOG'], 'a') as log:
        log.write(json.dumps({'sha256': digest}) + '\\n')
else:
    assert sys.argv[1] == 'run'
    sys.exit(subprocess.call([os.environ['REAL_DOTNET'], *sys.argv[1:]]))
''',
}


class MirrorPackageTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = Path(self.temporary.name)
        self.asset = self.root / ASSET_NAME
        self.push_log = self.root / "pushed.jsonl"
        commands = self.root / "bin"
        commands.mkdir()
        for name, body in FAKE_COMMANDS.items():
            command = commands / name
            command.write_text(body)
            command.chmod(0o755)
        self.environment = {
            key: value for key, value in os.environ.items()
            if key not in ("BAD_ANCESTOR", "DRAFT", "PRERELEASE", "REGISTRY_UNREADABLE", "REGISTRY_MISMATCH", "UNTRUSTED_RESOURCE")
        }
        self.environment.update({
            "PATH": str(commands) + os.pathsep + os.environ["PATH"],
            "GH_TOKEN": "test-token",
            "GITHUB_ACTOR": "test-actor",
            "GITHUB_REPOSITORY": "SkyCD/SkyCD.Plugin.Feature.MotionDetector",
            "FIXTURE": str(self.asset),
            "PUSH_LOG": str(self.push_log),
            "REAL_DOTNET": shutil.which("dotnet") or "dotnet",
        })
        self.write_package()

    def write_package(self, version="3.0.2", include_backend=True):
        required = [
            PACKAGE_ID + ".dll", PACKAGE_ID + ".deps.json", "OpenCvSharp.dll",
            "FlashCap.dll", "FlashCap.Core.dll", "SharpAvi.dll", "Magick.NET.Core.dll",
            "FFmpeg.AutoGen.Abstractions.dll", "FFmpeg.AutoGen.Bindings.DynamicallyLoaded.dll",
        ]
        with zipfile.ZipFile(self.asset, "w") as package:
            package.writestr("plugin.nuspec", '<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">'
                             f"<metadata><id>{PACKAGE_ID}</id><version>{version}</version></metadata></package>")
            for name in required:
                package.writestr("lib/net10.0/" + name, b"fixture")
            for runtime, native in [("win-x64", "OpenCvSharpExtern.dll"),
                                    ("linux-x64", "libOpenCvSharpExtern.so"),
                                    ("osx-arm64", "libOpenCvSharpExtern.dylib")]:
                prefix = f"lib/net10.0/runtimes/{runtime}/native/"
                package.writestr(prefix + native, b"fixture")
                for index in range(5):
                    package.writestr(prefix + f"mp4-codecs/library{index}", b"fixture")
                if runtime == "win-x64" and include_backend:
                    package.writestr(prefix + "opencv_videoio_ffmpeg4130_64.dll", b"fixture")

    def mirror(self, tag="v3.0.2", **environment):
        return subprocess.run(
            ["bash", "tools/scripts/mirror-package.sh", tag], cwd=REPOSITORY,
            env=self.environment | environment, capture_output=True, text=True, timeout=120,
        )

    def assert_rejected(self, result, reason):
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn(reason, result.stderr)
        self.assertFalse(self.push_log.exists(), "Rejected packages must never reach NuGet push")

    def test_publishes_exact_downloaded_bytes(self):
        result = self.mirror()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        pushes = [json.loads(line) for line in self.push_log.read_text().splitlines()]
        self.assertEqual(pushes, [{"sha256": hashlib.sha256(self.asset.read_bytes()).hexdigest()}])

    def test_retry_uses_duplicate_safe_push_and_preserves_bytes(self):
        # The fake push checks --skip-duplicate on both attempts. GitHub's HTTP
        # duplicate handling belongs to NuGet; both attempts verify registry bytes.
        for _ in range(2):
            result = self.mirror()
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        pushes = self.push_log.read_text().splitlines()
        self.assertEqual(len(pushes), 2)
        self.assertEqual(pushes[0], pushes[1])

    def test_duplicate_with_different_registry_bytes_fails_closed(self):
        result = self.mirror(REGISTRY_MISMATCH="1")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("Registry package bytes differ", result.stderr)
        self.assertTrue(self.push_log.exists())
        self.assertNotIn("test-token", result.stdout + result.stderr)

    def test_unreadable_registry_content_fails_closed(self):
        result = self.mirror(REGISTRY_UNREADABLE="1")
        self.assertNotEqual(result.returncode, 0)
        self.assertNotIn("test-token", result.stdout + result.stderr)

    def test_untrusted_registry_resource_fails_closed(self):
        result = self.mirror(UNTRUSTED_RESOURCE="1")
        self.assertNotEqual(result.returncode, 0)
        self.assertIn("not a trusted HTTPS endpoint", result.stderr)
        self.assertNotIn("test-token", result.stdout + result.stderr)

    def test_rejects_invalid_tag(self):
        for tag in ["v3.0.2;bad", "v3.00.2", "v2.0.2", "v3.0.2-preview"]:
            with self.subTest(tag=tag):
                self.assert_rejected(self.mirror(tag), "Expected a canonical")

    def test_rejects_tag_outside_main(self):
        result = self.mirror(BAD_ANCESTOR="1")
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(self.push_log.exists())

    def test_rejects_draft_release(self):
        self.assert_rejected(self.mirror(DRAFT="1"), "Only a published stable release")

    def test_rejects_prerelease(self):
        self.assert_rejected(self.mirror(PRERELEASE="1"), "Only a published stable release")

    def test_rejects_mismatched_package_version(self):
        self.write_package(version="3.0.1")
        self.assert_rejected(self.mirror(), "identity does not match")

    def test_rejects_invalid_universal_payload(self):
        self.write_package(include_backend=False)
        self.assert_rejected(self.mirror(), "Missing Windows OpenCV video backend")


if __name__ == "__main__":
    unittest.main(verbosity=2)
