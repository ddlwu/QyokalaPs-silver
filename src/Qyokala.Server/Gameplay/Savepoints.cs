using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private long MapWorld(long id) => content.Maps.GetValueOrDefault(id)?.I("WorldID") ?? 0;
    private bool SavepointUnlocked(Message point) => content.Systems.SavepointTemplates[point.I("TemplateID")].Flag("bDefault") || db.Query("SELECT 1 FROM qy_savepoint WHERE role=$p0 AND id=$p1", Role, point.I("ID")).Length != 0;
    private long[] UnlockedSavepoints() => content.Systems.Savepoints.Values.Where(p => MapWorld(p.I("MapID")) == MapWorld(map) && SavepointUnlocked(p)).Select(p => p.I("ID")).Order().ToArray();
    private long CurrentSavepoint()
    {
        var id = db.Query("SELECT id FROM qy_savepoint_current WHERE role=$p0 AND world=$p1", Role, MapWorld(map)).FirstOrDefault()?.I("id") ?? 0;
        if (id != 0 && (!content.Systems.Savepoints.TryGetValue(id, out var point) || !SavepointUnlocked(point) || MapWorld(point.I("MapID")) != MapWorld(map)))
            throw new ProtocolException("Persisted savepoint differs from its world");
        return id;
    }
    private List<Envelope>? Savepoints(string name, Message request)
    {
        if (name is not ("CS_SAVEPOINT_UNLOCK" or "CS_SAVEPOINT_SYNC")) return null;
        var id = request.I("savepoint_id");
        // The observed client finishes its source-world savepoint sync after requesting parallel travel.
        if (name == "CS_SAVEPOINT_SYNC" && phase == "map_ready" && departedMap != null &&
            content.Systems.Savepoints.TryGetValue(id, out var sourcePoint) && MapWorld(sourcePoint.I("MapID")) == MapWorld(departedMap.Value) && SavepointUnlocked(sourcePoint))
        {
            Diagnose("SAVEPOINT_SOURCE_SYNC_IGNORED", Of(("savepoint_id", id), ("source_map_id", departedMap.Value), ("destination_map_id", map)));
            return [R("SC_SAVEPOINT_SYNC", ("result", 0), ("savepoint_id", id))];
        }
        var valid = phase == "entered" && content.Systems.Savepoints.TryGetValue(id, out var point) && MapWorld(point.I("MapID")) > 0 && MapWorld(point.I("MapID")) == MapWorld(map);
        if (valid)
        {
            point = content.Systems.Savepoints[id];
            if (name == "CS_SAVEPOINT_SYNC") valid = SavepointUnlocked(point);
            else if (!SavepointUnlocked(point))
            {
                var position = db.Query("SELECT x,y,z FROM offline_position WHERE role=$p0 AND map=$p1", Role, map).FirstOrDefault();
                var target = SystemsContent.Vector(point);
                var range = content.Systems.SavepointTemplates[point.I("TemplateID")].I("ActivateRange");
                valid = position != null && new[] { "x", "y", "z" }.Select((axis, index) => Math.Pow(position.I(axis) - target[index], 2)).Sum() < (double)range * range;
            }
        }
        if (valid)
        {
            db.Execute("INSERT OR IGNORE INTO qy_savepoint VALUES($p0,$p1)", Role, id);
            if (name == "CS_SAVEPOINT_SYNC") db.Execute("INSERT INTO qy_savepoint_current VALUES($p0,$p1,$p2) ON CONFLICT(role,world) DO UPDATE SET id=excluded.id", Role, MapWorld(map), id);
        }
        Diagnose(valid ? "SAVEPOINT_ACCEPTED" : "SAVEPOINT_REJECTED", Of(("savepoint_id", id), ("operation", name), ("world_id", MapWorld(map))));
        return [R(name.Replace("CS_", "SC_", StringComparison.Ordinal), ("result", valid ? 0 : Invalid), ("savepoint_id", id))];
    }
}
