using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class QuestSpawnFlowChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001;
        using var db = new ProfileStore(Path.Combine(temp, "quest-spawn-flow.sqlite3"), Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 111, 32014);
        var spawnAction = content.Action(1, 7011700400)!;
        var source = content.Travel.LoadableMaps.First(id => content.Maps[id].I("WorldID") == spawnAction.I("MapID"));
        db.Execute("DELETE FROM offline_quest"); db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", source, role);
        Envelope Request(string name, Message value) => new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), value));
        List<Envelope> Send(string name, Message value) => app.Process(Request(name, value))!;
        Message Reply(List<Envelope> replies, string name) => catalog.Decode(replies.Single(r => r.Command == catalog.Ids[name]));
        Message Entry(long target, long savepoint = 0)
        {
            var entry = Of(("role_id", role), ("map_id", target));
            if (savepoint != 0) entry["savepoint_id"] = savepoint;
            return entry;
        }
        Send("CS_ACCOUNT_LOGIN", new()); Send("CS_ROLE_LOGIN", Of(("role_id", role)));
        Send("CS_ENTER_MAP", Entry(source)); Send("CS_FIN_ENTER_MAP", Entry(source));
        app.Quests.Begin(1, 70117);
        db.Execute("UPDATE offline_quest SET step=70117004 WHERE type=1 AND task=70117 AND role=$p0", role);
        Send("CS_TASK_ACTION_UPDATE", Of(("task_type", 1), ("action_id", 7011700400L), ("progress", 1)));
        var old = Of(("x", 100), ("y", 200), ("z", 300)); app.Position.Store(city, old);
        var accepted = Send("CS_ENTER_MAP", Entry(city));
        var ready = Reply(accepted, "SC_MAP_READY_NTF");
        check(ready.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_POSITION") && ready.Child("last_logout_location").I("x") == 159453, "Admitted native entry uses the staged authored position instead of the previous logout point");
        check(Reply(Send("CS_ENTER_MAP", Entry(city)), "SC_MAP_READY_NTF").Child("last_logout_location").I("x") == 159453, "Map-entry retry preserves the same admitted quest transform");
        var wrong = Reply(Send("CS_ENTER_MAP", Entry(211001001001)), "SC_ENTER_MAP");
        check(wrong.I("result") != 0 && app.Quests.ActiveSpawn(city) != null, "A pending quest spawn cannot authorize a different destination");
        var arrived = Reply(Send("CS_FIN_ENTER_MAP", Entry(city)), "SC_FIN_ENTER_MAP");
        check(arrived.Child("last_logout_location").I("x") == 159453 && ready.Child("rotation").I("y") == -151 && !arrived.ContainsKey("rotation"), "Native ready notification carries authored rotation while arrival uses its actual position-only contract");
        Send("CS_LOCATION_SYNC", Of(("map_id", city), ("location", old)));
        check(app.Position.Position(city)!.Child("position").I("x") == 100 && app.Quests.ActiveSpawn(city) != null, "Late TCP location from the previous scene cannot consume or overwrite the new spawn");
        var newLocation = app.Quests.ActiveSpawn(city)!.Child("position").Copy();
        check(!app.UdpLocation(Request("CS_LOCATION_SYNC", Of(("map_id", city), ("location", old)))) && app.Quests.ActiveSpawn(city) != null, "Late UDP location is guarded by the same pending spawn acknowledgement");
        check(app.UdpLocation(Request("CS_LOCATION_SYNC", Of(("map_id", city), ("location", newLocation)))) && app.Quests.ActiveSpawn(city) == null && app.Position.Position(city)!.Child("position").I("x") == 159453, "First matching UDP location persists the new position and consumes the spawn once");
        Send("CS_LOCATION_SYNC", Of(("map_id", city), ("location", old)));
        check(app.Position.Position(city)!.Child("position").I("x") == 100, "Normal position updates resume after the scene transition is acknowledged");
        // Re-stage a second, real authored action to check explicit native point precedence.
        var second = content.Actions.First(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 44 && p.Value.Text("server_param1") == city.ToString(System.Globalization.CultureInfo.InvariantCulture) && p.Value.I("ID") != 7011700400 && p.Value.I("MapID") == 100).Value;
        var task = content.Step(1, second.I("origin_step"))!.I("origin_task_id"); app.Quests.Begin(1, task);
        db.Execute("UPDATE offline_quest SET step=$p0,activated=1 WHERE role=$p1 AND type=1 AND task=$p2", second.I("origin_step"), role, task);
        Send("CS_TASK_ACTION_UPDATE", Of(("task_type", 1), ("action_id", second.I("ID")), ("progress", 1)));
        var point = content.Systems.Savepoints.Values.First(p => content.Maps[p.I("MapID")].I("WorldID") == 100 && content.Maps[p.I("MapID")].Text("LevelPath") == content.Maps[city].Text("LevelPath"));
        db.Execute("INSERT OR IGNORE INTO qy_savepoint VALUES($p0,$p1)", role, point.I("ID"));
        var explicitEntry = Reply(Send("CS_ENTER_MAP", Entry(city, point.I("ID"))), "SC_MAP_READY_NTF");
        check(explicitEntry.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_SAVE_POINT") && app.Quests.ActiveSpawn(city) == null && db.Query("SELECT 1 FROM qy_quest_spawn WHERE role=$p0 AND map=$p1", role, city).Length == 0, "Explicit native savepoint overrides and discards a queued quest spawn");
        check(db.Query("PRAGMA foreign_key_check").Length == 0, "Quest spawn integration preserves all database foreign keys");
    }
}
