# Third-party notices and inventory

- **Monaco Editor 0.52.2** includes a built JavaScript distribution and the Codicon font. The upstream license and notices sit next to these files in `src/BlazorStudio.Core/wwwroot/monaco`. The 103 checked vendored files match the official npm package byte for byte. [Monaco third-party notices](https://github.com/microsoft/monaco-editor/blob/v0.52.2/ThirdPartyNotices.txt)
- **.NET runtime, ASP.NET Core, Roslyn and Razor SDK assemblies** come from Microsoft's packages and SDK. The desktop build redistributes runtime and compiler files. Retain the runtime license and third-party notices supplied by the publisher.
- **Windows Forms WebView2 host package** uses the separately installed Microsoft Edge WebView2 Runtime. Review the WebView2 SDK license and the runtime distribution terms if bundling its installer later.
- **EF Core / SQL Client** dependencies enter the optional SQL storage path and its tests. The native SQL Client and MSAL components have separate Microsoft terms. Check those terms and the files shipped by your application before redistributing the optional provider's native dependencies.
- **MSTest, Playwright, npm dependencies, Gitleaks and WiX** are test or build inputs. Browser binaries and scanner executables stay outside the installer payload. WiX SDK 5.0.2 declares MS-RL. Playwright 1.65.1 declares Apache-2.0 for its npm packages.

Use the restored dependency inventory and package manifests for per-package version and license evidence. Before distributing an installer, check the files in its actual payload and carry the notices required for those versions, including runtime and WebView2 notices. The license for Studio itself does not replace the license of a dependency or asset.
