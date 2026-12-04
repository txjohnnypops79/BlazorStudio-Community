# Build, test and package Community

Keep the checkout path short for Windows Installer tooling. Restore uses the repository's public NuGet configuration. Use the installed .NET 10 SDK, and install WebView2 Evergreen to launch Desktop.

```powershell
dotnet restore BlazorStudio.slnx --configfile NuGet.Config
dotnet build BlazorStudio.slnx --no-restore
dotnet test BlazorStudio.slnx --no-build
./eng/Test-CommunityBoundary.ps1
./build-installer.cmd
```

Build outputs and the MSI go under `artifacts/`. The packaging script stages a new self-contained Windows x64 payload and rejects symbol files. The standalone Razor parser and project build tools still need .NET 10 installed on the workstation. The installer uses its own component identity and can coexist with the legacy preview and other editions. Saved project files can be opened across editions from a writable folder. Test clean installs, same-edition upgrades and uninstall on a clean VM before distribution.

For browser checks install the locked dependencies in `tests/browser` with `npm ci`, install Chromium with `npx playwright install chromium`, then run `node tests/browser/ide-lifecycle.mjs` from the repository root after building. The Web IDE uses local shared storage and is for trusted development only.
