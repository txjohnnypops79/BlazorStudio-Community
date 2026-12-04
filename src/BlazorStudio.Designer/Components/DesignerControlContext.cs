using BlazorStudio.Core.Runtime;
using Microsoft.AspNetCore.Components;

namespace BlazorStudio.Designer;

public sealed record DesignerControlContext(FsControl Control, RenderFragment Children);
