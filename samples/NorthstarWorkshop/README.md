# Northstar Workshop — editable mini website

A fictional three-page workshop website: **Overview**, **Our services**, and **Get in touch**. It uses a left sidebar, a contained content panel, blue actions, and orange accents. There are no external fonts, UI packages, databases, or network services to configure.

## View it

From this directory run:

```powershell
dotnet run --project NorthstarWorkshop.csproj --no-launch-profile --urls http://127.0.0.1:5188
```

Open **http://127.0.0.1:5188**. Stop the application with Ctrl+C. If that port is occupied, choose another port in both the command and browser address.

## Edit it in Blazor Studio

1. Start the Desktop Studio, choose **Start → Open**, and select `NorthstarWorkshop.csproj` in this folder.
2. Expand **Components → Pages** in Solution Explorer.
3. Open **Home.razor** and choose **Design**. Select a heading or paragraph to edit **Text** in the properties panel.
4. Select a card's heading or paragraph to change its content. Select its containing section before adding another card from the toolbox. **Undo** reverses an edit.
5. Choose **Save all**. Close the page and reopen it to see the saved source.
6. Use **Build & Run → Preview** for the actual running website. Navigation links are intentionally inactive on the editing canvas; they work in Preview.

Repeat with `Services.razor` or `Contact.razor`. Their accordions expand in the running website. The contact link opens an email draft addressed to **example.com**; it does not send anything or store data.

## Where things live

| File | Purpose |
| --- | --- |
| `Components/Pages/Home.razor` | Overview, highlights, and service cards |
| `Components/Pages/Services.razor` | Service descriptions and expandable process steps |
| `Components/Pages/Contact.razor` | Contact information and questions |
| `Components/MainLayout.razor` | Shared sidebar, header, and footer |
| `wwwroot/app.css` | Shared theme, responsive layout, and contained scrolling |
| `Components/App.razor` | Loads the stylesheet and the router |
| `Program.cs` | Starts the ordinary .NET 10 Blazor website |

Think of the layout as the picture frame, the three pages as interchangeable pictures, and the stylesheet as their shared colors and spacing. Studio discovers `app.css` automatically. The site does not require a reference to Blazor Studio to run.

## How this sample was made

The project shell, empty page containers, shared layout, and stylesheet were scaffolded in code. The page content was then added through Studio's actual native designer in a browser: toolbox placement, drag/drop, property edits, **Save all**, and close/reopen verification. It was not an HTML screenshot pasted into the canvas.

The repeatable walkthrough is `tests/browser/create-mini-site.mjs` in the main repository. It requires the built Studio Web host and the existing browser-test dependencies. It uses a temporary workspace copy, then writes only this sample's three page files. Running it with `--write-sample` explicitly regenerates those pages and replaces subsequent edits to them. Do not run it on a customized copy you want to preserve.

Screenshots and the recorded edit count are under `artifacts/northstar-workshop/` in the main repository. These are generated review artifacts, separate from the sample source.

This is a static server-rendered Blazor website. It demonstrates native visual editing and normal HTML interaction, not a submission backend, authentication, database, or application runtime logic.
