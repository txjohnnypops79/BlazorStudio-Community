# Community architecture

```text
Desktop (WinForms/WebView2) or Web (Interactive Server)
    -> Core (Studio shell, workspace, source edits)
        -> RazorWorker (isolated SDK parser process)
        -> Designer (toolbox, rendering and definition designer)
            -> Contracts (saved page and control models)

Forms.SqlServer -> Forms (definition runtime) -> Designer
```

Studio's native designer uses compiler source spans to edit supported Razor without replacing the rest of the file. It discovers approved component metadata and shows safe placeholders where rendering would need application code. The desktop workspace builds and launches trusted projects separately for application preview.

Community's installer depends on the Desktop, Core, Designer and Contracts projects and includes the Razor worker payload. The reusable Forms runtime and optional SQL Server form store are separate integrations. The database workbench and IDE CRUD/API generator are provided by an external edition module.

Community's build has no reference to private projects or feeds. The secure runtime, tooling contracts and distribution policies are described in [security](SECURITY.md) and [extensions](docs/extensions.md).

## For new developers

Studio works like the Windows Forms designer, but the files are ordinary Blazor files. The designer edits the markup file (`StockPage.razor`) and you write behavior in the code-behind file (`StockPage.razor.cs`). There is no hidden page model and no runtime base class, so a project still builds with the normal .NET SDK if Studio is gone. You may also edit the markup by hand: the designer changes only the characters it must and leaves the rest as you wrote it.

### Where things live

| Folder | What is in it |
|---|---|
| `src/BlazorStudio.Core/Services` | Plain C# with no UI. Most tests point here. |
| `src/BlazorStudio.Core/Studio` | The IDE's Razor components. `Studio.razor` is the shell; `WorkspacePane` holds open files and is split into `WorkspacePane.*.cs` partial files by job. |
| `src/BlazorStudio.Core/wwwroot` | JavaScript for drag and drop, the Monaco editor and keyboard shortcuts. |
| `src/BlazorStudio.RazorWorker` | A small process that runs the SDK's Razor parser and returns a syntax tree with exact positions. |
| `src/BlazorStudio.Web`, `src/BlazorStudio.Desktop` | Hosts that start Studio in a browser or a desktop window. |
| `tests/BlazorStudio.Core.Tests` | Unit tests and generated-code snapshots (`Snapshots/`). |
| `tests/browser` | Playwright checks that drive the real IDE. |

### Follow one page from start to finish

1. **Create.** *Add page* calls `NativeRazorFiles.CreateAsync`, which checks the name and route and returns `.razor`, `.razor.cs` and optional `.razor.css` files. The `NewRazorPage` snapshot test shows the exact output.
2. **Open.** `NativeRazorDocument.OpenAsync` parses the file once and builds lookup tables by id, parent and children, so each lookup is O(1).
3. **Drop a button.** The document makes one small text change and parses the result. If it would not be valid Razor, the change is refused and the file stays as it was.
4. **Double-click the button.** `NativeRazorEvents` adds `@onclick="buttonClick"` to the markup and an empty `buttonClick` method to `.razor.cs` (or to `@code` when the page has no code-behind).
5. **Save.** `DotNetWorkspaceService` writes the changed files together and refuses to overwrite a file another editor changed since it was opened.

### Rules we follow

- Edit text in place; never regenerate a whole file.
- Parse once per change and use dictionaries; do not search the tree inside a loop.
- Markup in `.razor`, logic in `.razor.cs`.
- When you change what Studio generates, run the Core tests. If the change is intended, run them once with `BLAZORSTUDIO_UPDATE_SNAPSHOTS=1` and review the `.snap` diff in your pull request.
