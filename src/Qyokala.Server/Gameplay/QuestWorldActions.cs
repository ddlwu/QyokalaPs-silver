using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Quests
{
    private WorldClock? clockService;
    public WorldClock Clock { get => clockService ??= new(catalog, db, content, role, () => CurrentMap); set => clockService = value; }
    private static long Nonnegative(string value)
    {
        if (value.Length is < 1 or > 15 || !value.All(char.IsAsciiDigit) || !long.TryParse(value, out var number))
            throw new ArgumentException("Authored server action parameter is not a nonnegative integer.");
        return number;
    }
    private static long[] FunctionIds(string value)
    {
        if (value.Length is < 1 or > 4096) throw new ArgumentException("Authored function list exceeds bound.");
        var ids = value.Split('#').Select(Positive).ToArray();
        if (ids.Length > 128 || ids.Any(id => id > uint.MaxValue) || ids.Distinct().Count() != ids.Length)
            throw new ArgumentException("Authored function list has duplicate or invalid identities.");
        return ids;
    }
    public long[] DisabledFunctions() => db.Query("SELECT DISTINCT system FROM qy_quest_function WHERE role=$p0 ORDER BY system", role).Select(r => r.I("system")).ToArray();
    private Envelope FunctionsChanged() => R("SC_DISABLE_FUNCTION_LIST_UPDATE_NTF", ("system_id_list", DisabledFunctions()));
    public List<Envelope>? FunctionRequest(string name) => name == "CS_DISABLE_FUNCTION_LIST" ? [R("SC_DISABLE_FUNCTION_LIST", ("result", 0), ("system_id_list", DisabledFunctions()))] : null;
    private List<Envelope> RestrictFunctions(long kind, long task, long[] ids, bool restrict)
    {
        foreach (var id in ids)
        {
            if (restrict) db.Execute("INSERT OR IGNORE INTO qy_quest_function VALUES($p0,$p1,$p2,$p3)", role, kind, task, id);
            else db.Execute("DELETE FROM qy_quest_function WHERE role=$p0 AND type=$p1 AND task=$p2 AND system=$p3", role, kind, task, id);
        }
        return [FunctionsChanged()];
    }
    private List<Envelope> ReleaseTaskFunctions(long kind, long task)
        => db.Execute("DELETE FROM qy_quest_function WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task) == 0 ? [] : [FunctionsChanged()];
    private List<Envelope> SelectQuestSavepoint(Message action)
    {
        var id = Positive(action.Text("server_param2"));
        if (!content.Systems.Savepoints.TryGetValue(id, out var point) || !content.Maps.TryGetValue(point.I("MapID"), out var map) || map.I("WorldID") <= 0)
            throw new ArgumentException("Authored quest savepoint is unavailable.");
        if (action.Text("server_param1").Length != 0 && (!content.Maps.TryGetValue(Positive(action.Text("server_param1")), out var specified) || specified.I("WorldID") != map.I("WorldID")))
            throw new ArgumentException("Authored quest savepoint differs from its specified world.");
        db.Execute("INSERT OR IGNORE INTO qy_savepoint VALUES($p0,$p1)", role, id);
        db.Execute("INSERT INTO qy_savepoint_current VALUES($p0,$p1,$p2) ON CONFLICT(role,world) DO UPDATE SET id=excluded.id", role, map.I("WorldID"), id);
        // Some authored selections happen in a parallel world before returning to the selected savepoint's world.
        if (CurrentMap == null || content.Maps[CurrentMap.Value].I("WorldID") != map.I("WorldID")) return [];
        return [R("SC_SAVEPOINT_UNLOCK", ("result", 0), ("savepoint_id", id)), R("SC_SAVEPOINT_SYNC", ("result", 0), ("savepoint_id", id))];
    }
    private static long[] TransformVector(string value, bool rotation)
    {
        if (value.Length is < 1 or > 256) throw new ArgumentException("Authored transform exceeds bound.");
        var fields = value.Split(',');
        if (fields.Length != 3) throw new ArgumentException("Authored transform must have three coordinates.");
        return fields.Select(field =>
        {
            if (!double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || Math.Abs(number) > (rotation ? 360 : WorldPosition.Limit))
                throw new ArgumentException("Authored transform contains an invalid coordinate.");
            return checked((long)Math.Round(number, MidpointRounding.AwayFromZero));
        }).ToArray();
    }
    private void StageSpawn(long kind, long task, Message action)
    {
        var target = Positive(action.Text("server_param1"));
        if (!content.Travel.LoadableMaps.Contains(target)) throw new ArgumentException("Authored spawn map is not loadable in this build.");
        var p = TransformVector(action.Text("server_param2"), false); var r = TransformVector(action.Text("server_param3"), true);
        // A spawn instruction does not itself authorize travel or move the current character.
        db.Execute("INSERT INTO qy_quest_spawn VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6,$p7,$p8,$p9,$p10,0) ON CONFLICT(role,map) DO UPDATE SET type=excluded.type,task=excluded.task,action=excluded.action,x=excluded.x,y=excluded.y,z=excluded.z,pitch=excluded.pitch,yaw=excluded.yaw,roll=excluded.roll,active=0", role, target, kind, task, action.I("ID"), p[0], p[1], p[2], r[0], r[1], r[2]);
    }
    public void ActivateSpawn(long map)
    {
        // Called only after the application's normal map admission checks; retries are idempotent.
        db.Execute("UPDATE qy_quest_spawn SET active=1 WHERE role=$p0 AND map=$p1", role, map);
    }
    public Message? ActiveSpawn(long map)
    {
        var row = db.Query("SELECT type,task,action,x,y,z,pitch,yaw,roll FROM qy_quest_spawn WHERE role=$p0 AND map=$p1 AND active=1", role, map).SingleOrDefault();
        if (row == null) return null;
        var definition = content.Action(row.I("type"), row.I("action"));
        if (definition?.I("server_target_type") != 44 || content.Step(row.I("type"), definition.I("origin_step"))?.I("origin_task_id") != row.I("task") || Positive(definition.Text("server_param1")) != map ||
            !TransformVector(definition.Text("server_param2"), false).SequenceEqual(new[] { row.I("x"), row.I("y"), row.I("z") }) ||
            !TransformVector(definition.Text("server_param3"), true).SequenceEqual(new[] { row.I("pitch"), row.I("yaw"), row.I("roll") }) ||
            db.Query("SELECT 1 FROM qy_quest_effect WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, row.I("type"), row.I("task"), row.I("action")).Length != 1)
            throw new ProtocolException("Stored quest spawn differs from its authored transform and committed effect.");
        return Of(("position", Of(("x", row.I("x")), ("y", row.I("y")), ("z", row.I("z")))), ("rotation", Of(("x", row.I("pitch")), ("y", row.I("yaw")), ("z", row.I("roll")))), ("source", "authored_quest_spawn"));
    }
    public void ConsumeSpawn(long map) => db.Execute("DELETE FROM qy_quest_spawn WHERE role=$p0 AND map=$p1 AND active=1", role, map);
    public void DiscardSpawn(long map) => db.Execute("DELETE FROM qy_quest_spawn WHERE role=$p0 AND map=$p1", role, map);
    private bool ApplyWorldAction(string operation, long kind, long task, Message action, bool applied, List<Envelope> output)
    {
        switch (operation)
        {
            case "grant_task_gift_quota":
                return applied;
            case "wait_task_gift":
                return Affinity.HasQuestGift(kind, task, Positive(action.Text("server_param1")));
            case "wait_case_stage_identity":
                var stage = Positive(action.Text("server_param1"));
                if (!content.Cases.Stages.TryGetValue(stage, out var definition)) throw new ArgumentException("Authored case stage is unavailable.");
                return Cases.HasFinishedStage(definition.I("CaseID"), stage);
            case "set_world_time":
                var minutes = Nonnegative(action.Text("server_param1"));
                if (!applied) output.AddRange(Clock.ApplyQuest(minutes: minutes));
                return true;
            case "set_world_weather":
                var weather = Positive(action.Text("server_param1"));
                if (!applied) output.AddRange(Clock.ApplyQuest(weather: weather));
                return true;
            case "select_savepoint":
                if (!applied) output.AddRange(SelectQuestSavepoint(action));
                return true;
            case "stage_spawn_transform":
                if (!applied) StageSpawn(kind, task, action);
                return true;
            case "restrict_functions": case "release_functions":
                var ids = FunctionIds(action.Text("server_param1"));
                if (!applied) output.AddRange(RestrictFunctions(kind, task, ids, operation == "restrict_functions"));
                return true;
            case "begin_quest":
                var child = Positive(action.Text("server_param1")); var childKind = Positive(action.Text("server_param2"));
                if (child == task && childKind == kind || !content.Tasks.ContainsKey((childKind, child))) throw new ArgumentException("Authored quest reference is invalid.");
                if (!applied && Data(childKind, child) == null) output.Add(Notification(Begin(childKind, child), "ETASK_ACTION_UPDATE_TYPE_NEW"));
                return true;
            case "wait_letter_reply":
                return Letters.Replied(Positive(action.Text("server_param1")), Nonnegative(action.Text("server_param2")));
            case "wait_letter_read":
                return Letters.Read(Positive(action.Text("server_param1")));
            default: throw new ProtocolException("Unrecognized configured quest operation");
        }
    }
}
