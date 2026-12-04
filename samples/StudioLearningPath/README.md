# Studio Stock learning projects

These four independent checkpoints are .NET 10 Blazor Interactive Server applications. Use them to practice editing and running a real solution in Studio.

| Folder | What you learn | Local address |
|---|---|---|
| `01-FirstPage` | A real Razor page, scoped CSS and a button method | `http://127.0.0.1:5321` |
| `02-StockList` | Inputs, validation, a stock list and an injected service | `http://127.0.0.1:5322` |
| `03-StockApi` | A controller, GET/POST, a DTO and an HTTP client | `http://127.0.0.1:5323` |
| `04-StockDatabase` | The same API with SQL Server storage | `http://127.0.0.1:5324` |

Copy this whole folder to your own practice directory before editing. Open the chosen checkpoint's `StudioStock.slnx` in Desktop Studio. Select `StudioStock` and the `http` profile, then Build & Run. Each checkpoint deliberately uses the same project/namespace name so you can compare corresponding files without unrelated changes.

To run without the IDE, use `dotnet run --project <checkpoint-folder>` from this folder. Stages 1–3 need only the .NET 10 SDK. Stage 4 also needs SQL Server LocalDB 2019 and `sqlcmd` for the supplied Windows setup script.

Run `./Initialize-LearningDatabase.ps1` once in PowerShell to create the separate `StudioStockCourse` LocalDB instance and `StudioStockTutorial` database. The script stops if the Stock table already exists. Stage 4's Development configuration uses Windows authentication. Configure deployed database connections through external configuration.

An optional instance name must start with `StudioStockCourse`. If you choose a different instance, update the **practice copy's** Development connection or set `ConnectionStrings__StockDatabase` when starting the app. Do not point the initialization script at business data.

Stages 2–3 keep rows in process memory. An app restart resets them. Stage 4 keeps rows in SQL Server across restarts. Use `database.sql` as a one-time learning setup.

The examples have no login, tenant filtering, SKU uniqueness or paging. They are deliberately local teaching applications. Before using the pattern with customers, add real authentication, company/record authorization, reviewed schema changes and the normal operational safeguards described in the course.

The page uses the existing source editor for `EditForm`, expressions and loops. Native Design safely edits its supported static HTML; it does not execute custom components or show a live SQL-backed designer. Use the running Preview for those behaviors.
