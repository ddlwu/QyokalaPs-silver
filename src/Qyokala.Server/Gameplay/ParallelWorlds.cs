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
        if (raw.Length > 1024) throw new ProtocolException("Parallel return context exceeds bound");
        var context = Message.Json(raw);
        if (!context.Keys.ToHashSet().SetEquals(["world", "parallel", "mode"]) || !ValidReturnMode(context.I("mode")) ||
            !content.Maps.TryGetValue(context.I("world"), out var world) || !content.Maps.TryGetValue(context.I("parallel"), out var parallel) ||
            world.I("WorldType") != E("EnmMapType", "ENM_MAP_WORLD") || parallel.I("WorldType") != E("EnmMapType", "ENM_MAP_PARALLEL_WORLD") ||
            !content.Travel.LoadableMaps.Contains(context.I("world")) || !content.Travel.LoadableMaps.Contains(context.I("parallel")))
            throw new ProtocolException("Parallel return context is invalid");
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
        var context = Of(("world", root), ("parallel", target), ("mode", mode)); db.SetSetting(ParallelKey, JsonSerializer.SerializeToUtf8Bytes(context));
        Diagnose("PARALLEL_RETURN_RECORDED", Of(("world_map_id", root), ("parallel_map_id", target), ("return_pos_mode", mode)));
    }
    private bool SuppressReturnPosition(long target)
    {
        var context = ParallelContext();
        return context != null && context.I("world") == target && context.I("mode") == E("EnmReturnPos", "ENM_RETURN_POS_NO_USE");
    }
    private void CompleteParallelReturn(long target, bool locationConfirmed)
    {
        var context = ParallelContext();
        if (context != null && context.I("world") == target && (locationConfirmed || context.I("mode") != E("EnmReturnPos", "ENM_RETURN_POS_NO_USE")))
        {
            db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", ParallelKey);
            Diagnose("PARALLEL_RETURN_COMPLETED", Of(("world_map_id", target), ("parallel_map_id", context.I("parallel"))));
        }
    }
}
