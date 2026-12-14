using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class QuestActionContent
{
    public Dictionary<long, Message> Rules { get; }
    public HashSet<long> AutomaticClientTypes { get; }
    public QuestActionContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "quest_action_rules_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "quest_action_rules.json", manifest, "rules_sha256", 65536));
        if (!string.Equals(data.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Quest action rule build differs");
        Rules = data.Rows("rules").ToDictionary(r => r.I("type")); AutomaticClientTypes = data.Numbers("automatic_client_action_types").ToHashSet();
        var operations = new HashSet<string>(["grant_items", "spend_items", "wait_owned_item", "wait_team_level", "begin_main_subquest", "wait_finished_subquest", "unlock_case", "grant_case_clue", "wait_owned_case_clue", "advance_case_task_stage", "wait_finished_case_stage", "hide_case"], StringComparer.Ordinal);
        if (Rules.Count > 128 || Rules.Any(p => p.Key <= 0 || !operations.Contains(p.Value.Text("operation"))) || AutomaticClientTypes.Count is < 1 or > 16) throw new ProtocolException("Quest action rule configuration is invalid");
    }
    public bool Handles(long type) => type is 0 or 4 or 46 || Rules.ContainsKey(type);
}
