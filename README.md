# Blazor Studio Community

Blazor Studio is a visual editor for Blazor websites. Create a project, open an existing solution, edit supported Razor elements, and build and preview the real application. Like the Windows Forms designer, Studio edits the page markup (`.razor`) and leaves your C# in the code-behind (`.razor.cs`). The files stay ordinary Blazor files that build without Studio.

Blazor Studio Community source is licensed under [Apache 2.0](LICENSE). See [licensing](docs/license-proposal.md) for third-party notices, generated applications, and the Professional edition. This repository is private during release review.

Install the .NET 10 SDK selected by `global.json` and WebView2 Evergreen Runtime on Windows x64. From this folder run:

```powershell
dotnet build BlazorStudio.slnx
dotnet test BlazorStudio.slnx --no-build
dotnet run --project src/BlazorStudio.Desktop
.\build-installer.cmd
```

The unsigned MSI is written to `artifacts/installer`. Installers and build outputs stay outside Git. Integration tests use temporary projects. The SQL Server persistence integration requires Windows SQL Server LocalDB. The optional real-solution smoke check uses a path supplied through `BLAZORSTUDIO_EXISTING_SOLUTION`.

Open `samples/NorthstarWorkshop/NorthstarWorkshop.csproj` in Studio to try the native designer. Expand **Components → Pages** and open `Home.razor`. **Design** edits supported markup. **Code** displays the complete source. **Preview** displays a running app started separately through **Build & Run**.

See [architecture](ARCHITECTURE.md), [building and installation](docs/build.md), [extensions](docs/extensions.md), [contributing](CONTRIBUTING.md) and [security](SECURITY.md).
