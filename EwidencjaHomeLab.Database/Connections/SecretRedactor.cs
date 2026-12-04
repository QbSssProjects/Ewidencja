using System.Text.RegularExpressions;

namespace EwidencjaHomeLab.Database.Connections;

/// <summary>
/// Filtr sekretów dla komunikatów błędów, logów i audytu: usuwa hasła z connection stringów,
/// a także znane wartości sekretów, jeśli dostawca bazy wkleił je do treści wyjątku.
/// </summary>
public static class SecretRedactor
{
    private static readonly Regex KeyValue = new(
        @"(?i)\b(password|pwd|passfile|sslpassword|sslkey|token|secret|api[_-]?key)\s*=\s*('[^']*'|""[^""]*""|[^;\s]*)",
        RegexOptions.Compiled);

    private static readonly Regex UriCredentials =
        new(@"(?i)(postgres(?:ql)?://[^:/@\s]+):[^@\s]+@", RegexOptions.Compiled);

    public static string Redact(string? text, params string?[] knownSecrets)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";

        var result = KeyValue.Replace(text, m => m.Groups[1].Value + "=***");
        result = UriCredentials.Replace(result, "$1:***@");

        foreach (var secret in knownSecrets)
            if (!string.IsNullOrEmpty(secret) && secret.Length >= 3)
                result = result.Replace(secret, "***", StringComparison.Ordinal);

        return result;
    }

    /// <summary>Treść wyjątku bez sekretów (z wyjątkami wewnętrznymi, maks. 3 poziomy).</summary>
    public static string Describe(Exception ex, params string?[] knownSecrets)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null && parts.Count < 3; e = e.InnerException)
        {
            var msg = e is YBNpgsql.PostgresException pg ? $"{pg.SqlState}: {pg.MessageText}" : e.Message;
            if (!parts.Contains(msg)) parts.Add(msg);
        }

        return Redact(string.Join(" → ", parts), knownSecrets);
    }
}