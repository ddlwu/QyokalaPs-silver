using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class TravelContent
{
    public Dictionary<long, Message> Teleports { get; }
    public Dictionary<long, Message> TeleportTemplates { get; }
    public Dictionary<long, Message> Subregions { get; }
    public Dictionary<long, Message> Regions { get; }
    public Message[] ContinuityRules { get; }
    public HashSet<long> LoadableMaps { get; }
    public long DefaultTeleportTemplate { get; }
    public TravelContent(string directory, Content content)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "travel_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "travel.json", manifest, "travel_sha256", 1024 * 1024));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Travel content build differs");
        var tables = data.Child("tables");
        Dictionary<long, Message> Index(string table)
        {
            var rows = tables.Rows(table);
            if (rows.Length is < 1 or > 10_000 || rows.Any(r => r.I("ID") <= 0)) throw new ProtocolException("Travel table bounds differ: " + table);
            return rows.ToDictionary(r => r.I("ID"));
        }
        Teleports = Index("p_functionalnpctable_main"); TeleportTemplates = Index("p_teleportpointtemplatetable");
        Subregions = Index("c_subregiondata"); Regions = Index("c_regiondata");
        DefaultTeleportTemplate = data.I("default_teleport_template");
        if (!TeleportTemplates.TryGetValue(DefaultTeleportTemplate, out var defaultTemplate) || defaultTemplate.I("ActivateRange") != 0) throw new ProtocolException("Default teleport template differs");
        foreach (var point in Teleports.Values)
        {
            if (point.I("Type") != content.Systems.Enums.Child("FunctionalNPCType").I("TeleportPoint") || !content.Maps.ContainsKey(point.I("MapID")) ||
                !TeleportTemplates.TryGetValue(point.I("TemplateID"), out var template) || template.I("ActivateRange") is < 0 or > 1_000_000 ||
                point.I("TemplateID") != DefaultTeleportTemplate && template.I("ActivateRange") == 0) throw new ProtocolException("Teleport point references differ");
            _ = SystemsContent.Vector(point);
        }
        var paths = content.AvailableMaps.Select(id => content.Maps[id].Text("LevelPath")).Where(path => path.Length > 0).ToHashSet(StringComparer.Ordinal);
        // Additional logical maps are eligible only when they reference an already-verified physical level.
        LoadableMaps = content.Maps.Values.Where(m => paths.Contains(m.Text("LevelPath")) && !m.Flag("bClientOnly") && m.Flag("bManipulateRole")).Select(m => m.I("ID")).ToHashSet();
        LoadableMaps.UnionWith(content.AvailableMaps);
        var destinations = content.Actions.Values.Where(a => a.I("server_target_type") == 46 && long.TryParse(a.Text("server_param1"), out _)).Select(a => long.Parse(a.Text("server_param1"), System.Globalization.CultureInfo.InvariantCulture)).ToHashSet();
        foreach (var level in content.WorldMechanics.StoryLevels)
            foreach (var id in level.Numbers("story_map_ids"))
            {
                if (!destinations.Contains(id) || !content.Maps.TryGetValue(id, out var row) || row.Text("LevelPath") != level.Text("level_path") || row.Flag("bClientOnly") || !row.Flag("bManipulateRole")) throw new ProtocolException("Verified story level is not an authored controllable destination");
                LoadableMaps.Add(id);
            }
        ContinuityRules = data.Rows("continuous_story_transitions");
        if (ContinuityRules.Length > 32) throw new ProtocolException("Story continuity rule count exceeds bound");
        foreach (var rule in ContinuityRules)
        {
            var action = content.Action(rule.I("task_type"), rule.I("action_id"));
            var source = content.Maps.GetValueOrDefault(rule.I("source_map")); var target = content.Maps.GetValueOrDefault(rule.I("target_map"));
            if (source == null || target == null || source.Text("LevelPath") != target.Text("LevelPath") || source.Text("LevelPath").Length == 0 ||
                action?.I("target_type") != 1021 || action.I("server_target_type") != 46 || action.I("MapID") != source.I("WorldID") ||
                action.Text("server_param1") != rule.I("target_map").ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                content.Step(rule.I("task_type"), action.I("origin_step"))?.I("origin_task_id") != rule.I("task_id") ||
                rule.I("legacy_default_radius_cm") is < 1 or > 100_000 || rule.Numbers("recovery_steps").Length is < 1 or > 8 ||
                rule.Numbers("recovery_steps").Any(id => content.Step(rule.I("task_type"), id)?.I("origin_task_id") != rule.I("recovery_task")))
                throw new ProtocolException("Story continuity rule is inconsistent with its authored action");
        }
    }
}
