using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Qyokala.ClientTools;

public sealed record PreparationResult(int archives, int dynamic_keys, string output, int copied_resource_bytes = 0);
public sealed class ContentPreparer(BuildIdentity identity)
{
    private const long MaximumPak = 2L * 1024 * 1024 * 1024;
    public static bool IsHex(string value, int length) => value.Length == length && value.All(char.IsAsciiHexDigit);
    public static string Hash(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    private static (long Size, long Stamp) Stamp(string path)
    {
        var info = new FileInfo(path); return (info.Length, info.LastWriteTimeUtc.ToFileTimeUtc());
    }
    private static string RelativeArchive(string installation, string path, string resource)
    {
        var source = SafePaths.ReadFile(path);
        if (!SafePaths.Within(source, resource) || !SafePaths.Within(source, installation)) throw new InvalidDataException("Archive escapes its resource directory.");
        return Path.GetRelativePath(installation, source).Replace('\\', '/');
    }
    public int Installed(string install, string template, string output, bool checkOnly)
    {
        var installation = SafePaths.Installation(install); var destination = SafePaths.Outside(output, installation); identity.Validate(installation);
        var manifest = SafePaths.ReadFile(template); if (new FileInfo(manifest).Length > 65536) throw new InvalidDataException("Template exceeds bound.");
        var resources = SafePaths.Installation(Path.Combine(installation, "SilverPalace/Saved/PersistentDownloadDir/Paks"));
        List<string> rows = []; HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(manifest))
        {
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line.Length > 2048 || rows.Count >= 128) throw new InvalidDataException("Template line/count exceeds bound.");
            var fields = line.Split('\t'); if (fields.Length != 3) throw new InvalidDataException("Template requires path, size, and SHA-256.");
            var relative = fields[0];
            if (Path.IsPathRooted(relative) || relative.Contains(':') || relative.Split(['/', '\\']).Any(p => p is ".." or "." or "") || Path.GetExtension(relative) != ".pak" || !seen.Add(relative.Replace('\\', '/'))) throw new InvalidDataException("Invalid or duplicate archive path.");
            if (!long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size is <= 0 or > MaximumPak || !IsHex(fields[2], 64)) throw new InvalidDataException("Invalid archive size or hash.");
            var source = SafePaths.ReadFile(Path.Combine(installation, relative)); _ = RelativeArchive(installation, source, resources);
            var before = Stamp(source);
            if (before.Size != size || !string.Equals(Hash(source), fields[2], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Archive differs from its verified template: " + relative);
            if (Stamp(source) != before) throw new InvalidDataException("Archive changed during verification.");
            foreach (var extension in new[] { ".utoc", ".ucas" })
            {
                var companion = Path.ChangeExtension(source, extension); if (File.Exists(companion)) _ = RelativeArchive(installation, companion, resources);
            }
            rows.Add(line);
        }
        if (rows.Count == 0) throw new InvalidDataException("Empty archive manifest.");
        if (!checkOnly) AtomicWrite(destination, "# Existing installed prologue archives; no keys or resource copies.\n" + string.Join('\n', rows) + "\n");
        return rows.Count;
    }
    public PreparationResult Resources(string install, string keyring, string output, Action<int>? progress = null)
    {
        var installation = SafePaths.Installation(install); var destination = SafePaths.Outside(output, installation); identity.Validate(installation);
        var keyPath = SafePaths.ReadFile(keyring); if (new FileInfo(keyPath).Length > 4 * 1024 * 1024) throw new InvalidDataException("Private key catalog exceeds bound.");
        using var document = JsonDocument.Parse(File.ReadAllBytes(keyPath));
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("resource_aes_dynamic", out var entries) || entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() is < 1 or > 1024) throw new InvalidDataException("Unexpected resource key count.");
        Dictionary<string, byte[]> keys = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var entry in entries.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Private key catalog entry must be an object.");
                string Text(string name) => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidDataException("Private key catalog field is missing.");
                var guid = Text("guid_raw_hex"); var hex = Text("aes256_hex"); var fingerprint = Text("key_sha256");
                if (!IsHex(guid, 32) || guid.All(c => c == '0') || !IsHex(hex, 64) || !IsHex(fingerprint, 64)) throw new InvalidDataException("Private key catalog entry is invalid.");
                var value = Convert.FromHexString(hex);
                if (!string.Equals(Convert.ToHexString(SHA256.HashData(value)), fingerprint, StringComparison.OrdinalIgnoreCase)) { CryptographicOperations.ZeroMemory(value); throw new InvalidDataException("Resource key fingerprint mismatch."); }
                if (!keys.TryAdd(guid.ToLowerInvariant(), value)) { CryptographicOperations.ZeroMemory(value); throw new InvalidDataException("Duplicate resource key GUID."); }
            }
            List<string> rows = []; List<object> sources = []; HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase); SortedSet<string> required = new(StringComparer.Ordinal);
            foreach (var relativeRoot in new[] { "SilverPalace/Content/Paks", "SilverPalace/Saved/Paks", "SilverPalace/Saved/PersistentDownloadDir/Paks" })
            {
                var root = SafePaths.NoLinks(Path.Combine(installation, relativeRoot)); if (!Directory.Exists(root)) continue;
                foreach (var path in EnumeratePaks(root).Order(NaturalPathComparer.Instance))
                {
                    var relative = RelativeArchive(installation, path, root); if (!seen.Add(Path.GetFullPath(path))) throw new InvalidDataException("Duplicate archive.");
                    if (rows.Count >= 2048) throw new InvalidDataException("Installed archive count exceeds bound.");
                    var before = Stamp(path); if (before.Size is < 221 or > MaximumPak) throw new InvalidDataException("PAK size exceeds bound.");
                    var footer = new byte[221]; using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) { stream.Seek(-footer.Length, SeekOrigin.End); stream.ReadExactly(footer); }
                    if (BinaryPrimitives.ReadUInt32LittleEndian(footer.AsSpan(17)) != 0x5a6f12e1 || BinaryPrimitives.ReadUInt32LittleEndian(footer.AsSpan(21)) != 11) throw new InvalidDataException("Unsupported installed PAK footer layout.");
                    var guid = Convert.ToHexString(footer.AsSpan(0, 16)).ToLowerInvariant();
                    if (guid.Any(c => c != '0')) { if (!keys.ContainsKey(guid)) throw new InvalidDataException("An installed PAK requires a GUID missing from the private catalog."); required.Add(guid); }
                    var sha = Hash(path); if (Stamp(path) != before) throw new InvalidDataException("Archive changed while hashing.");
                    rows.Add($"{relative}\t{before.Size}\t{sha}\t{before.Stamp}"); sources.Add(new { relative, size = before.Size, last_write_filetime = before.Stamp, sha256 = sha });
                    if (rows.Count % 100 == 0) progress?.Invoke(rows.Count);
                }
            }
            if (rows.Count == 0) throw new InvalidDataException("No installed archives were found.");
            var keyRows = required.Select(guid =>
            {
                var raw = Convert.FromHexString(guid); var digits = string.Concat(Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 4)).ToString("X8", CultureInfo.InvariantCulture)));
                return digits + "\t" + Convert.ToBase64String(keys[guid]);
            }).ToArray();
            if (keyRows.Length == 0) throw new InvalidDataException("This preparation mode requires dynamic resource GUIDs.");
            Directory.CreateDirectory(destination);
            // Publish the manifest last: every referenced key has been checked before it
            // can advertise the new archive set to the next game startup.
            AtomicWrite(Path.Combine(destination, "Qyokala.ResourceKeys.tsv"), "# Local dynamic keys; do not publish.\n" + string.Join('\n', keyRows) + "\n");
            var report = new { archives = rows.Count, dynamic_keys = keyRows.Length, build_executable_sha256 = identity.ExecutableSha256, key_catalog_sha256 = Hash(keyPath), source_files = sources, scope = "File identities, GUID coverage, and key fingerprints checked; gameplay remains a separate verification." };
            AtomicWrite(Path.Combine(destination, "Qyokala.ResourcePreparation.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n");
            AtomicWrite(Path.Combine(destination, "Qyokala.InstalledContent.tsv"), "# Existing archives in base/cache/update order; no resource copies.\n" + string.Join('\n', rows) + "\n");
            return new(rows.Count, keyRows.Length, destination);
        }
        finally { foreach (var key in keys.Values) CryptographicOperations.ZeroMemory(key); }
    }
    private static IEnumerable<string> EnumeratePaks(string root)
    {
        Stack<(string Path, int Depth)> pending = new(); pending.Push((root, 0)); var entries = 0;
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory.Path))
            {
                if (++entries > 50_000 || directory.Depth > 32) throw new InvalidDataException("Resource directory traversal exceeds bound.");
                _ = SafePaths.NoLinks(entry);
                if (Directory.Exists(entry)) pending.Push((entry, directory.Depth + 1));
                else if (string.Equals(Path.GetExtension(entry), ".pak", StringComparison.OrdinalIgnoreCase)) yield return entry;
            }
        }
    }
    private static void AtomicWrite(string path, string text)
    {
        _ = SafePaths.NoLinks(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, text, new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

public sealed class NaturalPathComparer : IComparer<string>
{
    public static NaturalPathComparer Instance { get; } = new();
    public int Compare(string? x, string? y)
    {
        if (x == null || y == null) return x == y ? 0 : x == null ? -1 : 1;
        var a = 0; var b = 0;
        while (a < x.Length && b < y.Length)
        {
            if (char.IsAsciiDigit(x[a]) && char.IsAsciiDigit(y[b]))
            {
                var startA = a; var startB = b; while (a < x.Length && char.IsAsciiDigit(x[a])) a++; while (b < y.Length && char.IsAsciiDigit(y[b])) b++;
                var digitsA = x.AsSpan(startA, a - startA).TrimStart('0'); var digitsB = y.AsSpan(startB, b - startB).TrimStart('0');
                var comparison = digitsA.Length.CompareTo(digitsB.Length); if (comparison == 0) comparison = digitsA.SequenceCompareTo(digitsB); if (comparison != 0) return comparison;
            }
            else { var comparison = char.ToUpperInvariant(x[a++]).CompareTo(char.ToUpperInvariant(y[b++])); if (comparison != 0) return comparison; }
        }
        return (x.Length - a).CompareTo(y.Length - b);
    }
}
