using System.Text.Json;
using Qyokala.ClientTools;

try
{
    if (args.Length == 0 || args[0] is "--help" or "-h")
    {
        Console.WriteLine("Qyokala C# client preparation tools\ninstalled --install <directory> [--manifest <template>] [--output <manifest>] [--check-only]\nresources --install <directory> --keyring <private JSON> [--output <package directory>]");
        return;
    }
    var command = args[0]; if (command is not ("installed" or "resources")) throw new ArgumentException("Unknown preparation command.");
    Dictionary<string, string> options = new(StringComparer.Ordinal); var checkOnly = false;
    for (var i = 1; i < args.Length; i++)
    {
        if (args[i] == "--check-only" && command == "installed") { if (checkOnly) throw new ArgumentException("Duplicate check-only option."); checkOnly = true; continue; }
        var key = args[i];
        if (key is not ("--install" or "--output" or "--manifest" or "--keyring") || ++i >= args.Length || !options.TryAdd(key, args[i])) throw new ArgumentException("Unknown, duplicate, or incomplete preparation option.");
        if (command == "resources" && key == "--manifest" || command == "installed" && key == "--keyring") throw new ArgumentException("Option does not apply to this command.");
    }
    if (!options.TryGetValue("--install", out var installation)) throw new ArgumentException("--install is required.");
    var identity = BuildIdentity.FromHeader(Path.Combine(AppContext.BaseDirectory, "tool-data/BuildProfile.h"));
    var preparer = new ContentPreparer(identity);
    if (command == "installed")
    {
        var template = options.GetValueOrDefault("--manifest", Path.Combine(AppContext.BaseDirectory, "tool-data/prologue-1.0.1.1.tsv"));
        var output = options.GetValueOrDefault("--output", "client_bridge/package/Qyokala.InstalledContent.tsv");
        var count = preparer.Installed(installation, template, output, checkOnly);
        Console.WriteLine(JsonSerializer.Serialize(new { archives_verified = count, copied_resource_bytes = 0, check_only = checkOnly, output = checkOnly ? null : Path.GetFullPath(output) }));
    }
    else
    {
        if (!options.TryGetValue("--keyring", out var keyring)) throw new ArgumentException("resources requires --keyring with an operator-provided private catalog.");
        var result = preparer.Resources(installation, keyring, options.GetValueOrDefault("--output", "client_bridge/package"), count => Console.WriteLine(JsonSerializer.Serialize(new { archives_hashed = count })));
        Console.WriteLine(JsonSerializer.Serialize(result));
    }
}
catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException or UnauthorizedAccessException or JsonException or FormatException or OverflowException)
{
    // Do not print supplied JSON, key values, or an exception stack containing input data.
    Console.Error.WriteLine("Preparation failed: " + error.Message); Environment.ExitCode = 1;
}
