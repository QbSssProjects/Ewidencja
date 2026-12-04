using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EwidencjaHomeLab.Database.Connections;

/// <summary>
/// Magazyn sekretów. Implementacje trwałe korzystają z magazynu poświadczeń systemu operacyjnego;
/// plik profili przechowuje wyłącznie odwołanie (<see cref="ConnectionProfile.SecretReference"/>).
/// </summary>
public interface ISecretStore
{
    string Name { get; }

    /// <summary>false = sekret żyje tylko do zamknięcia aplikacji (brak magazynu systemowego).</summary>
    bool IsPersistent { get; }

    bool TrySave(string reference, string secret, out string? error);
    string? TryRead(string reference);
    bool Delete(string reference);
}

public static class SecretStoreFactory
{
    /// <summary>Windows: Credential Manager. Linux: libsecret (secret-tool), jeśli jest dostępny. Inaczej: tylko pamięć sesji.</summary>
    public static ISecretStore CreateDefault()
    {
        if (OperatingSystem.IsWindows()) return new WindowsCredentialStore();
        if (OperatingSystem.IsLinux() && SecretToolStore.IsAvailable()) return new SecretToolStore();
        return new SessionSecretStore();
    }
}

/// <summary>Sekrety tylko w pamięci procesu (hasło wpisane „na tę sesję” albo brak magazynu systemowego).</summary>
public sealed class SessionSecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _items = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public string Name => "session";
    public bool IsPersistent => false;

    public bool TrySave(string reference, string secret, out string? error)
    {
        lock (_lock)
        {
            _items[reference] = secret;
        }

        error = null;
        return true;
    }

    public string? TryRead(string reference)
    {
        lock (_lock)
        {
            return _items.TryGetValue(reference, out var s) ? s : null;
        }
    }

    public bool Delete(string reference)
    {
        lock (_lock)
        {
            return _items.Remove(reference);
        }
    }
}

/// <summary>Windows Credential Manager (poświadczenia ogólne, CRED_TYPE_GENERIC, zapis na poziomie konta użytkownika).</summary>
public sealed class WindowsCredentialStore : ISecretStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const string Prefix = "EwidencjaHomeLab:";

    public string Name => "Windows Credential Manager";
    public bool IsPersistent => true;

    public bool TrySave(string reference, string secret, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "not windows";
            return false;
        }

        var blob = Encoding.Unicode.GetBytes(secret);
        var ptr = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, ptr, blob.Length);
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = Prefix + reference,
                CredentialBlobSize = blob.Length,
                CredentialBlob = ptr,
                Persist = CredPersistLocalMachine,
                UserName = Environment.UserName
            };

            if (CredWrite(ref cred, 0)) return true;
            error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
            return false;
        }
        finally
        {
            // zerujemy kopię hasła w pamięci niezarządzanej
            Marshal.Copy(new byte[blob.Length], 0, ptr, blob.Length);
            Marshal.FreeHGlobal(ptr);
            Array.Clear(blob);
        }
    }

    public string? TryRead(string reference)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!CredRead(Prefix + reference, CredTypeGeneric, 0, out var ptr)) return null;

        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0) return "";
            return Marshal.PtrToStringUni(cred.CredentialBlob, cred.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public bool Delete(string reference)
    {
        return OperatingSystem.IsWindows() && CredDelete(Prefix + reference, CredTypeGeneric, 0);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);
}

/// <summary>Linux: libsecret przez narzędzie secret-tool (GNOME Keyring / KWallet). Hasło idzie przez stdin, nigdy w argumentach.</summary>
public sealed class SecretToolStore : ISecretStore
{
    private const string Service = "EwidencjaHomeLab";

    public string Name => "libsecret (secret-tool)";
    public bool IsPersistent => true;

    public static bool IsAvailable()
    {
        try
        {
            var (code, _) = Run(new[] { "--version" }, null);
            return code == 0;
        }
        catch
        {
            return false;
        }
    }

    public bool TrySave(string reference, string secret, out string? error)
    {
        var (code, output) =
            Run(new[] { "store", "--label", $"EwidencjaHomeLab {reference}", "service", Service, "key", reference },
                secret);
        error = code == 0 ? null : SecretRedactor.Redact(output, secret);
        return code == 0;
    }

    public string? TryRead(string reference)
    {
        var (code, output) = Run(new[] { "lookup", "service", Service, "key", reference }, null);
        return code == 0 ? output.TrimEnd('\n') : null;
    }

    public bool Delete(string reference)
    {
        return Run(new[] { "clear", "service", Service, "key", reference }, null).Code == 0;
    }

    private static (int Code, string Output) Run(IEnumerable<string> args, string? stdin)
    {
        var psi = new ProcessStartInfo("secret-tool")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("secret-tool did not start");
        if (stdin is not null) p.StandardInput.Write(stdin);
        p.StandardInput.Close();

        var output = p.StandardOutput.ReadToEnd();
        var err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(10_000))
        {
            try
            {
                p.Kill();
            }
            catch
            {
            }

            return (-1, "timeout");
        }

        return (p.ExitCode, p.ExitCode == 0 ? output : err);
    }
}