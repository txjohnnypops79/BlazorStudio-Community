using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace BlazorStudio.Core.Services;

public sealed partial class NativeRazorDocument
{
    public async Task AddComponentAsync(string? parentId, string componentId, string? beforeId = null)
    {
        var component = Components.Get(componentId);
        if (!component.CanAdd) throw new WorkspaceOperationException("This component requires code-only generic/template/parameter configuration.");
        var parent = parentId is null ? null : Find(parentId);
        if (parent is not null && !parent.CanNest) throw new WorkspaceOperationException("Choose a supported container or ChildContent component.");
        ValidateNesting(parent?.Component is null ? parent?.Tag : null, component.TypeName);
        var before = beforeId is null ? null : Find(beforeId);
        if (before is not null && ParentOf(before)?.Id != parentId) throw new WorkspaceOperationException("Choose a sibling in the target container.");
        var attributes = string.Join("", component.Parameters.Where(p => p.Kind != ComponentParameterKind.Unsupported && (p.EditorRequired || p.Required || p.DefaultValue is not null))
            .Select(p => " " + p.Name + "=\"" + ComponentParameterValues.RazorValue(p, ComponentParameterValues.InitialValue(p)) + "\""));
        var initialChild = component.ChildContent.Any(c => c.Name == "ChildContent" && c.Required && !c.Templated) ? "<p>Child content</p>" : "";
        var markup = "<" + component.TypeName + attributes + (component.AllowsChildren ? ">" + initialChild + "</" + component.TypeName + ">" : " />");
        await ChangeAsync(InsertFragment(parent, before, markup));
    }
    public ComponentParameterValue GetParameter(string id, string name)
    {
        var element = Find(id);
        var parameter = element.Component?.Parameters.SingleOrDefault(p => p.Name == name) ?? throw new WorkspaceOperationException("Unknown component parameter.");
        var attributes = element.Attributes.Where(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (attributes.Length > 1) return new(true, true, null, "Duplicate attributes must be resolved in Code.");
        return attributes.Length == 0 ? new(false, false, parameter.DefaultValue) : ReadParameter(attributes[0], parameter);
    }
    ComponentParameterValue ReadParameter(RazorSyntaxNode attribute, ComponentParameterDescriptor parameter) => ComponentParameterValues.Read(parameter,
        Text.Substring(attribute.ValueStart, attribute.ValueLength), attribute.Descendants().Any(n => n.Kind.StartsWith("CSharp", StringComparison.Ordinal)), attribute.Kind == "MarkupMinimizedAttributeBlockSyntax");
    public async Task SetParameterAsync(string id, string name, JsonElement? value, bool reset = false)
    {
        var element = Find(id);
        var parameter = element.Component?.Parameters.SingleOrDefault(p => p.Name == name) ?? throw new WorkspaceOperationException("Unknown component parameter.");
        if (GetParameter(id, name).IsExpression) throw new WorkspaceOperationException("This parameter contains an expression or invalid literal. Preserve it and edit in Code.");
        if (reset && parameter.EditorRequired) throw new WorkspaceOperationException("This parameter is EditorRequired; supply an explicit value.");
        if (reset && parameter.DefaultValue is { } defaultValue) ComponentParameterValues.Validate(parameter, defaultValue);
        if (reset && parameter.Required && parameter.DefaultValue is null) throw new WorkspaceOperationException("The required component default cannot be verified. Keep an explicit value.");
        var markup = reset ? null : ComponentParameterValues.RazorValue(parameter, value ?? ComponentParameterValues.Value(null));
        await SetComponentAttributeAsync(element, name, markup);
    }
    public async Task SetComponentEventAsync(string id, string eventName, string? handler)
    {
        var element = Find(id);
        var evt = element.Component?.Events.SingleOrDefault(e => e.Name == eventName) ?? throw new WorkspaceOperationException("Unknown component event.");
        if (evt.Diagnostic is not null) throw new WorkspaceOperationException(evt.Diagnostic);
        var current = Attribute(element, eventName);
        if (current.Length > 0 && !SyntaxFacts.IsValidIdentifier(current)) throw new WorkspaceOperationException("This event uses an expression. Edit it in Code.");
        if (handler is not null && (!SyntaxFacts.IsValidIdentifier(handler) || handler.StartsWith('@'))) throw new WorkspaceOperationException("Use a simple C# method name.");
        await SetComponentAttributeAsync(element, eventName, handler);
    }
    async Task SetComponentAttributeAsync(NativeRazorElement element, string name, string? value)
    {
        var attributes = element.Attributes.Where(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (attributes.Length > 1) throw new WorkspaceOperationException("Resolve duplicate attributes in Code.");
        var attribute = attributes.SingleOrDefault();
        var insertion = element.StartTag.End - (Slice(element.StartTag).EndsWith("/>", StringComparison.Ordinal) ? 2 : 1);
        await ChangeAsync(new TextChange(attribute is null ? new TextSpan(insertion, 0) : new TextSpan(attribute.Start, attribute.Length), value is null ? "" : " " + name + "=\"" + value + "\""));
    }
}
