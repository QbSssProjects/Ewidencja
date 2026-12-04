using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Security;

internal sealed record PolicyResult(
    bool Allowed,
    string? Code = null,
    string? Reason = null,
    bool NeedsConfirmation = false)
{
    public static PolicyResult Allow(bool confirm = false)
    {
        return new PolicyResult(true, NeedsConfirmation: confirm);
    }

    public static PolicyResult Deny(string code, string reason)
    {
        return new PolicyResult(false, code, reason);
    }
}

/// <summary>Biała lista pól i typów dla urządzeń. Nazwy pól NIE trafiają do SQL: mapowanie na kolumny robi host.</summary>
internal static class DeviceValidation
{
    private const int MaxText = 200, MaxId = 64;

    private static readonly HashSet<string> Fields =
        new(StringComparer.OrdinalIgnoreCase) { "Name", "Manufacturer", "Model", "SerialNumber", "SetId", "KindId" };

    public static string? ValidateChanges(IReadOnlyDictionary<string, JsonElement>? changes)
    {
        if (changes is null || changes.Count == 0) return "No changes specified.";

        foreach (var (key, value) in changes)
        {
            if (!Fields.Contains(key)) return $"Field not allowed: {key}.";

            if (key.Equals("KindId", StringComparison.OrdinalIgnoreCase))
            {
                var ok = value.ValueKind == JsonValueKind.Null ||
                         (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _));
                if (!ok) return "Invalid value for KindId.";
                continue;
            }

            if (value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null)) return $"Invalid value for {key}.";

            var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var max = key.Equals("SetId", StringComparison.OrdinalIgnoreCase) ? MaxId : MaxText;
            if (text is not null && text.Length > max) return $"Value of {key} is too long.";
            if (key.Equals("Name", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(text))
                return "Name is required.";
        }

        return null;
    }

    public static string? ValidateCreate(CreateDeviceRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > MaxText)
            return "Name is required (max 200 characters).";
        if (new[] { r.Manufacturer, r.Model, r.SerialNumber }.Any(t => t is { Length: > MaxText }))
            return "Value is too long.";
        if (r.SetId is { Length: > MaxId }) return "SetId is too long.";
        return null;
    }
}

/// <summary>
/// Silnik warunków operacji. Dla zapisów: (1) walidacja pól i typów, (2) zasady potwierdzania.
/// Usuwanie zawsze wymaga potwierdzenia; tworzenie i zmiana, gdy użytkownik nie wyłączył tego dla danego rozszerzenia.
/// </summary>
internal sealed class PolicyEngine
{
    private readonly Func<string, bool> _confirmWrites;

    public PolicyEngine(Func<string, bool> confirmWrites)
    {
        _confirmWrites = confirmWrites;
    }

    public PolicyResult Evaluate(string extensionId, string operation, object? request)
    {
        var error = request switch
        {
            CreateDeviceRequest c => DeviceValidation.ValidateCreate(c),
            UpdateDeviceRequest u => string.IsNullOrWhiteSpace(u.DeviceId)
                ? "DeviceId is required."
                : DeviceValidation.ValidateChanges(u.Changes),
            DeleteDeviceRequest d => string.IsNullOrWhiteSpace(d.DeviceId) ? "DeviceId is required." : null,
            _ => null
        };

        if (error is not null) return PolicyResult.Deny("invalid", error);

        return operation switch
        {
            RpcOperations.DevicesDelete => PolicyResult.Allow(true),
            RpcOperations.DevicesCreate or RpcOperations.DevicesUpdate => PolicyResult.Allow(
                _confirmWrites(extensionId)),
            _ => PolicyResult.Allow()
        };
    }
}