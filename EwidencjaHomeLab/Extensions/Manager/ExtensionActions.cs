using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Manager;

public sealed record ResolvedField(FormFieldDefinition Field, IReadOnlyList<FormOption> Options);

/// <param name="ImportFile">Import pliku wybranego w formularzu do magazynu hosta; zwraca fileId.</param>
public sealed record ExtensionFormRequest(
    string ExtensionName,
    string ExtensionId,
    ExtensionFormDefinition Form,
    IReadOnlyList<ResolvedField> Fields,
    Func<Stream, string, long?, CancellationToken, Task<string>> ImportFile);

public sealed record ExtensionFormSubmission(IReadOnlyDictionary<string, JsonElement> Values);