// Shared data-only binding metadata. No expression evaluation lives in this library.
namespace BlazorStudio.Core.Runtime;

public enum BindingMode { OneWay, TwoWay }

/// <summary>Member paths only; never arbitrary executable expressions.</summary>
public sealed class ControlBinding
{
    public string Source { get; set; } = "";
    public BindingMode Mode { get; set; }
    public string CollectionSource { get; set; } = "";
}
