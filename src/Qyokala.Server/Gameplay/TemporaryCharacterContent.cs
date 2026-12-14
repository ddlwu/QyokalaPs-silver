using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class TemporaryCharacterContent
{
    public Message[] WorldSources { get; }
    public Dictionary<long, Message> Teams { get; }
    public Dictionary<long, Message> Characters { get; }
    public Dictionary<(long Template, long Character), Message[]> Profiles { get; }
    public TemporaryCharacterContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "temporary_characters_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "temporary_characters.json", manifest, "temporary_characters_sha256", 1024 * 1024));
        if (!string.Equals(data.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase) || data.I("world_level") != 1) throw new ProtocolException("Temporary-character build or world-level identity differs");
        WorldSources = data.Rows("world_sources");
        Teams = data.Rows("teams").ToDictionary(row => row.I("ID"));
        Characters = data.Rows("characters").ToDictionary(row => row.I("ID"));
        Profiles = data.Rows("profiles").ToDictionary(row => (row.I("tmp_character_id"), row.I("character_id")), row => row.Rows("attributes"));
        if (WorldSources.Length is < 1 or > 128 || Teams.Count is < 1 or > 128 || Characters.Count is < 1 or > 512 || Profiles.Count is < 1 or > 1024) throw new ProtocolException("Temporary-character content count exceeds bound");
        foreach (var source in WorldSources)
        {
            if (source.I("src") <= 0 || source.I("src_ext") <= 0 || source.I("world_id") <= 0 || source.I("task_type") <= 0 || source.I("task_id") <= 0 || source.Numbers("valid_steps").Length is < 1 or > 256 || !Teams.ContainsKey(source.I("team_id"))) throw new ProtocolException("Temporary-team source is invalid");
            var transition = source.Numbers("transition_steps");
            if (transition.Length > 1 || transition.Any(step => step <= 0 || source.Numbers("valid_steps").Contains(step))) throw new ProtocolException("Temporary-team transition interval is invalid");
        }
        foreach (var team in Teams.Values)
        {
            var members = team.Numbers("TmpCharacters");
            if (team.I("ID") <= 0 || members.Length is < 1 or > 4 || members.Distinct().Count() != members.Length || members.Any(id => !Characters.ContainsKey(id)) || team.I("TemporaryLiquidRatio") != 0) throw new ProtocolException("Temporary-team layout is unsupported");
        }
        foreach (var (key, attributes) in Profiles)
        {
            if (!Characters.ContainsKey(key.Template) || key.Character <= 0 || attributes.Length is < 1 or > 256 || attributes.Select(a => a.I("attrib_type")).Distinct().Count() != attributes.Length) throw new ProtocolException("Temporary-character profile is invalid");
            foreach (var attribute in attributes)
                if (!attribute.Keys.ToHashSet().SetEquals(["attrib_type", "total_base", "total_add", "total_multi"]) || attribute.I("attrib_type") <= 0 || attribute.Values.Any(value => value is not long number || number < int.MinValue || number > int.MaxValue)) throw new ProtocolException("Temporary-character attribute is invalid");
        }
    }
}
