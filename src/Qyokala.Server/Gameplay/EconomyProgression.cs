using System.Globalization;
using System.Text;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    public List<Envelope> Exchange((long Item, long Count)[] costs, (long Item, long Count)[] rewards, string source, int reason)
    {
        if (costs.Length > 128 || rewards.Length > 128) throw new ArgumentException("Exchange exceeds item bound.");
        List<Envelope> changes = [];
        db.Atomic(() =>
        {
            foreach (var (item, count) in costs) Spend(item, count, source, reason, changes);
            foreach (var (item, count) in rewards) changes.AddRange(Grant(item, count, source, reason));
        });
        return Batch(changes);
    }
    public long? EventProgress(long type, string[] args)
    {
        var events = content.Systems.Enums.Child("GlobalEventSub");
        bool Matches(string name) => events.TryGetValue(name, out var value) && type == Convert.ToInt64(value);
        if (Matches("GES_PlayerLv")) return LevelData().I("team_level");
        if (Matches("GES_WorldLv")) return LevelData().I("world_level_max");
        if (Matches("GES_PlayerLogin")) return 1;
        if (Matches("GES_WorldSkillNodeLevel") && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var node) && content.WorldSkills.Nodes.ContainsKey(node)) return WorldSkillLevel(node);
        if ((Matches("GES_RoleLvUp") || Matches("GES_MotiveLvUp")) && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var minimumLevel) && minimumLevel > 0)
            return (Matches("GES_RoleLvUp") ? Characters() : Motives()).Count(c => c.I("level") >= minimumLevel);
        if (Matches("GES_TeleportPoint") && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var savepoint))
            return db.Query("SELECT 1 FROM qy_savepoint WHERE role=$p0 AND id=$p1", role, savepoint).Length == 1 ? 1 : 0;
        if (Matches("GES_AccumulativedTeleportPoint") && args.Length == 0) return db.Query("SELECT COUNT(*) AS n FROM qy_savepoint WHERE role=$p0", role)[0].I("n");
        if ((Matches("GES_RookieGuideStart") || Matches("GES_RookieGuideComplete")) && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var guide))
        {
            if (!content.Collectibles.Guides.ContainsKey(guide)) return null;
            var state = db.Query("SELECT started,completed FROM qy_guide_state WHERE role=$p0 AND guide=$p1", role, guide).FirstOrDefault();
            return state != null && (Matches("GES_RookieGuideComplete") ? state.Flag("completed") : state.Flag("started") || state.Flag("completed")) ? 1 : 0;
        }
        if (Matches("GES_HasCharacter") && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var owned)) return Characters().Any(c => c.I("character_id") == owned) ? 1 : 0;
        if (Matches("GES_Task") && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id))
        {
            var task = content.Tasks.Keys.Where(t => t.Id == id).ToArray();
            if (task.Length == 1) return db.Query("SELECT finished FROM offline_quest WHERE role=$p0 AND type=$p1 AND task=$p2", role, task[0].Type, id).FirstOrDefault()?.I("finished") ?? 0;
        }
        if ((Matches("GES_TaskStep") || Matches("GES_AcceptTaskStep")) && args.Length == 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var step))
        {
            var definition = content.Steps.Where(p => p.Key.Id == step).ToArray();
            if (definition.Length == 1)
            {
                var task = definition[0].Value.I("origin_task_id");
                var record = db.Query("SELECT step,finished FROM offline_quest WHERE role=$p0 AND type=$p1 AND task=$p2", role, definition[0].Key.Type, task).FirstOrDefault();
                if (record == null) return 0;
                if (record.Flag("finished")) return 1;
                if (!content.Tasks.TryGetValue((definition[0].Key.Type, task), out var authored)) return null;
                var steps = authored.Numbers("steps"); var current = Array.IndexOf(steps, record.I("step")); var requested = Array.IndexOf(steps, step);
                if (current < 0 || requested < 0) return null;
                return Matches("GES_AcceptTaskStep") ? current >= requested ? 1 : 0 : current > requested ? 1 : 0;
            }
        }
        return null;
    }
    private List<Envelope>? Progression(string name, Message request)
    {
        if (name == "CS_UNLOCK_DATA_GET") return [R("SC_UNLOCK_DATA_GET", ("result", 0), ("unlock_condition_list", Unlocks("condition")), ("unlock_feature_list", FeatureData()))];
        if (name == "CS_UNLOCK_FEATURE_PLAY_ANIMATION_REQ")
        {
            var feature = request.I("feature_id"); var valid = FeatureData().Any(f => f.I("feature_id") == feature);
            if (valid) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'feature_read',$p1)", role, feature);
            return [R("SC_UNLOCK_FEATURE_PLAY_ANIMATION_RSP", ("result", valid ? 0 : Invalid))];
        }
        if (name != "CS_CHANGE_WORLD_LEVEL") return null;
        var target = request.I("world_level"); var before = LevelData();
        if (!Definitions.WorldLevels.ContainsKey(target) || target > before.I("world_level_max")) return [R("SC_CHANGE_WORLD_LEVEL", ("result", Invalid), ("world_level", before.I("world_level_cur")))];
        db.SetSetting("world_current_" + role, Encoding.ASCII.GetBytes(target.ToString(CultureInfo.InvariantCulture)));
        return [R("SC_CHANGE_WORLD_LEVEL", ("result", 0), ("world_level", target)), R("SC_PLAYER_LEVEL_DATA_NTF", ("result", 0), ("before_list", before), ("update_list", LevelData()))];
    }
    private Message[] FeatureData()
    {
        foreach (var feature in content.Systems.Tables.Rows("p_unlockfeaturetable"))
        {
            var ready = true;
            for (var n = 1; n <= 3; n++)
            {
                var type = feature.I("SubType" + n); if (type == 0) continue;
                var value = EventProgress(type, feature.List("Args" + n).Cast<string>().ToArray());
                if (value == null || value < feature.I("NeedCount" + n)) { ready = false; break; }
            }
            if (ready) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'feature',$p1)", role, feature.I("ID"));
        }
        var read = Unlocks("feature_read").ToHashSet();
        return Unlocks("feature").Where(id => content.Systems.Tables.Rows("p_unlockfeaturetable").Any(f => f.I("ID") == id)).Select(id => Of(("feature_id", id), ("is_read", read.Contains(id)))).ToArray();
    }
    public (string Text, List<Envelope> Notifications) UnlockAllMenus()
    {
        var teleports = content.Travel.Teleports.Keys.Where(id => !HasUnlock("teleport", id)).Order().ToArray();
        var subregions = content.Travel.Subregions.Keys.Where(id => !HasUnlock("subregion", id)).Order().ToArray();
        List<Envelope> caseChanges = [];
        db.Atomic(() =>
        {
            foreach (var feature in content.Systems.Tables.Rows("p_unlockfeaturetable")) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'feature',$p1)", role, feature.I("ID"));
            foreach (var condition in content.Systems.Tables.Rows("p_unlockconditiontable")) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'condition',$p1)", role, condition.I("ID"));
            foreach (var id in content.Travel.LoadableMaps) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'map',$p1)", role, id);
            foreach (var id in content.Systems.Savepoints.Keys) db.Execute("INSERT OR IGNORE INTO qy_savepoint VALUES($p0,$p1)", role, id);
            foreach (var id in teleports) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'teleport',$p1)", role, id);
            foreach (var id in subregions) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'subregion',$p1)", role, id);
            caseChanges.AddRange(new Cases(catalog, db, content, role).UnlockAll());
        });
        List<Envelope> output = [R("SC_UNLOCK_FEATURE_UPDATE_NTF", ("unlock_feature_list", FeatureData())), R("SC_UNLOCK_CONDITION_UPDATE_NTF", ("unlock_condition_list", Unlocks("condition")))];
        if (teleports.Length > 0) output.Add(R("SC_UNLOCK_TELEPORT_NTF", ("teleport_id_list", teleports)));
        output.AddRange(subregions.Where(id => content.Travel.Regions.ContainsKey(id / 1000)).Select(id => R("SC_UNLOCK_SUB_REGION_NTF", ("sub_region_id", id))));
        output.AddRange(caseChanges);
        return ($"Local admin: all authored feature/condition gates, {content.Travel.LoadableMaps.Count} maps using verified physical levels, {content.Travel.Teleports.Count} teleport points, {content.Systems.Savepoints.Count} savepoints, {content.Travel.Subregions.Count} subregions, {content.Cases.Cases.Count} cases and {content.Cases.Clues.Count} clues unlocked. Savepoint icons refresh on normal map entry/relogin. Case deductions, quests, exploration rewards and unavailable systems are not forced complete.", output);
    }
}
