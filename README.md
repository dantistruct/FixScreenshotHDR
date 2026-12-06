# FixScreenshotHDR

**Project Page & Interactive Before/After Showcase:** https://dantistruct.github.io/FixScreenshotHDR/

**FixScreenshotHDR** (`v1.2.2`) is a lightweight, fast Windows 10/11 screenshot utility that solves the blown-out / washed-out SDR screenshot bug when **Windows HDR** is enabled.

When HDR is active, Windows scales SDR desktop content inside an `R16G16B16A16_FLOAT` (scRGB) framebuffer by each monitor's `SDRWhiteLevel` (`1.0x` to `6.0x+`, often `3.75x` / `4.25x`). Screenshot tools that capture raw frames or apply naive tone curves blow out mid-tones and whites to pure `#FFFFFF`. FixScreenshotHDR queries each monitor's live Windows CCD `SDRWhiteLevel` and maps pixel values back to true-to-life sRGB/SDR — capturing your desktop accurately at full speed without washing out whites.

---

## Before & After Examples

Try the interactive split slider on the **[Project Page](https://dantistruct.github.io/FixScreenshotHDR/#compare)**, or compare side-by-side below:

### Daylight Photo (Bright Sky, Foam & Pebbles)

| Before — Windows Snipping Tool (Blown Out) | After — FixScreenshotHDR (Clean SDR) |
| :---: | :---: |
| ![Blown-out beach screenshot from Windows Snipping Tool](docs/images/beach-before.jpg) | ![Clean beach screenshot from FixScreenshotHDR](docs/images/beach-after.jpg) |

### HDR Gaming (Diablo II: Resurrected Highlights & Shadows)

| Before — Windows Snipping Tool (Blown Out) | After — FixScreenshotHDR (Clean SDR) |
| :---: | :---: |
| ![Blown-out game screenshot from Windows Snipping Tool](docs/images/game-before.jpg) | ![Clean game screenshot from FixScreenshotHDR](docs/images/game-after.jpg) |

---

## Key Features

- **Per-Monitor DXGI FP16 -> SDR Engine**: Captures on-demand via `IDXGIOutput5::DuplicateOutput1` with per-display Win32 CCD (`DisplayConfigGetDeviceInfo`) luminance scaling and a precomputed 64 KB L1-cached half-float LUT.
- **Two Color Tone Modes**:
  - **SDR-Exact (1:1)**: Exact SDR color recovery so whites and UI grays match standard captures pixel-for-pixel.
  - **HDR Highlight Roll-Off**: Smoothly compresses specular `> 0.85x` HDR highlights from games and HDR video while keeping SDR UI text crisp.
- **Seamless Shortcut Replacement & Master Switch**: Global low-level hooks (`WH_KEYBOARD_LL` + `RegisterHotKey` fallback) let you intercept `Win + Shift + S` and `PrintScreen` cleanly, or flip the master **ON / OFF** switch anytime to pass keys back to Windows' built-in Snipping Tool.
- **Native Monitor Refresh-Rate Clipping (`60–500 Hz`)**: Uses pre-computed BGRA DIBSection surfaces, 4-strip delta dirty-rectangle `BitBlt` rendering, and DWM VBlank (`DwmFlush`) / high-resolution waitable timer pacing so region dragging updates smoothly at `144 Hz`, `240 Hz`, or any monitor refresh rate with a clean neutral-gray overlay.
- **Windows Notification Center + Snipping Tool Editor Integration**: Copies lossless PNG + DIB to the clipboard, sends native interactive notifications to `Win + N`, and opens any capture directly inside the built-in Windows 11 **Snipping Tool Editor** for markup, cropping, and sharing.
- **Zero External Dependencies**: Pure `.NET 8` + Win32/DXGI/D3D11/WinRT interop — no WebView2, Electron, or third-party NuGet bloat.

---

## Download & Install

### Install via WinGet (Recommended)
```powershell
winget install dantistruct.FixScreenshotHDR
```

### Direct Downloads (`x64`)
Grab 64-bit (`x64`) Windows 10/11 releases from the [Latest GitHub Release](https://github.com/dantistruct/FixScreenshotHDR/releases/latest):

| File | Description |
| --- | --- |
| **`FixScreenshotHDR-Setup-x64.exe`** | Standard 64-bit (`win-x64`) Windows installer (Inno Setup, WinGet-compatible). Installs per-user by default (no admin required) or machine-wide, adds Start Menu integration & clean Apps & Features uninstall, and requires no `.NET` runtime installation. |
| **`FixScreenshotHDR-Portable.exe`** | Self-contained 64-bit (`win-x64`) single executable for Windows 10/11. No installation or `.NET` runtime required — ideal for USB drives, testing, and quick sharing. |
| **`SHA256SUMS.txt`** | Checksums for verifying downloaded binaries. |

### Quick Start

1. Install via **`winget install dantistruct.FixScreenshotHDR`**, run **`FixScreenshotHDR-Setup-x64.exe`**, or launch **`FixScreenshotHDR-Portable.exe`** directly.
2. Open **FixScreenshotHDR** to toggle the master switch (**Active** / **Inactive**), adjust shortcuts (`Win+Shift+S`, `PrintScreen`, `Ctrl+Shift+S`), or enable **Start with Windows**.
3. Press **`Win + Shift + S`** (or **`PrintScreen`**) to snip a region (`R`), window (`W`), monitor (`F`), or all screens (`A`).
4. Click the Windows notification (or click any item under **History**) to open that exact capture in the Windows Snipping Tool Editor.

---

## Building from Source & Self-Tests

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) on Windows 10/11 (`x64`):

```powershell
# Build Release
dotnet build src\FixScreenshotHDR\FixScreenshotHDR.csproj -c Release

# Publish framework-dependent single-file binary
dotnet publish src\FixScreenshotHDR\FixScreenshotHDR.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=embedded -o .

# Publish self-contained portable single-file binary
dotnet publish src\FixScreenshotHDR\FixScreenshotHDR.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -o Share
```

Built-in CLI diagnostics:

```powershell
# Print live CCD / DXGI per-monitor HDR luminance telemetry
.\FixScreenshotHDR.exe --status | Out-Host

# Run the 9-part automated self-test suite (tone mapping, GPU staging speed, 240Hz overlay benchmark, toast/editor bindings)
.\FixScreenshotHDR.exe --self-test | Out-Host
```

---

## Contributing

Contributions via forks and pull requests are welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md) before opening a PR. All contributions are submitted under the repository's GNU GPLv3 license.

## Acknowledgments

Developed with AI assistance from **Antigravity (Gemini)**.

## License

Copyright (C) 2026 **dantistruct**.  
Licensed under the **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)**. See [LICENSE](LICENSE) for full terms — forks, redistribution, and modifications must preserve original copyright notices, attribution, and full source code disclosure under the same license.
