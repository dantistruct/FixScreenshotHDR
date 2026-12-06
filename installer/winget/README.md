# Submitting FixScreenshotHDR to WinGet (`microsoft/winget-pkgs`)

Once a tagged GitHub Release (e.g. `v1.2.3`) finishes building via `.github/workflows/release.yml`, you will have:
- `FixScreenshotHDR-x64.msi` (WiX Windows Installer supporting both per-user and machine-wide installs)
- `FixScreenshotHDR-x64.msix` (Microsoft Store package — upload to Partner Center for free Microsoft signing)
- `SHA256SUMS.txt`

## First-Time Submission (via `wingetcreate`)

1. Install Microsoft's official WinGet Create tool:
   ```powershell
   winget install Microsoft.WingetCreate
   ```
2. Replace `<SHA256_FROM_RELEASE>` in `dantistruct.FixScreenshotHDR.installer.yaml` with the hash from `SHA256SUMS.txt` in your GitHub Release, then validate and submit directly to `microsoft/winget-pkgs`:
   ```powershell
   winget validate --manifest installer\winget
   wingetcreate submit installer\winget
   ```

## Subsequent Releases (One-Liner)

After the package is accepted in `microsoft/winget-pkgs`, future releases only need:
```powershell
wingetcreate update dantistruct.FixScreenshotHDR --version <VERSION> --urls https://github.com/dantistruct/FixScreenshotHDR/releases/download/v<VERSION>/FixScreenshotHDR-x64.msi --submit
```

Users can then install and update with:
```powershell
winget install dantistruct.FixScreenshotHDR
```
