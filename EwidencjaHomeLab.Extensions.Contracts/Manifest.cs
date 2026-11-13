using System.Text.RegularExpressions;

namespace EwidencjaHomeLab.Extensions.Contracts;

/// <summary>manifest.json w katalogu rozszerzenia. Manifest tylko DEKLARUJE wymagania; uprawnienia przyznaje użytkownik (po stronie hosta).</summary>
public sealed record ExtensionManifest(
    string Id,
    string Name,
    string Version,
    string ApiVersion,
    string? Author,
    string? Description,
    string EntryPoint,
    IReadOnlyList<string> Permissions);

public static class ManifestValidator
{
    public const string SupportedApiVersion = "1.0";

    private static readonly Regex IdRegex = new("^[a-z0-9][a-z0-9._-]{2,63}$", RegexOptions.Compiled);

    /// <returns>Lista błędów; pusta = manifest poprawny.</returns>
    public static IReadOnlyList<string> Validate(ExtensionManifest m)
    {
        var errors = new List<string>();

        if (!IdRegex.IsMatch(m.Id ?? "")) errors.Add("invalid id");
        if (string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 80) errors.Add("invalid name");
        if (!System.Version.TryParse(m.Version, out _)) errors.Add("invalid version");
        if ((m.ApiVersion ?? "").Split('.')[0] != SupportedApiVersion.Split('.')[0]) errors.Add("unsupported apiVersion");

        // tylko nazwa pliku w katalogu pakietu: żadnych ścieżek, żadnego "..".
        if (string.IsNullOrWhiteSpace(m.EntryPoint)
            || m.EntryPoint != Path.GetFileName(m.EntryPoint)
            || !m.EntryPoint.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            errors.Add("invalid entryPoint (expected a .dll file name in the package root)");

        if (m.Permissions is null)
            errors.Add("missing permissions");
        else
            errors.AddRange(m.Permissions.Where(p => !Contracts.Permissions.IsSupported(p)).Select(p => $"unsupported permission: {p}"));

        return errors;
    }
}