using System.Runtime.CompilerServices;
using BlazorStudio.Core.Runtime;
using BlazorStudio.Core.Services;

// Preserve references from previously built applications while the implementation lives in the independent RCL.
[assembly: TypeForwardedTo(typeof(FsControl))]
[assembly: TypeForwardedTo(typeof(ControlKind))]
[assembly: TypeForwardedTo(typeof(CarouselSlide))]
[assembly: TypeForwardedTo(typeof(PageLayout))]
[assembly: TypeForwardedTo(typeof(ControlBinding))]
[assembly: TypeForwardedTo(typeof(BindingMode))]
[assembly: TypeForwardedTo(typeof(ControlView))]
[assembly: TypeForwardedTo(typeof(PageControlTree))]
[assembly: TypeForwardedTo(typeof(PageTabs))]
[assembly: TypeForwardedTo(typeof(WebComponentView))]
[assembly: TypeForwardedTo(typeof(PageDocument))]
[assembly: TypeForwardedTo(typeof(ControlRegistry))]
[assembly: TypeForwardedTo(typeof(ControlReference))]
[assembly: TypeForwardedTo(typeof(ControlVisualProperties))]
[assembly: TypeForwardedTo(typeof(ToolboxCatalog))]
[assembly: TypeForwardedTo(typeof(ToolboxGroup))]
[assembly: TypeForwardedTo(typeof(ComponentCapabilities))]
[assembly: TypeForwardedTo(typeof(DesignerCssScope))]
[assembly: TypeForwardedTo(typeof(ControlDeletionPlan))]
