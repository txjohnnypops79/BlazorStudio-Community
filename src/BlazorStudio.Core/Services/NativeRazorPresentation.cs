using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace BlazorStudio.Core.Services;

public static class NativeRazorPresentation
{
    public static Task<string> BuildAsync(NativeRazorDocument document, WorkspaceSolution solution, IWorkspaceService workspace, CancellationToken token = default)
        => BuildAsync(document, solution, workspace, new NativeDesignStyles(), token);

    public static async Task<string> BuildAsync(NativeRazorDocument document, WorkspaceSolution solution, IWorkspaceService workspace, NativeDesignStyles styles, CancellationToken token = default)
    {
        var project = solution.Projects.Where(p => document.Path.StartsWith(Path.GetDirectoryName(p.Path)! + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Path.Length).FirstOrDefault();
        if (project is null) return Wrap(document.RenderHtml(), "");
        var files = NativeRazorFiles.Flatten(project.Children).Where(n => !n.IsDirectory).ToArray();
        var css = new System.Text.StringBuilder();
        css.AppendLine(".native-component{border:1px dashed #86a9d8;border-left:3px solid #e99a31;background:#fff;border-radius:4px;padding:10px;margin:8px 0;min-height:45px}.native-component-label{font:600 12px system-ui;color:#34567e;margin-bottom:5px}.native-component-value{display:inline-block;font:11px system-ui;color:#738095;margin:3px 8px 3px 0}.native-component-content{padding:8px;min-height:28px;background:#f5f7fa;border:1px dashed #d2dbe7;margin-top:6px}");
        var assets = new NativeDesignAssets(solution, workspace, project, Notice, token);
        string? layout = Directive(document, "layout");
        if (layout is null)
        {
            var folder = Path.GetDirectoryName(document.Path)!; var root = Path.GetDirectoryName(project.Path)!;
            while (folder.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                var imports = files.FirstOrDefault(f => f.Path.Equals(Path.Combine(folder, "_Imports.razor"), StringComparison.OrdinalIgnoreCase));
                if (imports is not null) { var parsed = await NativeRazorDocument.OpenAsync((await workspace.OpenDocumentAsync(solution, imports.Path, token)).Text, imports.Path, token); layout = Directive(parsed, "layout"); if (layout is not null) break; }
                if (folder.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
                folder = Path.GetDirectoryName(folder)!;
            }
        }
        if (layout is null && files.FirstOrDefault(f => f.Name == "Routes.razor") is { } routes)
        {
            var parsed = await NativeRazorDocument.OpenAsync((await workspace.OpenDocumentAsync(solution, routes.Path, token)).Text, routes.Path, token);
            var attr = parsed.Parse.Root?.Descendants().FirstOrDefault(n => n.Kind == "MarkupAttributeBlockSyntax" && n.Name == "DefaultLayout");
            if (attr is not null)
            {
                var expression = parsed.Text.Substring(attr.ValueStart, attr.ValueLength).TrimStart('@');
                layout = SyntaxFactory.ParseExpression(expression).DescendantNodesAndSelf().OfType<TypeOfExpressionSyntax>().FirstOrDefault()?.Type.ToString();
            }
        }
        var layoutFiles = layout is null ? [] : files.Where(f => f.Name == layout.Split('.').Last() + ".razor").ToArray();
        // Scoped CSS belongs to one component. Only the layout this page actually uses may style the canvas,
        // otherwise rules such as MainLayout's `main { overflow: hidden }` collapse a page that uses another layout.
        css.AppendLine(await assets.StylesAsync(document, styles, layoutFiles.Length == 1 ? layoutFiles[0].Path : null));
        var html = document.RenderWithAssets(null, await assets.ImagesAsync(document));
        if (layout is not null)
        {
            if (layoutFiles.Length == 1)
            {
                var parsed = await NativeRazorDocument.OpenAsync((await workspace.OpenDocumentAsync(solution, layoutFiles[0].Path, token)).Text, layoutFiles[0].Path, token);
                // Layout elements are presentation only, so their source IDs must never target the active page.
                const string slot = "<native-page-slot></native-page-slot>";
                var shell = parsed.RenderWithAssets(slot, await assets.ImagesAsync(parsed)).Replace("data-native-id=", "data-layout-id=", StringComparison.Ordinal);
                if (shell.Contains(slot, StringComparison.Ordinal))
                {
                    html = shell.Replace(slot, html, StringComparison.Ordinal);
                    Notice("Static layout: " + layout + ". Dynamic layout/components need application Preview.");
                }
                else Notice("Layout body is conditional or unavailable. Showing the page on its own.");
            }
            else Notice("Layout resolution is code-only: " + layout);
        }
        Notice("Design branches and empty grids are illustrations. Use Preview for live values and runtime permissions.");
        return Wrap(html, css.ToString());
        void Notice(string message)
        {
            if (!document.Notices.Contains(message)) document.Notices.Add(message);
        }
    }
    private static string? Directive(NativeRazorDocument document, string name)
    {
        var node = document.Parse.Root?.Descendants().FirstOrDefault(n => n.Kind == "RazorDirectiveSyntax" && n.Name == name);
        return node is null ? null : document.Slice(node).Trim()[(name.Length + 1)..].Trim();
    }
    // Local page CSS often assumes a fixed-height application shell. Give the
    // empty grid its own intrinsic height so a flex parent cannot clip all rows.
    const string DesignCss = """
        /* The canvas is a still drawing. Animations jump to their end state rather than
           being removed, so content that fades in stays visible. Spinners stop turning. */
        html:root,html:root *,html:root *::before,html:root *::after{animation-duration:0s!important;animation-delay:0s!important;animation-iteration-count:1!important;transition:none!important}
        /* The application can lock its own window. The editor still needs access to
           overflowing page content. An open modal keeps its normal scroll ownership. */
        html:root:not(:has(.modal.show)){overflow:auto!important}
        html:root:not(:has(.modal.show))>body{overflow:visible!important}
        [data-native-id]:has(.native-grid){min-height:max-content;height:auto;overflow:visible}
        /* A fixed Bootstrap dialog needs its own scrollbar even when it contains a grid. */
        .modal[data-native-id]:has(.native-grid){height:100%;max-height:100%;min-height:0;overflow:auto}
        html[data-studio-pan] *{cursor:grab!important;touch-action:none;user-select:none}
        html[data-studio-pan]:active *{cursor:grabbing!important}
        [data-native-drop="before"]{box-shadow:inset 0 4px #ed9b47!important;outline:2px solid #ed9b47!important}
        [data-native-drop="after"]{box-shadow:inset 0 -4px #ed9b47!important;outline:2px solid #ed9b47!important}
        [data-native-drop="inside"]{outline:3px dashed #2463d9!important;outline-offset:-3px}
        .native-drag-ghost{will-change:transform;position:fixed;z-index:2147483646;pointer-events:none;opacity:.75;background:#fff;border-radius:6px;box-shadow:0 0 0 1px rgba(24,100,192,.55),0 10px 24px rgba(23,43,77,.28)}
        .native-drag-ghost>*{pointer-events:none}
        /* Page transitions would make the copy trail behind the pointer. */
        .native-drag-ghost,.native-drag-ghost *{transition:none!important;animation:none!important}
        html[data-native-dragging],html[data-native-dragging] *,html[data-native-moving],html[data-native-moving] *{cursor:grabbing!important;user-select:none!important}
        .native-snap-guide{position:fixed;z-index:2147483646;pointer-events:none;background:#e5177b}
        .native-snap-guide[hidden]{display:none!important}
        .native-snap-x{width:1px}
        .native-snap-y{height:1px}
        .native-resize-handles{position:fixed;pointer-events:none;z-index:2147483647}
        .native-resize-handles[hidden],.native-resize-handles>[hidden]{display:none!important}
        .native-resize-handles>span{position:absolute;display:block;width:9px;height:9px;transform:translate(-50%,-50%);background:white;border:1px solid #1864c0;pointer-events:auto}
        .native-resize-handles>[data-native-move]{left:50%;top:-15px;width:36px;height:16px;text-align:center;font:10px/16px system-ui;color:#174b91;cursor:move;border-radius:3px}
        /* Form controls are drawings of the running page. A click selects the surrounding element. */
        input[data-native-form-control],select[data-native-form-control],textarea[data-native-form-control]{pointer-events:none}
        .native-boundary{position:relative;min-width:0}
        .native-boundary>small{display:none}
        .native-boundary:empty{min-height:1.4em}
        .native-boundary>small:only-child,.native-boundary>summary{display:block;font:12px system-ui;color:#54677c}
        details.native-boundary>summary{display:list-item;cursor:pointer}
        .native-boundary:has(>.native-title){background:white;padding:8px 12px;border:1px solid #d9dee5;border-radius:5px}
        .native-title{display:block;font:600 1.3rem system-ui}
        .native-boundary>input[readonly]{background:white;border:1px solid #c8d1db;border-radius:4px;padding:6px 9px}
        .native-boundary:has(>.native-grid){width:100%;background:white;padding:8px}
        .native-grid{width:100%;border-collapse:collapse;color:#34445a;font:13px system-ui}
        .native-grid th,.native-grid td{padding:10px;text-align:left;border-bottom:1px solid #dce2ea}
        .native-grid th{background:#eff3f7}
        .native-grid td span{display:block;width:65%;max-width:7rem;height:7px;background:#e5eaf0;border-radius:6px}
        """;
    private static string Wrap(string html, string css) => "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src data: https: http:; font-src data:; form-action 'none'; base-uri 'none'\"><style>body{margin:0;font-family:system-ui,sans-serif;background:#f4f5f7;color:#20242b}\n" + css + "\n[data-native-id]{cursor:default} [data-native-id]:hover{outline:1px dashed #76a8ef} [data-native-selected]{outline:2px solid #1864c0!important;outline-offset:1px} " + DesignCss + ".native-readonly{display:inline-block;padding:4px 8px;margin:3px;border:1px dashed #b8bcc4;background:#edf0f5;color:#626977;font:12px system-ui} </style></head><body>" + html + "</body></html>";
}
