# Publishing FixScreenshotHDR to the Microsoft Store (Free, Microsoft-Signed MSIX)

Individual Microsoft Store developer accounts are **free** (no registration fee), and Microsoft **automatically signs** your MSIX package with Microsoft's trusted certificate during certification — eliminating Windows SmartScreen warnings completely.

## One-Time Setup

1. Create a free Individual developer account at **https://storedeveloper.microsoft.com** (requires a personal Microsoft Account + quick government ID verification).
2. In **Partner Center**, reserve the app name **`FixScreenshotHDR`**.
3. Open **Product management → Product Identity** in Partner Center and copy your two assigned values:
   - **Package/Identity/Name** (e.g., `12345dantistruct.FixScreenshotHDR`)
   - **Package/Identity/Publisher** (e.g., `CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX`)
4. In your GitHub repo (**Settings → Secrets and variables → Actions → Variables**), add two repository variables:
   - `MSIX_IDENTITY_NAME` = your Partner Center `Package/Identity/Name`
   - `MSIX_PUBLISHER` = your Partner Center `Package/Identity/Publisher`

## Uploading a Release

Whenever you push a version tag (e.g. `v1.2.3`), `.github/workflows/release.yml` builds **`FixScreenshotHDR-x64.msix`** automatically using your Partner Center identity.

1. Download **`FixScreenshotHDR-x64.msix`** from the GitHub Release (or Actions artifact).
2. Upload it directly to **Partner Center → Packages** and submit for certification.
3. Once approved, users can install directly from the **Microsoft Store** (or via `winget`) with full Microsoft signing and automatic background updates.
