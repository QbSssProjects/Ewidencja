using System.IO.Compression;
using System.Text.Json;
using EwidencjaHomeLab.Database.Extensions;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Manager;

/// <summary>Wynik przygotowania pakietu: rozpakowany i zweryfikowany katalog w obszarze tymczasowym.</summary>
public sealed record StagedPackage(string Directory, ExtensionManifest Manifest);

/// <summary>
/// Instalacja pakietu .zip: limity rozmiaru i liczby plików, ochrona przed zip-slip, walidacja manifestu, punktu wejścia
/// i sum kontrolnych migracji – zanim cokolwiek trafi do katalogu rozszerzeń. Kod pakietu nie jest tu uruchamiany.
/// </summary>
public static class ExtensionInstaller
{
    public const long MaxPackageBytes = 50L * 1024 * 1024;
    public const long MaxUnpackedBytes = 200L * 1024 * 1024;
    public const int MaxEntries = 2000;

    public static StagedPackage Stage(string zipPath, string stagingRoot)
    {
        var info = new FileInfo(zipPath);
        if (!info.Exists) throw new InvalidDataException("package file not found");
        if (info.Length > MaxPackageBytes)
            throw new InvalidDataException($"package larger than {MaxPackageBytes / 1024 / 1024} MB");

        var dir = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("too many files in the package");

            // pakiet może mieć manifest w korzeniu albo w jednym katalogu najwyższego poziomu
            var prefix = "";
            if (zip.GetEntry("manifest.json") is null)
            {
                var top = zip.Entries.Select(e => e.FullName.Replace('\\', '/').Split('/')[0]).Distinct().ToList();
                if (top.Count == 1 && zip.GetEntry(top[0] + "/manifest.json") is not null) prefix = top[0] + "/";
                else throw new InvalidDataException("manifest.json not found in the package");
            }

            long total = 0;
            foreach (var e in zip.Entries)
            {
                var name = e.FullName.Replace('\\', '/');
                if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
                name = name[prefix.Length..];
                if (name.Length == 0 || name.EndsWith('/')) continue;

                // linki symboliczne (atrybuty Unix) i ścieżki wychodzące poza katalog są odrzucane
                if (((e.ExternalAttributes >> 16) & 0xF000) == 0xA000)
                    throw new InvalidDataException("symbolic links are not allowed");
                var target = Path.GetFullPath(Path.Combine(dir, name));
                if (!target.StartsWith(root, StringComparison.Ordinal) || Path.IsPathRooted(name) ||
                    name.Contains(".."))
                    throw new InvalidDataException("invalid path in the package: " + name);

                total += e.Length;
                if (total > MaxUnpackedBytes) throw new InvalidDataException("unpacked package too large");

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, false);
            }

            var manifest =
                JsonSerializer.Deserialize<ExtensionManifest>(File.ReadAllText(Path.Combine(dir, "manifest.json")),
                    RpcJson.Options)
                ?? throw new InvalidDataException("empty manifest");
            var errors = ManifestValidator.Validate(manifest);
            if (errors.Count > 0) throw new InvalidDataException(string.Join("; ", errors));

            var entry = Path.GetFullPath(Path.Combine(dir, manifest.EntryPoint));
            if (!entry.StartsWith(root, StringComparison.Ordinal) || !File.Exists(entry))
                throw new InvalidDataException("entry point not found in the package");

            if (manifest.Database is not null)
            {
                var bad = ExtensionSchemaService.LoadMigrations(new ExtensionPackageInfo(manifest, dir))
                    .FirstOrDefault(m => m.Error is not null);
                if (bad is not null) throw new InvalidDataException($"migration {bad.Ref.Id}: {bad.Error}");
            }

            return new StagedPackage(dir, manifest);
        }
        catch
        {
            TryDelete(dir);
            throw;
        }
    }

    /// <summary>Porównanie wersji pakietów (SemVer bez sufiksów; inne zapisy – porządek tekstowy).</summary>
    public static int CompareVersions(string a, string b)
    {
        static string Core(string v)
        {
            return v.Split('-', '+')[0];
        }

        return Version.TryParse(Core(a), out var va) && Version.TryParse(Core(b), out var vb)
            ? va.CompareTo(vb)
            : string.Compare(a, b, StringComparison.Ordinal);
    }

    public static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch
        {
            // sprzątanie najlepszą próbą
        }
    }
}