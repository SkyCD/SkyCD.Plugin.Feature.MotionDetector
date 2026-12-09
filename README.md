# SkyCD Motion Detector

Motion Detector adds local cameras, video files, and network streams to SkyCD's **Add To List → Capture** page. It records motion events as images or video, embeds source metadata, and can pause or prune each source independently. Options and capture strings are available in English and Lithuanian.

Each capture folder stores its source and detector configuration. The detector and output settings in Options supply defaults for new folders. SkyCD registers folders on open or resume and revokes their capture tokens on pause or close. Only finalized files enter the catalog.

Install **Motion Detector** from the SkyCD marketplace. New releases provide one package containing Windows x64, Linux x64, and macOS on Apple silicon runtimes. Universal packages require SkyCD 3.0.1 or later with the expanded marketplace package limits (320 MiB download, 640 MiB extracted, 128 MiB per file). Earlier platform-specific packages remain in the feed for older hosts. The package version matches its release tag; the native loader selects the runtime for the current process architecture. Windows ARM64, Linux ARM64, and Intel macOS require further runtime verification before publication. Recording uses bundled libraries and runs in-process.

## Build and test

Use the .NET 10 SDK and a SkyCD checkout that includes the capture UI contracts. The default checkout location is `.host/SkyCD`. Set `SkyCDHostRoot` to use an existing checkout.

```sh
git clone https://github.com/SkyCD/SkyCD.git .host/SkyCD
git -C .host/SkyCD checkout main
dotnet restore --locked-mode
dotnet test -c Release --no-restore
```

Run release-tooling regressions independently on Linux with `dotnet run --project tests/SkyCD.MotionDetector.ReleaseTools.Tests -c Release`. These tests use mock service commands and never publish packages.

The SDK package is restored from the SkyCD GitHub Packages feed. Supply credentials with package read access if the feed requires authentication. The host supplies `SkyCD.SDK` and `SkyCD.UI` at runtime.

See [LICENSE](LICENSE) for the plugin's MIT license and [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) for the extracted code's original notice and bundled dependencies. The [library license index](Licenses/README.md) identifies which dependency each license text covers.

Tagged releases also mirror the verified universal release asset to the SkyCD GitHub Packages NuGet feed. To mirror an existing release without rebuilding or replacing its asset, run **Motion Detector packages** with **Run workflow**, choose the main branch, and set `tag` to the published tag (for example `v3.0.2`). The workflow checks that the tag belongs to main and validates the downloaded package before pushing; an already published package version is skipped on retry only if its downloaded registry bytes match the immutable release asset by SHA-256. Registry read failures and different bytes fail the mirror job.
