using System.Text.Json;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private long entryTeleport;
    private long entrySavepoint;
    private bool loggedStaleSpawnPosition;
    private static string EntryPointKey => "map_entry_point_" + Role;
    private const long PointArrivalRadiusCm = 5_000; // Local stale-packet guard, not a game constant.
    private bool MapUnlocked(long target) => db.Query("SELECT 1 FROM qy_unlock WHERE role=$p0 AND kind='map' AND id=$p1", Role, target).Length != 0;
    private bool TeleportUnlocked(Message point) => point.I("TemplateID") == content.Travel.DefaultTeleportTemplate || db.Query("SELECT 1 FROM qy_unlock WHERE role=$p0 AND kind='teleport' AND id=$p1", Role, point.I("ID")).Length != 0;
    private long[] UnlockedTeleports() => content.Travel.Teleports.Values.Where(p => MapWorld(p.I("MapID")) == MapWorld(map) && TeleportUnlocked(p)).Select(p => p.I("ID")).Order().ToArray();
    private bool PointTargetsMap(Message point, long target) => content.Travel.LoadableMaps.Contains(target) &&
        MapWorld(point.I("MapID")) > 0 && MapWorld(point.I("MapID")) == MapWorld(target) &&
        content.Maps[point.I("MapID")].Text("LevelPath") == content.Maps[target].Text("LevelPath");
    private bool ValidPointEntry(long target, long teleport, long savepoint)
    {
        if (teleport != 0 && savepoint != 0 || teleport < 0 || savepoint < 0) return false;
        if (teleport > 0) return content.Travel.Teleports.TryGetValue(teleport, out var teleportPoint) && TeleportUnlocked(teleportPoint) && PointTargetsMap(teleportPoint, target);
        if (savepoint > 0) return content.Systems.Savepoints.TryGetValue(savepoint, out var savePoint) && SavepointUnlocked(savePoint) && PointTargetsMap(savePoint, target);
        return false;
    }
    private (long Teleport, long Savepoint) StoredEntryPoint(long target)
    {
        var raw = db.Setting(EntryPointKey);
        if (raw.Length == 0) return (0, 0);
        if (raw.Length > 256) throw new ProtocolException("Stored map entry point exceeds bound");
        Message stored;
        try { stored = Message.Json(raw); }
        catch (Exception e) when (e is JsonException or InvalidCastException) { throw new ProtocolException("Stored map entry point is malformed"); }
        if (!stored.Keys.ToHashSet().SetEquals(["map", "teleport", "savepoint"]) || stored.Values.Any(v => v is not long) || stored.I("map") != target || !ValidPointEntry(target, stored.I("teleport"), stored.I("savepoint")))
            throw new ProtocolException("Stored map entry point differs from its unlocked destination");
        return (stored.I("teleport"), stored.I("savepoint"));
    }
    private void SelectEntryPoint(long target, long teleport, long savepoint)
    {
        entryTeleport = teleport; entrySavepoint = savepoint; loggedStaleSpawnPosition = false;
        if (teleport == 0 && savepoint == 0) db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", EntryPointKey);
        else db.SetSetting(EntryPointKey, JsonSerializer.SerializeToUtf8Bytes(Of(("map", target), ("teleport", teleport), ("savepoint", savepoint))));
    }
    private void ClearEntryPoint()
    {
        entryTeleport = 0; entrySavepoint = 0;
        db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", EntryPointKey);
    }
    private bool RecordLocation(Message request)
    {
        if (!AcceptParallelReturnLocation(request)) return false;
        var authoredSpawn = Quests.ActiveSpawn(map);
        if (authoredSpawn != null && Position.AcceptsMap(request.I("map_id")))
        {
            var target = authoredSpawn.Child("position"); var incoming = request.Child("location");
            if (new[] { "x", "y", "z" }.Sum(axis => Math.Pow(incoming.I(axis) - target.I(axis), 2)) > (double)PointArrivalRadiusCm * PointArrivalRadiusCm)
            {
                if (!loggedStaleSpawnPosition) Diagnose("QUEST_SPAWN_STALE_POSITION_IGNORED", Of(("location", incoming.Copy()), ("spawn", authoredSpawn)));
                loggedStaleSpawnPosition = true; return false;
            }
        }
        if (entryTeleport > 0 || entrySavepoint > 0)
        {
            var point = entryTeleport > 0 ? content.Travel.Teleports[entryTeleport] : content.Systems.Savepoints[entrySavepoint];
            var target = SystemsContent.Vector(point); var loc = request.Child("location");
            if (Position.AcceptsMap(request.I("map_id")) && new[] { "x", "y", "z" }.Select((axis, i) => Math.Pow(loc.I(axis) - target[i], 2)).Sum() > (double)PointArrivalRadiusCm * PointArrivalRadiusCm)
            {
                if (!loggedStaleSpawnPosition) Diagnose("MAP_STALE_POSITION_IGNORED", Of(("teleport_id", entryTeleport), ("savepoint_id", entrySavepoint), ("location", loc.Copy())));
                loggedStaleSpawnPosition = true; return false;
            }
        }
        Position.Sync(request);
        Quests.ConsumeSpawn(map);
        CompleteParallelReturn(map, true);
        if (entryTeleport > 0 || entrySavepoint > 0) ClearEntryPoint();
        return true;
    }
    private void PreserveStoryPosition(long source, long target)
    {
        foreach (var rule in content.Travel.ContinuityRules.Where(r => r.I("source_map") == source && r.I("target_map") == target))
        {
            var quest = Quests.Data(rule.I("task_type"), rule.I("task_id")); var action = content.Action(rule.I("task_type"), rule.I("action_id"))!;
            if (quest is not { Finished: false } || quest.Value.Data.Child("current_step").I("step_id") != action.I("origin_step")) continue;
            var position = Position.Position(source);
            if (position == null) { Diagnose("MAP_STORY_POSITION_MISSING", Of(("source_map_id", source), ("destination_map_id", target))); return; }
            Position.Store(target, position.Child("position"));
            db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'story_spawn_repair',$p1)", Role, rule.I("action_id"));
            Diagnose("MAP_STORY_POSITION_PRESERVED", Of(("source_map_id", source), ("destination_map_id", target), ("action_id", rule.I("action_id")), ("position", position.Child("position"))));
        }
    }
    private void RepairLegacyStoryPosition()
    {
        if (db.Setting(EntryPointKey).Length != 0) return;
        foreach (var rule in content.Travel.ContinuityRules.Where(r => r.I("target_map") == map))
        {
            var kind = rule.I("task_type"); var action = rule.I("action_id");
            if (db.Query("SELECT 1 FROM qy_unlock WHERE role=$p0 AND kind='story_spawn_repair' AND id=$p1", Role, action).Length != 0) continue;
            var prior = Quests.Data(kind, rule.I("task_id")); var next = Quests.Data(kind, rule.I("recovery_task"));
            if (prior is not { Finished: true } || next is not { Finished: false } || !rule.Numbers("recovery_steps").Contains(next.Value.Data.Child("current_step").I("step_id"))) continue;
            var oldPosition = Position.Position(rule.I("source_map"));
            var position = db.Query("SELECT x,y,z FROM offline_position WHERE role=$p0 AND map=$p1", Role, map).SingleOrDefault();
            if (oldPosition == null || position == null) continue;
            var defaultPosition = SystemsContent.Vector(Of(("Position", content.Maps[map].Child("DefaultPos"))));
            var radius = rule.I("legacy_default_radius_cm");
            if (new[] { "x", "y", "z" }.Select((axis, i) => Math.Pow(position.I(axis) - defaultPosition[i], 2)).Sum() > (double)radius * radius) continue;
            Position.Store(map, oldPosition.Child("position"));
            db.Execute("INSERT INTO qy_unlock VALUES($p0,'story_spawn_repair',$p1)", Role, action);
            Diagnose("MAP_LEGACY_STORY_POSITION_REPAIRED", Of(("action_id", action), ("previous_position", position), ("restored_position", oldPosition.Child("position")), ("policy", "early successor quest near the erroneous default spawn")));
        }
    }
    private List<Envelope>? FastTravel(string name, Message request)
    {
        if (name == "CS_REQ_REGION_PROGRESS") return [catalog.Reply("SC_RES_REGION_PROGRESS", RegionProgress())];
        if (name is not ("CS_REQ_UNLOCK_TELEPORT" or "CS_REQ_CHECK_TELEPORT")) return null;
        var id = request.I("teleport_id"); var valid = phase == "entered";
        if (name == "CS_REQ_UNLOCK_TELEPORT")
        {
            valid &= content.Travel.Teleports.TryGetValue(id, out var found) && PointTargetsMap(found, map);
            if (valid)
            {
                var point = content.Travel.Teleports[id]; var target = SystemsContent.Vector(point);
                var current = db.Query("SELECT x,y,z FROM offline_position WHERE role=$p0 AND map=$p1", Role, map).SingleOrDefault();
                var range = content.Travel.TeleportTemplates[point.I("TemplateID")].I("ActivateRange");
                valid = TeleportUnlocked(point) || current != null && new[] { "x", "y", "z" }.Select((axis, i) => Math.Pow(current.I(axis) - target[i], 2)).Sum() < (double)range * range;
                if (valid) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'teleport',$p1)", Role, id);
            }
            Diagnose(valid ? "TELEPORT_UNLOCK_ACCEPTED" : "TELEPORT_UNLOCK_REJECTED", Of(("teleport_id", id)));
            return [R("SC_RES_UNLOCK_TELEPORT", ("teleport_id", id), ("result", valid ? 0 : Invalid))];
        }
        valid &= request.ContainsKey("location") && id >= 0 && (id == 0 || content.Travel.Teleports.TryGetValue(id, out var checkedPoint) && TeleportUnlocked(checkedPoint) && PointTargetsMap(checkedPoint, map));
        if (valid)
        {
            var location = request.Child("location");
            valid = new[] { "x", "y", "z" }.All(axis => location.I(axis) is >= -WorldPosition.Limit and <= WorldPosition.Limit);
            if (valid) { Position.Store(map, location); ClearEntryPoint(); }
        }
        Diagnose(valid ? "TELEPORT_CHECK_ACCEPTED" : "TELEPORT_CHECK_REJECTED", Of(("teleport_id", id), ("location", request.Child("location"))));
        return [R("SC_RES_CHECK_TELEPORT", ("teleport_id", id), ("result", valid ? 0 : Invalid))];
    }
    private Message RegionProgress()
    {
        var unlocked = db.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind='subregion'", Role).Select(r => r.I("id")).ToHashSet();
        unlocked.UnionWith(content.Travel.Teleports.Values.Where(p => p.I("TemplateID") != content.Travel.DefaultTeleportTemplate && TeleportUnlocked(p)).Select(p => p.I("MapID")));
        var regions = content.Travel.Subregions.Keys.Where(unlocked.Contains).Where(id => content.Travel.Regions.ContainsKey(id / 1000)).GroupBy(id => id / 1000).OrderBy(g => g.Key);
        return Of(("result", 0), ("region_progress", regions.Select(g => Of(("region_id", g.Key), ("sub_region_progress", g.Order().Select(id => Of(("sub_region_id", id), ("cur_progress", 0))).ToArray()))).ToArray()));
    }
}
