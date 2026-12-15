namespace Qyokala.Server.Gameplay;

public sealed partial class Quests
{
    public bool HasStagedSpawn(long map) => db.Query("SELECT 1 FROM qy_quest_spawn WHERE role=$p0 AND map=$p1", role, map).Length != 0;
    public bool HasUnfinishedWorkInMap(long map) => UnfinishedWorkInMap(map).Length != 0;
    public Qyokala.Server.Protocol.Message[] UnfinishedWorkInMap(long map)
    {
        if (!content.Maps.TryGetValue(map, out var definition)) return [];
        return db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND activated=1 AND finished=0 LIMIT 2048", role).Where(q =>
            (content.Step(q.I("type"), q.I("step"))?.Numbers("actions") ?? []).Select(id => content.Action(q.I("type"), id)).Any(a => a?.Flag("necessary") == true && (a.I("MapID") == map || a.I("MapID") == definition.I("WorldID"))))
            .Select(q => Qyokala.Server.Protocol.Message.Of(("type", q.I("type")), ("task", q.I("task")))).ToArray();
    }
    public bool HasAuthoredParallelExit(long source, long target)
    {
        if (!content.Maps.TryGetValue(source, out var map)) return false;
        var destination = target.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var q in db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND activated=1 AND finished=0 LIMIT 2048", role))
        {
            var kind = q.I("type"); var task = q.I("task"); var current = q.I("step");
            var steps = content.Tasks[(kind, task)].Numbers("steps"); var index = Array.IndexOf(steps, current);
            if (index < 0) throw new Qyokala.Server.Protocol.ProtocolException("Parallel-exit quest step is outside its task");
            foreach (var id in content.Step(kind, current)!.Numbers("actions"))
            {
                var action = content.Action(kind, id)!;
                if (action.I("MapID") != map.I("WorldID") && action.I("MapID") != source) continue;
                if (action.I("target_type") == 1011 || action.I("target_type") is 1002 or 1021 && action.Text("client_param1") == destination) return true;
            }
            if (index == 0) continue;
            foreach (var id in content.Step(kind, steps[index - 1])!.Numbers("actions"))
            {
                var action = content.Action(kind, id)!;
                if (action.I("target_type") != 1011 || action.I("MapID") != map.I("WorldID") && action.I("MapID") != source) continue;
                if (db.Query("SELECT 1 FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3 AND progress=1", role, kind, task, id).Length == 1) return true;
            }
        }
        return false;
    }
}
