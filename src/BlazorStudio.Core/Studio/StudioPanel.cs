using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorStudio.Core;

public enum StudioEdition { Community, Professional }

/// <summary>A panel registered by a trusted application host before Studio starts.</summary>
public sealed class StudioPanel
{
    public const int ContractVersion = 1;
    public string Id { get; }
    public string Title { get; }
    public Type ComponentType { get; }

    private StudioPanel(string id, string title, Type componentType)
    {
        Id = id;
        Title = title;
        ComponentType = componentType;
    }

    public static IServiceCollection Add<TComponent>(IServiceCollection services, string id, string title,
        int contractVersion = ContractVersion) where TComponent : IComponent
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (contractVersion != ContractVersion)
            throw new NotSupportedException($"Studio panel contract version {contractVersion} is unavailable.");
        if (services.Any(item => item.ImplementationInstance is StudioPanel panel && panel.Id == id))
            throw new InvalidOperationException($"Panel '{id}' is already registered.");
        return services.AddSingleton(new StudioPanel(id, title, typeof(TComponent)));
    }
}
