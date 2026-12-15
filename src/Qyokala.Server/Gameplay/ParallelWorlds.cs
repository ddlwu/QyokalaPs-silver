using System.Text.Json;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private string ParallelKey => "parallel_return_" + Role;
    private bool ValidReturnMode(long value) => value == E("EnmReturnPos", "ENM_RETURN_POS_IGNORE") || value == E("EnmReturnPos", "ENM_RETURN_POS_USE") || value == E("EnmReturnPos", "ENM_RETURN_POS_NO_USE");
    private Message? ParallelContext()
    {
        var raw = db.Setting(ParallelKey); if (raw.Length == 0) return null;
        if (raw.Length > 2048) throw new ProtocolException("Parallel return context exceeds bound");
        var context = Message.Json(raw);
        var legacy = context.Keys.ToHashSet().SetEquals(["world", "parallel", "mode"]);
        var allowed = new HashSet<string>(["world", "parallel", "mode", "version", "entry", "returning", "restore_entry"]);
        if (!legacy && (context.I("version") != 2 || context.Keys.Any(k => !allowed.Contains(k)) || context.GetValueOrDefault("returning") is not bool || context.GetValueOrDefault("restore_entry") is not bool) || !ValidReturnMode(context.I("mode")) ||
            !content.Maps.TryGetValue(context.I("world"), out var world) || !content.Maps.TryGetValue(context.I("parallel"), out var parallel) ||
            world.I("WorldType") != E("EnmMapType", "ENM_MAP_WORLD") || parallel.I("WorldType") != E("EnmMapType", "ENM_MAP_PARALLEL_WORLD") ||
            !content.Travel.LoadableMaps.Contains(context.I("world")) || !content.Travel.LoadableMaps.Contains(context.I("parallel")))
            throw new ProtocolException("Parallel return context is invalid");
        if (context.ContainsKey("entry"))
        {
            var entry = context.Child("entry");
            if (!entry.ContainsKey("position") || entry.Keys.Any(k => k is not ("position" or "rotation"))) throw new ProtocolException("Parallel entry transform is malformed");
            foreach (var field in entry.Keys)
            {
                var vector = entry.Child(field); var limit = field == "position" ? WorldPosition.Limit : 360;
                if (!vector.Keys.ToHashSet().SetEquals(["x", "y", "z"]) || vector.Values.Any(v => v is not long || Convert.ToInt64(v) < -limit || Convert.ToInt64(v) > limit))
                    throw new ProtocolException("Parallel entry transform exceeds bounds");
            }
        }
        if (context.Flag("restore_entry") && (!context.Flag("returning") || !context.ContainsKey("entry"))) throw new ProtocolException("Parallel restoration lacks an admitted return and entry transform");
        return context;
    }
    private long MainWorldMap(long current)
    {
        var context = ParallelContext(); return context != null && context.I("parallel") == current ? context.I("world") : current;
    }
    private bool IsParallelReturn(long source, long target)
    {
        var context = ParallelContext(); return context != null && context.I("parallel") == source && context.I("world") == target;
    }
    private void RememberParallelEntry(long source, long target, Message request)
    {
        if (content.Maps[target].I("WorldType") != E("EnmMapType", "ENM_MAP_PARALLEL_WORLD")) return;
        var root = MainWorldMap(source);
        if (content.Maps[root].I("WorldType") != E("EnmMapType", "ENM_MAP_WORLD")) return;
        var mode = request.I("next_return_pos"); var previous = ParallelContext();
        if (mode == E("EnmReturnPos", "ENM_RETURN_POS_IGNORE") && previous != null && previous.I("world") == root) mode = previous.I("mode");
        var context = Of(("world", root), ("parallel", target), ("mode", mode), ("version", 2), ("returning", false), ("restore_entry", false));
        Message? entry = source != root && previous?.ContainsKey("entry") == true ? previous.Child("entry").Copy() : CaptureParallelEntry(root);
        if (entry != null) context["entry"] = entry;
        db.SetSetting(ParallelKey, JsonSerializer.SerializeToUtf8Bytes(context));
        Diagnose("PARALLEL_RETURN_RECORDED", Of(("world_map_id", root), ("parallel_map_id", target), ("return_pos_mode", mode), ("entry_position_captured", entry != null)));
    }
    private Message? CaptureParallelEntry(long root)
    {
        var position = Quests.ActiveSpawn(root) ?? ParallelReturnPosition(root) ?? Position.Position(root);
        if (entryTeleport != 0 || entrySavepoint != 0)
        {
            var point = entryTeleport != 0 ? content.Travel.Teleports[entryTeleport] : content.Systems.Savepoints[entrySavepoint];
            var p = SystemsContent.Vector(point);
            position = Of(("position", Of(("x", checked((long)Math.Round(p[0]))), ("y", checked((long)Math.Round(p[1]))), ("z", checked((long)Math.Round(p[2]))))));
        }
        if (position == null) return null;
        var entry = Of(("position", position.Child("position").Copy()));
        if (position.ContainsKey("rotation")) entry["rotation"] = position.Child("rotation").Copy();
        return entry;
    }
    private void PrepareParallelReturn(long source, long target, bool explicitPoint)
    {
        var context = ParallelContext();
        if (context == null || context.I("parallel") != source || context.I("world") != target) return;
        var authored = Quests.AuthorizesMapTravel(source, target) || Quests.HasAuthoredParallelExit(source, target) || Quests.HasStagedSpawn(target);
        var early = !authored && Quests.HasUnfinishedWorkInMap(source);
        if (early) RecordParallelResume(source, target);
        else if (authored) db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", ParallelResumeKey);
        context["version"] = 2L; context["returning"] = true;
        if (!context.ContainsKey("entry"))
        {
            var legacyPosition = Position.Position(target);
            if (legacyPosition != null) context["entry"] = Of(("position", legacyPosition.Child("position").Copy()));
        }
        var restore = !explicitPoint && !Quests.HasStagedSpawn(target) && (early || context.I("mode") == E("EnmReturnPos", "ENM_RETURN_POS_USE")) && context.ContainsKey("entry");
        context["restore_entry"] = restore;
        db.SetSetting(ParallelKey, JsonSerializer.SerializeToUtf8Bytes(context));
        Diagnose("PARALLEL_RETURN_PREPARED", Of(("world_map_id", target), ("parallel_map_id", source), ("early_exit", early), ("authored_exit", authored), ("restore_entry", restore), ("return_pos_mode", context.I("mode"))));
    }
    private Message? ParallelReturnPosition(long target)
    {
        var context = ParallelContext();
        return context != null && context.I("world") == target && context.Flag("restore_entry") ? context.Child("entry") : null;
    }
    private bool AcceptParallelReturnLocation(Message request)
    {
        if (entryTeleport != 0 || entrySavepoint != 0 || Quests.ActiveSpawn(map) != null || !Position.AcceptsMap(request.I("map_id"))) return true;
        var entry = ParallelReturnPosition(map); if (entry == null) return true;
        var location = request.Child("location"); var target = entry.Child("position");
        if (new[] { "x", "y", "z" }.Sum(axis => Math.Pow(location.I(axis) - target.I(axis), 2)) <= (double)PointArrivalRadiusCm * PointArrivalRadiusCm) return true;
        if (!loggedStaleSpawnPosition) Diagnose("PARALLEL_RETURN_STALE_POSITION_IGNORED", Of(("location", location.Copy()), ("entry_position", target.Copy())));
        loggedStaleSpawnPosition = true; return false;
    }
    private bool SuppressReturnPosition(long target)
    {
        var context = ParallelContext();
        return context != null && context.I("world") == target && !context.Flag("restore_entry") && context.I("mode") == E("EnmReturnPos", "ENM_RETURN_POS_NO_USE");
    }
    private void CompleteParallelReturn(long target, bool locationConfirmed)
    {
        var context = ParallelContext();
        if (context != null && context.I("world") == target && (locationConfirmed || !context.Flag("restore_entry") && context.I("mode") != E("EnmReturnPos", "ENM_RETURN_POS_NO_USE")))
        {
            db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", ParallelKey);
            Diagnose("PARALLEL_RETURN_COMPLETED", Of(("world_map_id", target), ("parallel_map_id", context.I("parallel"))));
        }
    }
}
