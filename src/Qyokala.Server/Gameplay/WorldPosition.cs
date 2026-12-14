using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class WorldPosition(ProfileStore db, Content content, long role)
{
    public const long Limit = 10_000_000; // Server resource bound, UE centimeters, Z up.
    public long? CurrentMap { get; set; }
    public bool AcceptsMap(long reported)
    {
        if (CurrentMap == null || !content.Maps.TryGetValue(CurrentMap.Value, out var current) || !content.Maps.TryGetValue(reported, out var incoming)) return false;
        if (reported == CurrentMap) return true;
        return content.Travel.LoadableMaps.Contains(reported) && current.I("WorldID") > 0 && current.I("WorldID") == incoming.I("WorldID") &&
            current.Text("LevelPath").Length != 0 && current.Text("LevelPath") == incoming.Text("LevelPath") &&
            !incoming.Flag("bClientOnly") && incoming.Flag("bManipulateRole");
    }
    public void Sync(Message request)
    {
        var map = request.I("map_id");
        if (!AcceptsMap(map) || !request.ContainsKey("location")) throw new ProtocolException($"Position sync map {map} differs from authenticated map {CurrentMap}, world or level, or lacks its location");
        db.Atomic(() =>
        {
            Store(CurrentMap!.Value, request.Child("location"));
            if (map != CurrentMap.Value) Store(map, request.Child("location"));
        });
    }
    public void Store(long map, Message location)
    {
        if (!content.Maps.ContainsKey(map)) throw new ProtocolException("Stored position map is unknown");
        var x = location.I("x"); var y = location.I("y"); var z = location.I("z");
        if (new[] { x, y, z }.Any(n => n < -Limit || n > Limit)) throw new ProtocolException("Position exceeds local world bound");
        db.Execute("INSERT INTO offline_position VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(role,map) DO UPDATE SET x=excluded.x,y=excluded.y,z=excluded.z WHERE x!=excluded.x OR y!=excluded.y OR z!=excluded.z", role, map, x, y, z);
    }
    public Message? Position(long map)
    {
        var row = db.Query("SELECT x,y,z FROM offline_position WHERE role=$p0 AND map=$p1", role, map).FirstOrDefault();
        if (row != null)
        {
            if (row.Values.Any(v => Convert.ToInt64(v) is < -Limit or > Limit)) throw new ProtocolException("Stored position exceeds local bound");
            return Of(("position", row), ("source", "location_sync"));
        }
        var world = content.Maps.GetValueOrDefault(map)?.I("WorldID");
        foreach (var c in content.Tables.Rows("qyokala_resume_checkpoints").Where(c => c.I("world_id") == world))
        {
            var q = db.Query("SELECT step,finished FROM offline_quest WHERE role=$p0 AND type=$p1 AND task=$p2", role, c.I("task_type"), c.I("task_id")).FirstOrDefault();
            var a = db.Query("SELECT progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, c.I("task_type"), c.I("task_id"), c.I("completed_action")).FirstOrDefault();
            if (q == null || q.Flag("finished") || !c.Numbers("valid_steps").Contains(q.I("step")) || a?.I("progress") != 1) continue;
            var p = c.List("position").Select(Convert.ToDouble).ToArray(); var r = c.List("rotation").Select(Convert.ToDouble).ToArray();
            if (p.Length != 3 || r.Length != 3 || p.Concat(r).Any(v => !double.IsFinite(v) || Math.Abs(v) > Limit)) throw new ProtocolException("Scene exit transform is invalid");
            return Of(("position", Of(("x", (long)Math.Floor(p[0])), ("y", (long)Math.Floor(p[1])), ("z", (long)Math.Floor(p[2])))), ("rotation", Of(("x", (long)Math.Round(r[0])), ("y", (long)Math.Round(r[1])), ("z", (long)Math.Round(r[2])))), ("source", "scene_exit"));
        }
        return null;
    }
}
