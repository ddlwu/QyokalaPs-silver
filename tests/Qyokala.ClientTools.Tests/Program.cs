using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Qyokala.ClientTools;

var temporary = Path.Combine(Path.GetTempPath(), "qyokala-client-tools-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temporary);
var passed = 0;
void Check(bool test, string name) { if (!test) throw new Exception("FAIL: " + name); passed++; }
void Reject(Action action, string name)
{
    try { action(); } catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or JsonException) { Check(true, name); return; }
    throw new Exception("FAIL: accepted " + name);
}
try
{
    var bundled = BuildIdentity.FromHeader(Path.Combine(AppContext.BaseDirectory, "tool-data/BuildProfile.h"));
    Check(bundled.Executable == "SilverPalaceClient-Win64-Shipping.exe" && bundled.ExecutableSha256 == "a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45", "Tool uses the same build identity as the DLL");
    var install = Path.Combine(temporary, "game"); var binary = Path.Combine(install, "SilverPalace/Binaries/Win64"); Directory.CreateDirectory(binary);
    var executable = Path.Combine(binary, "SyntheticGame.exe"); var library = Path.Combine(binary, "SyntheticBase.dll"); File.WriteAllText(executable, "synthetic test executable"); File.WriteAllText(library, "synthetic test library");
    var identity = new BuildIdentity(Path.GetFileName(executable), ContentPreparer.Hash(executable), Path.GetFileName(library), ContentPreparer.Hash(library));
    var preparer = new ContentPreparer(identity); var guid = Enumerable.Range(1, 16).Select(n => (byte)n).ToArray(); var key = Enumerable.Range(1, 32).Select(n => (byte)n).ToArray();
    var keyRow = new { guid_raw_hex = Convert.ToHexString(guid).ToLowerInvariant(), aes256_hex = Convert.ToHexString(key), key_sha256 = Convert.ToHexString(SHA256.HashData(key)).ToLowerInvariant() };
    var keyring = Path.Combine(temporary, "synthetic-private.json"); File.WriteAllText(keyring, JsonSerializer.Serialize(new { resource_aes_dynamic = new[] { keyRow } }));
    string Pak(string relative, bool dynamic = true)
    {
        var path = Path.Combine(install, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = new byte[300]; if (dynamic) guid.CopyTo(data, data.Length - 221);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(data.Length - 221 + 17), 0x5a6f12e1); BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(data.Length - 221 + 21), 11);
        File.WriteAllBytes(path, data); return path;
    }
    var rootArchive = Pak("SilverPalace/Content/Paks/base2.pak", false);
    var archive = Pak("SilverPalace/Saved/PersistentDownloadDir/Paks/update2.pak");
    var next = Pak("SilverPalace/Saved/PersistentDownloadDir/Paks/update10.pak");
    var before = new[] { executable, library, rootArchive, archive, next, keyring }.ToDictionary(p => p, ContentPreparer.Hash);
    var output = Path.Combine(temporary, "package"); var result = preparer.Resources(install, keyring, output);
    Check(result.archives == 3 && result.dynamic_keys == 1 && result.copied_resource_bytes == 0, "Preparation covers base and updates without copying resources");
    var rows = File.ReadAllLines(Path.Combine(output, "Qyokala.InstalledContent.tsv")).Where(l => !l.StartsWith('#')).ToArray();
    Check(rows[0].Contains("base2.pak", StringComparison.Ordinal) && rows[1].Contains("update2.pak", StringComparison.Ordinal) && rows[2].Contains("update10.pak", StringComparison.Ordinal), "Mount order preserves root priority and numeric update order");
    var fields = rows[1].Split('\t');
    Check(fields.Length == 4 && long.Parse(fields[1]) == new FileInfo(archive).Length && fields[2] == ContentPreparer.Hash(archive) && long.Parse(fields[3]) == File.GetLastWriteTimeUtc(archive).ToFileTimeUtc(), "Metadata records exact verified size/hash/FILETIME");
    var keys = File.ReadAllLines(Path.Combine(output, "Qyokala.ResourceKeys.tsv")).Where(l => !l.StartsWith('#')).ToArray();
    Check(keys.Single() == "04030201080706050C0B0A09100F0E0D\t" + Convert.ToBase64String(key), "Unreal GUID word order and key Base64 match the native parser");
    Check(before.All(p => ContentPreparer.Hash(p.Key) == p.Value), "Inputs remain byte-identical");
    Reject(() => preparer.Resources(install, keyring, Path.Combine(install, "forbidden-output")), "Resource output inside installation");
    Check(!Directory.Exists(Path.Combine(install, "forbidden-output")), "Rejected output creates no official directory");
    var template = Path.Combine(temporary, "template.tsv"); var relative = Path.GetRelativePath(install, archive).Replace('\\', '/');
    var goodRow = relative + "\t" + new FileInfo(archive).Length + "\t" + ContentPreparer.Hash(archive);
    File.WriteAllText(template, goodRow + "\n"); var checkedOutput = Path.Combine(temporary, "checked.tsv");
    Check(preparer.Installed(install, template, checkedOutput, true) == 1 && !File.Exists(checkedOutput), "Check-only verifies archives without creating output");
    Check(preparer.Installed(install, template, checkedOutput, false) == 1 && File.ReadAllText(checkedOutput).Contains(goodRow, StringComparison.Ordinal), "Three-column legacy manifest remains supported");
    File.WriteAllText(template, goodRow + "\n" + goodRow + "\n"); Reject(() => preparer.Installed(install, template, checkedOutput, true), "Duplicate archive row");
    File.WriteAllText(template, "../escape.pak\t300\t" + new string('0', 64)); Reject(() => preparer.Installed(install, template, checkedOutput, true), "Parent path traversal");
    File.WriteAllText(template, relative + "\t300\t" + new string('0', 64)); Reject(() => preparer.Installed(install, template, checkedOutput, true), "Incorrect archive digest");
    File.WriteAllText(keyring, JsonSerializer.Serialize(new { resource_aes_dynamic = new[] { keyRow, keyRow } })); Reject(() => preparer.Resources(install, keyring, output), "Duplicate private GUID");
    File.WriteAllText(keyring, JsonSerializer.Serialize(new { resource_aes_dynamic = new[] { new { keyRow.guid_raw_hex, keyRow.aes256_hex, key_sha256 = new string('0', 64) } } })); Reject(() => preparer.Resources(install, keyring, output), "Private key fingerprint mismatch");
    File.WriteAllText(keyring, "{\"resource_aes_dynamic\":[42]}"); Reject(() => preparer.Resources(install, keyring, output), "Malformed private row has a bounded validation error");
    File.WriteAllText(keyring, JsonSerializer.Serialize(new { resource_aes_dynamic = new[] { keyRow } }));
    var broken = File.ReadAllBytes(next); broken[^200] = 0; File.WriteAllBytes(next, broken); Reject(() => preparer.Resources(install, keyring, output), "Unsupported PAK version");
    Check(File.ReadAllLines(Path.Combine(output, "Qyokala.ResourceKeys.tsv")).Where(l => !l.StartsWith('#')).SequenceEqual(keys), "Failed preparation does not publish partially validated key material");
    File.AppendAllText(executable, "mismatch"); Reject(() => preparer.Resources(install, keyring, output), "Mismatched client executable");
    Check(NaturalPathComparer.Instance.Compare("chunk2.pak", "chunk10.pak") < 0 && NaturalPathComparer.Instance.Compare("chunk0002.pak", "chunk2.pak") == 0, "Natural sorting is bounded and handles leading zeroes");
    Console.WriteLine($"PASS: {passed} C# client preparation assertions; synthetic fixtures only.");
}
finally { Directory.Delete(temporary, true); }
