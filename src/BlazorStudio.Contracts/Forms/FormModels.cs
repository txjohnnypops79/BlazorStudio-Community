using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlazorStudio.Designer;

namespace BlazorStudio.Forms;

public enum FormState { Draft, Published }
public enum FormFieldType { Text, Integer, Decimal, Boolean, Date, Choice, TextCollection }
public enum FormRuleKind { Required, MinLength, MaxLength, Minimum, Maximum, MustBeTrue, DateOnOrAfter, DateOnOrBefore }
public enum FormComparison { NumericLessOrEqual, DateLessOrEqual, RequireAny }
public enum FormOperation { Design, ReadDraft, Publish, Use, Submit, SaveResponseDraft, ReadOwnResponse }
public enum FormActionKind { SubmitForm, SaveDraft, Cancel, NavigateToApprovedRoute }
public enum ResponseState { Draft, Submitted }

/// <summary>A versioned recipe, never submitted user data or executable source.</summary>
public sealed class FormDefinition
{
    public int SchemaVersion { get; set; } = 1;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "New form";
    public FormState State { get; set; }
    public int Revision { get; set; }
    public DesignerDefinition Layout { get; set; } = new();
    public List<FormField> Fields { get; set; } = [];
    public List<FormComparisonRule> Rules { get; set; } = [];
    public List<string> Actions { get; set; } = ["SubmitForm", "SaveDraft", "Cancel"];
    public string ToJson() => FormJson.Write(this);
    public FormDefinition Clone() => FromJson(ToJson());
    public static FormDefinition FromJson(string json) => FormJson.Read<FormDefinition>(json);
}
public sealed class FormField
{
    public string Key { get; set; } = "";
    public string ControlId { get; set; } = "";
    public string Label { get; set; } = "";
    public FormFieldType Type { get; set; }
    public JsonElement? DefaultValue { get; set; }
    public string? DataSourceId { get; set; }
    public List<FormOption> Options { get; set; } = [];
    public List<FormFieldRule> Rules { get; set; } = [];
}
public sealed record FormOption(string Value, string Label);
public sealed class FormFieldRule
{
    public FormRuleKind Kind { get; set; }
    public decimal? Number { get; set; }
    public int? Length { get; set; }
    public string? Date { get; set; }
}
public sealed class FormComparisonRule
{
    public FormComparison Kind { get; set; }
    public List<string> Fields { get; set; } = [];
    public string Message { get; set; } = "Check these fields.";
}
public sealed record FormIssue(string Code, string Message, string? Field = null);
public sealed class FormDefinitionException(IReadOnlyList<FormIssue> issues) : Exception("The form definition is invalid.") { public IReadOnlyList<FormIssue> Issues { get; } = issues; }
public sealed class FormConflictException() : Exception("This form or response changed. Reload before saving.");
public sealed class FormAccessException() : Exception("This form is unavailable or access was denied.");
public sealed class FormValidationException(IReadOnlyList<FormIssue> issues) : Exception("Check the highlighted fields.") { public IReadOnlyList<FormIssue> Issues { get; } = issues; }

// The service, not browser input, assigns every ownership/audit/concurrency field below.
public sealed record FormActor(string TenantId, string UserId, IReadOnlyCollection<string> Roles);
public sealed record FormRevision(int Number, FormState State, string DefinitionJson, string CreatedBy, DateTimeOffset CreatedAt);
public sealed record StoredForm(string TenantId, Guid Id, string OwnerId, string Token, int? PublishedRevision,
    IReadOnlyList<FormRevision> Versions, string CreatedBy, DateTimeOffset CreatedAt, string UpdatedBy, DateTimeOffset UpdatedAt)
{
    public FormRevision Current => Versions[^1];
}
public sealed record FormResponse(string TenantId, Guid Id, Guid FormId, int FormRevision, string UserId,
    ResponseState State, string Token, string DataJson, string DataHash, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
public sealed class FormInput(Dictionary<string, JsonElement> values)
{
    public Dictionary<string, JsonElement> Values { get; } = values;
    public static FormInput Empty() => new(new(StringComparer.Ordinal));
    public FormInput Clone() => FormJson.Read<FormInput>(FormJson.Write(this));
}
public sealed record LoadedForm(FormDefinition Definition, string Token, IReadOnlyDictionary<string, IReadOnlyList<FormOption>> Choices, int? ActivePublishedRevision = null);
public sealed record FormActionResult(string Message, FormResponse? Response = null, string? ApprovedRoute = null);
public sealed record FormDataContext(FormActor Actor, Guid FormId, string FieldKey);
public sealed record FormActionRegistration(string Id, string Label, FormActionKind Kind, string? ApprovedRoute = null);

public sealed record FormRuntimeOptions
{
    public int MaxFields { get; init; } = 80;
    public int MaxControls { get; init; } = 200;
    public int MaxVersions { get; init; } = 32;
    public IReadOnlyCollection<string> AllowedComponentIds { get; init; } = [];
    public IReadOnlyCollection<string> ApprovedAssetPrefixes { get; init; } = ["/images/", "/assets/"];
}
public interface IFormActorProvider { ValueTask<FormActor?> GetActorAsync(CancellationToken cancellationToken = default); }
public interface IFormAuthorization
{ ValueTask<bool> IsAllowedAsync(FormActor actor, FormOperation operation, StoredForm? form, CancellationToken cancellationToken = default); }
public interface IFormSubmissionValidator
{ Task<IReadOnlyList<FormIssue>> ValidateAsync(FormActor actor, FormDefinition definition, FormInput input, CancellationToken cancellationToken = default); }

/// <summary>Privileged server storage contract. Implementations must partition every operation and implement atomic CAS.</summary>
public interface IFormStore
{
    Task<StoredForm?> GetAsync(string tenantId, Guid formId, CancellationToken cancellationToken = default);
    Task WriteAsync(StoredForm form, string? expectedToken, CancellationToken cancellationToken = default);
    Task<FormResponse?> GetResponseAsync(string tenantId, Guid responseId, CancellationToken cancellationToken = default);
    // Must atomically recheck current published revision, response ownership, and the expected token.
    Task<FormResponse> WriteResponseAsync(FormResponse response, string? expectedToken, CancellationToken cancellationToken = default);
}
public static class FormJson
{
    public const int MaxDefinitionBytes = 256 * 1024;
    public const int MaxInputBytes = 64 * 1024;
    public static readonly JsonSerializerOptions Options = new() { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 96, Converters = { new JsonStringEnumConverter() } };
    static FormJson() => Options.MakeReadOnly(populateMissingResolver: true);
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T Read<T>(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxDefinitionBytes) throw new InvalidDataException("Data is too large.");
        // Duplicate properties create ambiguous security decisions; reject them at every object depth.
        using var parsed = JsonDocument.Parse(json, new() { MaxDepth = 96 });
        void Check(JsonElement item)
        {
            if (item.ValueKind == JsonValueKind.Object)
            { var seen = new HashSet<string>(StringComparer.Ordinal); foreach (var property in item.EnumerateObject()) { if (!seen.Add(property.Name)) throw new InvalidDataException("Duplicate JSON property."); Check(property.Value); } }
            else if (item.ValueKind == JsonValueKind.Array) foreach (var child in item.EnumerateArray()) Check(child);
        }
        Check(parsed.RootElement);
        return JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidDataException("Empty data.");
    }
}
