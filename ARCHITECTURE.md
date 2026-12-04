# Community architecture

```text
Desktop (WinForms/WebView2) or Web (Interactive Server)
    -> Core (Studio shell, workspace, source edits, code generation)
        -> RazorWorker (isolated SDK parser process)
        -> Designer (toolbox, rendering and definition designer)
            -> Contracts (saved page and control models)

Forms.SqlServer -> Forms (definition runtime) -> Designer
```

Studio's native designer uses compiler source spans to edit supported Razor without replacing the rest of the file. It discovers approved component metadata and shows safe placeholders where rendering would need application code. The desktop workspace builds and launches trusted projects separately for application preview. The legacy document preview uses its own compilation path and should only run trusted code.

Community's installer depends on the Desktop, Core, Designer and Contracts projects and includes the Razor worker payload. The reusable Forms runtime and optional SQL Server form store are separate integrations. The database workbench and IDE CRUD/API generator are provided by an external edition module.

Community's build has no reference to private projects or feeds. The secure runtime, tooling contracts and distribution policies are described in [security](SECURITY.md) and [extensions](docs/extensions.md).
