# SkyCD Motion Detector

Motion Detector adds local cameras, video files, and network streams to SkyCD's **Add To List → Capture** page. It records motion events as images or video, embeds source metadata, and can pause or prune each source independently. Options and capture strings are available in English and Lithuanian.

Install **Motion Detector** from the SkyCD marketplace. The 3.x releases provide packages for Windows x64, Linux x64, and macOS on Intel and Apple silicon. The Windows and Linux ARM64 builds need runtime fixes before they can be published. Recording uses bundled libraries and runs in-process.

## Build and test

Use the .NET 10 SDK and a SkyCD checkout that includes the capture UI contracts. The default checkout location is `.host/SkyCD`. Set `SkyCDHostRoot` to use an existing checkout.

```sh
git clone https://github.com/SkyCD/SkyCD.git .host/SkyCD
git -C .host/SkyCD checkout ef55130e6
dotnet restore --locked-mode
dotnet test -c Release --no-restore
```

The SDK package is restored from the SkyCD GitHub Packages feed. Supply credentials with package read access if the feed requires authentication. The host supplies `SkyCD.SDK` and `SkyCD.UI` at runtime.

The original VB implementation is preserved under [legacy](legacy). See [LICENSE](LICENSE) for the plugin's MIT license, [UPSTREAM-LICENSE](UPSTREAM-LICENSE) for the extracted code's original notice, and [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) for bundled dependencies. The [library license index](Licenses/README.md) identifies which dependency each license text covers.
