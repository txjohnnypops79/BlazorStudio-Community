using BlazorStudio.Core.Runtime;
using BlazorStudio.Designer;
using BlazorStudio.Forms;

namespace EmbeddedDesignerHost;

// Server-owned development identity only. No tenant, role or user is read from a route, form or browser storage.
// Production retains the runtime's deny-by-default providers until the host supplies real authentication/authorization.
public sealed class DevelopmentFormActor : IFormActorProvider
{
    public ValueTask<FormActor?> GetActorAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<FormActor?>(new("sample-company", "local-author", ["FormDesigner", "FormPublisher", "FormUser"]));
}
public sealed class SampleFormAuthorization : IFormAuthorization
{
    public ValueTask<bool> IsAllowedAsync(FormActor actor, FormOperation operation, StoredForm? form, CancellationToken cancellationToken = default)
    {
        var owns = form is null || form.OwnerId == actor.UserId;
        return ValueTask.FromResult(operation switch
        {
            FormOperation.Design or FormOperation.ReadDraft => owns && actor.Roles.Contains("FormDesigner"),
            FormOperation.Publish => owns && actor.Roles.Contains("FormPublisher"),
            _ => actor.Roles.Contains("FormUser")
        });
    }
}
public static class FormDemo
{
    public static readonly string[] Allowed = [.. new[] { ControlKind.Heading, ControlKind.Paragraph, ControlKind.Label, ControlKind.Button, ControlKind.TextBox, ControlKind.TextArea, ControlKind.NumberInput, ControlKind.CheckBox, ControlKind.Toggle, ControlKind.DatePicker, ControlKind.Dropdown, ControlKind.RadioGroup, ControlKind.Panel, ControlKind.Container, ControlKind.Row, ControlKind.Column, ControlKind.Card, ControlKind.Section, ControlKind.Divider, ControlKind.Spacer, ControlKind.Alert, ControlKind.Badge }.Select(DesignerCatalogBuilder.BuiltinId), "sample:counter"];
    public static FormDefinition Create()
    {
        var definition = new FormDefinition { Name = "Stock receiving", Layout = new() { Title = "Receiving form" } };
        definition.Layout.Controls.AddRange([
            new() { Name = "Heading1", Kind = ControlKind.Heading, Text = "Receive inventory" },
            new() { Name = "Item1", Kind = ControlKind.TextBox, Text = "Item name" },
            new() { Name = "Quantity1", Kind = ControlKind.NumberInput, Text = "Quantity", ColumnSpan = 6 },
            new() { Name = "Date1", Kind = ControlKind.DatePicker, Text = "Received date", ColumnSpan = 6 },
            new() { Name = "Location1", Kind = ControlKind.Dropdown, Text = "Location" },
            new() { Name = "Checked1", Kind = ControlKind.CheckBox, Text = "Stock verified" }
        ]);
        SynchronizeFields(definition);
        definition.Fields.Single(f => f.Key == "Location1").DataSourceId = "company-locations";
        definition.Fields.Single(f => f.Key == "Quantity1").Rules.Add(new() { Kind = FormRuleKind.Minimum, Number = 1 });
        definition.Fields.Single(f => f.Key == "Quantity1").Rules.Add(new() { Kind = FormRuleKind.Maximum, Number = 10000 });
        foreach (var item in definition.Fields.Where(f => f.Type != FormFieldType.Boolean)) item.Rules.Add(new() { Kind = FormRuleKind.Required });
        return definition;
    }
    public static void SynchronizeFields(FormDefinition form)
    {
        var candidates = form.Layout.Controls.Where(c => c.CustomComponent is null && Enum.GetValues<FormFieldType>().Any(t => FormSchema.Compatible(t, c.Kind))).ToArray();
        form.Fields.RemoveAll(f => !candidates.Any(c => c.Id == f.ControlId));
        foreach (var control in candidates)
        {
            if (form.Fields.FirstOrDefault(f => f.ControlId == control.Id) is { } existing)
            {
                if (existing.Type is FormFieldType.Choice or FormFieldType.TextCollection && existing.DataSourceId is null) existing.Options = control.Items.Distinct(StringComparer.Ordinal).Select(x => new FormOption(x, x)).ToList();
                continue;
            }
            var type = Enum.GetValues<FormFieldType>().First(t => FormSchema.Compatible(t, control.Kind));
            var key = FormSchema.IsKey(control.Name) && !form.Fields.Any(f => f.Key == control.Name) ? control.Name : "Field" + Guid.NewGuid().ToString("N");
            form.Fields.Add(new() { Key = key, ControlId = control.Id, Label = string.IsNullOrWhiteSpace(control.Text) ? control.Name : control.Text, Type = type,
                Options = type == FormFieldType.Choice ? control.Items.Distinct(StringComparer.Ordinal).Select(x => new FormOption(x, x)).ToList() : [] });
        }
        // A definition's rules, not historical submitted data, belong to its current field graph.
        form.Rules.RemoveAll(r => r.Fields.Any(key => !form.Fields.Any(f => f.Key == key)));
    }
}
