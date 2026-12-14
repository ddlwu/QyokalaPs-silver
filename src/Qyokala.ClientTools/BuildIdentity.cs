using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Qyokala.ClientTools;

public sealed record BuildIdentity(string Executable, string ExecutableSha256, string BaseLibrary, string BaseLibrarySha256)
{
    public static BuildIdentity FromHeader(string path)
    {
        if (new FileInfo(path).Length > 65536) throw new InvalidDataException("Build profile exceeds bound.");
        var source = File.ReadAllText(path);
        string Value(string name)
        {
            var matches = Regex.Matches(source, "\\b" + Regex.Escape(name) + "\\[\\]\\s*=\\s*L?\"([^\"\\r\\n]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            if (matches.Count != 1) throw new InvalidDataException("Build profile identity is missing or ambiguous: " + name);
            return matches[0].Groups[1].Value;
        }
        var result = new BuildIdentity(Value("executable"), Value("executable_sha256"), Value("base_library"), Value("base_library_sha256"));
        foreach (var (name, sha) in new[] { (result.Executable, result.ExecutableSha256), (result.BaseLibrary, result.BaseLibrarySha256) })
            if (Path.GetFileName(name) != name || !ContentPreparer.IsHex(sha, 64)) throw new InvalidDataException("Invalid build identity field.");
        return result;
    }
    public void Validate(string installation)
    {
        foreach (var (name, expected) in new[] { (Executable, ExecutableSha256), (BaseLibrary, BaseLibrarySha256) })
        {
            var path = SafePaths.ReadFile(Path.Combine(installation, "SilverPalace/Binaries/Win64", name));
            if (!string.Equals(ContentPreparer.Hash(path), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsupported installed build: " + name);
        }
    }
}

public static class SafePaths
{
    public static bool Within(string path, string root) => string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    public static string NoLinks(string path)
    {
        var full = Path.GetFullPath(path); var root = Path.GetPathRoot(full)!; var current = root;
        foreach (var part in full[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Reparse-point paths are not accepted by the read-only preparer.");
        }
        return full;
    }
    public static string ReadFile(string path)
    {
        var full = NoLinks(path); if (!File.Exists(full)) throw new FileNotFoundException("Required input file was not found.", full); return full;
    }
    public static string Installation(string path)
    {
        var full = NoLinks(path); if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Installation directory was not found."); return full;
    }
    public static string Outside(string path, string installation)
    {
        var full = NoLinks(path); if (Within(full, installation)) throw new InvalidDataException("Output must remain outside the official installation."); return full;
    }
}
