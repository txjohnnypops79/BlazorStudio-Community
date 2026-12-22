# Building Blazor Studio Community for Mac

The Mac app is the Photino host (`src/BlazorStudio.Photino`) wrapped in a `.app` and shipped in a `.dmg`.
There are two downloads: `arm64` for Apple silicon Macs and `x64` for Intel Macs.

## Build it on GitHub (no Mac needed)

1. Push your branch.
2. On GitHub, open **Actions > Mac build > Run workflow**, pick the branch, and type a version.
3. When it finishes, download the `.dmg` files from the run's **Artifacts** section.

## Build it on a Mac

```bash
./installer/mac/build-mac.sh 1.0.1
```

The disk images land in `artifacts/mac/`.

## Signing and notarizing

Without a certificate, the app is ad-hoc signed. It works, but the first time you open it
macOS says it can't check the developer. Right-click the app, choose **Open**, then **Open** again.

To remove that warning you need the Apple Developer Program ($99 a year). Then add these repository secrets:

| Secret | What it is |
|---|---|
| `MAC_CERTIFICATE_P12` | Your "Developer ID Application" certificate exported as `.p12`, then base64-encoded (`base64 -i cert.p12`) |
| `MAC_CERTIFICATE_PASSWORD` | The password you set when exporting the `.p12` |
| `MAC_SIGN_IDENTITY` | The certificate name, e.g. `Developer ID Application: Your Name (TEAMID)` |
| `APPLE_ID` | Your Apple ID email |
| `APPLE_TEAM_ID` | Your 10-character team ID from developer.apple.com |
| `APPLE_APP_PASSWORD` | An app-specific password from appleid.apple.com |

## Files

- `installer/mac/build-mac.sh`: publish, build the `.app`, sign, make the `.dmg`, notarize
- `installer/mac/Info.plist`: the app's name, version and start file
- `installer/mac/BlazorStudio.entitlements`: lets .NET compile code while running (needed for notarizing)
- `installer/mac/BlazorStudio.icns`: the app icon. Redraw it with `python3 installer/mac/make-icon.py installer/mac/BlazorStudio.icns`, or replace it with your own
- `.github/workflows/mac-build.yml`: the GitHub Actions job
