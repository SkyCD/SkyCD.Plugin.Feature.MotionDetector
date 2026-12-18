[![License](https://img.shields.io/github/license/SkyCD/SkyCD.Plugin.Feature.MotionDetector?style=flat-square)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/SkyCD/SkyCD.Plugin.Feature.MotionDetector?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.Feature.MotionDetector/releases)
[![Build status](https://img.shields.io/github/actions/workflow/status/SkyCD/SkyCD.Plugin.Feature.MotionDetector/plugin.yml?branch=main&style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.Feature.MotionDetector/actions/workflows/plugin.yml?branch=main)
[![Downloads](https://img.shields.io/github/downloads/SkyCD/SkyCD.Plugin.Feature.MotionDetector/total?style=flat-square)](https://github.com/SkyCD/SkyCD.Plugin.Feature.MotionDetector/releases)
[![SkyCD v3.0+](https://img.shields.io/badge/SkyCD-v3.0%2B-blue?style=flat-square)](https://github.com/SkyCD/SkyCD/releases)

# Motion Detector

Motion Detector watches a camera, a video file, or a network stream and saves a picture or a
video clip whenever something moves. You point it at one source, choose a folder for the
captures, and SkyCD adds every finished file to your catalog as it arrives. Eleven detection
algorithms are built in, from a cheap pixel comparison that suits a busy machine to object
detection that fires only when a person or a vehicle appears. Interface strings ship in English
and Lithuanian and follow the SkyCD language setting.

![Motion detector settings page showing the detector list, output type, file format and storage limit](.github/images/SkyCD.Plugin.Feature.MotionDetector-options.png)

## Installation

### From the SkyCD marketplace (recommended)

1. Open SkyCD and go to **Options → Plugins**.
2. Search for "Motion Detector" in the marketplace and choose **Install**.
3. SkyCD activates the plugin; restart is not required.

### Manual installation

1. Download the latest `SkyCD.Plugin.Feature.MotionDetector.<version>.nupkg` from the
   [releases page](https://github.com/SkyCD/SkyCD.Plugin.Feature.MotionDetector/releases).
2. A `.nupkg` file is a ZIP archive: extract it and copy the plugin files into a new folder
   under your SkyCD plugin folder (set under **Options → Plugins → Plugin folder**).
3. In **Options → Plugins**, rescan the plugin folder if SkyCD does not pick the plugin up.

Releases ship one universal package holding the Windows x64, Linux x64 and macOS on Apple
silicon runtimes; the native loader picks the runtime for the current process architecture.
Universal packages need SkyCD 3.0.1 or later with the expanded marketplace package limits
(320 MiB download, 640 MiB extracted, 128 MiB per file). Earlier platform-specific packages
remain in the feed for older hosts. Windows ARM64, Linux ARM64 and Intel macOS need further
runtime verification before publication. Tagged releases also mirror the verified package to the
SkyCD GitHub Packages NuGet feed.

## Usage

Open a catalog first. Motion sources need one to store their configuration.

1. Choose **Add** (F2) on the main toolbar to open **Add To List**, then pick **Capture**.
2. Type a **Name** for the source, for example `Front door`.
3. When more than one capture plugin is enabled, choose **Motion detector** in the **Plugin** list.
4. Pick a **Source type**:
   - **Local device**: choose a camera from the device list.
   - **File**: browse to a video file on disk.
   - **Stream URL**: paste an absolute address, or open the example list for a ready-made test stream.
5. Press **Preview** to check that the source delivers frames. The button turns into **Stop preview**,
   and the annotated frame shows what the selected detector considers motion.
6. Set the **Destination folder** for the captures. Captured frames are written here and added to
   the catalog as they arrive.
7. Save. SkyCD registers the source and starts watching it while the catalog stays open; pausing or
   closing the catalog stops it.

Captured files carry the source and detector settings of the folder that produced them, and each
source keeps its own storage limit. Only finalized files enter the catalog.

## Configuration

Open **Options → Plugins → Motion detector**. The page needs an open catalog; without one it
reports that the settings are unavailable.

| Setting | What it does |
| --- | --- |
| **Output type** | **Image** saves one file per event, **Video** writes a clip. |
| **File format** | JPEG, WEBP, TIFF or PNG for images; AVI or MP4 for video. Default: JPEG. |
| **Draw detected regions on output** | Marks the detected motion on every saved image or clip. Default: off. |
| **Storage limit per source (GB)** | Oldest captures are pruned once a source passes this size. Default: 10. |
| **Detector** | The algorithm every motion source uses. Changing it restarts running sources. |
| **Parameters** | Sliders for the selected detector's thresholds. |

Detectors fall into three groups:

- **Background subtraction**: frame difference, running average, MOG2 and KNN. Tune the pixel
  threshold, the changed-area percentage and, for the adaptive models, the learning rate and history.
- **Flow and shape**: Farnebäck optical flow, edge change ratio, perceptual difference, blob
  tracking and silhouette analysis.
- **Object detection**: NanoDet-based object tracking, and person-or-vehicle detection that
  captures only when a person or vehicle is visible. Both take a minimum confidence percentage.

**Perceptual difference** is the cheapest option for low-CPU cameras; **MOG2** and **KNN** are the
most reliable for a steady camera.

Saving the page restarts every running motion source so the new detector takes effect immediately.

## License

[MIT](LICENSE). Bundled dependencies retain their own licenses:

- [DevEnvy.FFmpeg.Binaries.LGPL](third-party-licenses/DevEnvy.FFmpeg.Binaries.LGPL) (LGPL-2.1-or-later)
- [FFmpeg.AutoGen](third-party-licenses/FFmpeg.AutoGen) (MIT)
- [FlashCap](third-party-licenses/FlashCap) (Apache-2.0)
- [Joshooaj.FFmpeg.LGPL.linux-arm64](third-party-licenses/Joshooaj.FFmpeg.LGPL.linux-arm64) (LGPL-3.0-only)
- [Joshooaj.FFmpeg.LGPL.linux-x64](third-party-licenses/Joshooaj.FFmpeg.LGPL.linux-x64) (LGPL-3.0-only)
- [Joshooaj.FFmpeg.LGPL.win-arm64](third-party-licenses/Joshooaj.FFmpeg.LGPL.win-arm64) (LGPL-3.0-only)
- [Joshooaj.FFmpeg.LGPL.win-x64](third-party-licenses/Joshooaj.FFmpeg.LGPL.win-x64) (LGPL-3.0-only)
- [Magick.NET.Core](third-party-licenses/Magick.NET.Core) (Apache-2.0)
- [NanoDet](third-party-licenses/NanoDet) (Apache-2.0)
- [OpenCV](third-party-licenses/OpenCV) (Apache-2.0)
- [OpenCvSharp4](third-party-licenses/OpenCvSharp4) (Apache-2.0)
- [OpenCvSharp4.official.runtime.linux-x64](third-party-licenses/OpenCvSharp4.official.runtime.linux-x64) (Apache-2.0, LGPL-2.1 for the bundled FFmpeg video I/O backend)
- [OpenCvSharp4.runtime.linux-arm64](third-party-licenses/OpenCvSharp4.runtime.linux-arm64) (Apache-2.0, LGPL-2.1 for the bundled FFmpeg video I/O backend)
- [OpenCvSharp4.runtime.osx.arm64](third-party-licenses/OpenCvSharp4.runtime.osx.arm64) (Apache-2.0, LGPL-2.1 for the bundled FFmpeg video I/O backend)
- [OpenCvSharp4.runtime.osx.x64](third-party-licenses/OpenCvSharp4.runtime.osx.x64) (Apache-2.0, LGPL-2.1 for the bundled FFmpeg video I/O backend)
- [OpenCvSharp4.runtime.win](third-party-licenses/OpenCvSharp4.runtime.win) (Apache-2.0, LGPL-2.1 for the bundled FFmpeg video I/O backend)
- [OpenCvSharp4.runtime.win-arm64](third-party-licenses/OpenCvSharp4.runtime.win-arm64) (Apache-2.0, LGPL-2.1 for the bundled FFmpeg video I/O backend)
- [SharpAvi](third-party-licenses/SharpAvi) (MIT)

Each directory holds that dependency's license text and a `NOTICE.txt` with the copyright line,
the upstream link and, for the LGPL libraries, the corresponding-source position.

Code extracted from SkyCD v2 keeps its original MekDrop notice in [LEGACY-NOTICES.txt](LEGACY-NOTICES.txt).

The public road camera directory is fetched at runtime from Statens vegvesen (Norwegian Public Roads
Administration) under the Norwegian Licence for Open Government Data (NLOD):
<https://dataut.vegvesen.no/en/dataset/webkamera> and <https://data.norge.no/nlod/en/2.0>. SkyCD
filters the directory to entries with public HLS video URLs and displays them by camera name.

## Contributing

- Report bugs and request features through [GitHub Issues](https://github.com/SkyCD/SkyCD.Plugin.Feature.MotionDetector/issues).
- To fix a bug or add a feature, fork the repository and open a pull request against `main`.
- Development setup: the current .NET SDK; check out [SkyCD](https://github.com/SkyCD/SkyCD) at `main`
  under `.host/SkyCD` (or point the MSBuild property `SkyCDHostRoot` at that checkout);
  restore requires access to the SkyCD GitHub Packages feed.
- Build and test: `dotnet build SkyCD.Plugin.Feature.MotionDetector.slnx -c Release` and `dotnet test SkyCD.Plugin.Feature.MotionDetector.slnx -c Release --no-build`.
  Add `--locked-mode` to restore against the committed `packages.lock.json`.
- Run the release-tooling regressions independently on Linux with
  `dotnet run --project tests/SkyCD.MotionDetector.ReleaseTools.Tests -c Release`. These tests use
  mock service commands and never publish packages.
- To mirror an existing release without rebuilding it, run **Motion Detector packages** with
  **Run workflow** on `main` and set `tag` to the published tag. The workflow validates the
  downloaded package before pushing and skips an already published version only when its registry
  bytes match the release asset by SHA-256.

The host supplies `SkyCD.SDK` and `SkyCD.UI` at runtime.