# Contributing to FixScreenshotHDR

Thank you for your interest in contributing to **FixScreenshotHDR**!

## How to Contribute

1. Fork the repository on GitHub and create a topic branch from `main`.
2. Keep dependencies minimal (the codebase intentionally uses pure `.NET 8` + Win32/DXGI/D3D11/WinRT without third-party NuGet bloat).
3. Ensure your changes build cleanly with zero warnings and pass the full automated self-test suite:
   ```powershell
   dotnet build src\FixScreenshotHDR\FixScreenshotHDR.csproj -c Release
   dotnet run --project src\FixScreenshotHDR\FixScreenshotHDR.csproj -c Release -- --self-test
   ```
4. Open a pull request against `main` describing the change, motivation, and test results.

## Licensing & Attribution

By submitting a pull request or other contribution, you agree that your contributions will be licensed under the **GNU General Public License v3.0 or later (`GPL-3.0-or-later`)**, preserving all original copyright notices (`Copyright (C) 2026 dantistruct`) in [LICENSE](LICENSE).
