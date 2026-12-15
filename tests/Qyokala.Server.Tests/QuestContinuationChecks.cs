using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class QuestContinuationChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001;
        long WorldMap(Message action) => content.Travel.LoadableMaps.First(map => content.Maps[map].I("WorldID") == action.I("MapID"));
        long Stage(ProfileStore db, Quests quests, long id, long kind = 1)
        {
            var definition = content.Action(kind, id)!; var task = content.Step(kind, definition.I("origin_step"))!.I("origin_task_id");
            quests.Begin(kind, task); db.Execute("UPDATE offline_quest SET step=$p0,activated=1 WHERE role=$p1 AND type=$p2 AND task=$p3", definition.I("origin_step"), role, kind, task);
            quests.CurrentMap = WorldMap(definition); return task;
        }
        List<Envelope> Report(Quests quests, long id, long kind = 1, long progress = 1) => quests.Handle("CS_TASK_ACTION_UPDATE", Of(("task_type", kind), ("action_id", id), ("progress", progress)))!;
        void Scenario(string name, Action<ProfileStore, Economy, Quests, string> run)
        {
            var path = Path.Combine(temp, "quest-continuation-" + name + ".sqlite3");
            using var db = new ProfileStore(path, Path.Combine(data, "schema.sql"));
            _ = new GameApplication(catalog, db, content, 109, 32014); db.Execute("DELETE FROM offline_quest");
            var economy = new Economy(catalog, db, content, role); var quests = new Quests(catalog, db, content, role, economy) { CurrentMap = city };
            run(db, economy, quests, path);
            check(db.Query("PRAGMA foreign_key_check").Length == 0 && db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Quest continuation integrity: " + name);
        }
        var added = new long[] { 18, 26, 31, 37, 41, 44, 47, 48, 49, 50 };
        check(added.All(content.QuestActions.Handles) && content.QuestActions.Rules.Values.Where(r => added.Contains(r.I("type"))).All(r => !r.Flag("runtime_verified")), "Added mappings are executable and explicitly await gameplay verification");
        foreach (var action in content.Actions.Values.Where(a => a.I("server_target_type") == 18))
            check(content.Cases.Stages.ContainsKey(long.Parse(action.Text("server_param1"), System.Globalization.CultureInfo.InvariantCulture)), "Stage-only quest wait resolves an actual current-build case stage: " + action.I("ID"));
        Scenario("case-stage", (db, economy, quests, path) =>
        {
            Stage(db, quests, 1100322000);
            check(catalog.Decode(Report(quests, 1100322000)[0]).I("progress") == 0, "Type-18 stage wait rejects a forged completion flag");
            quests.Cases.Unlock(1002); foreach (var id in new long[] { 1002201, 1002202, 1002203 }) quests.Cases.GrantClue(id);
            quests.Cases.Handle("CS_CASE_CLUE_PUT", Of(("clues", new long[] { 1002201, 1002202, 1002203 }.Select(id => Of(("clue_id", id), ("node_id", content.Cases.ClueUi[id].Numbers("NodeID")[0]))).ToArray())));
            check(catalog.Decode(Report(quests, 1100322000)[0]).I("progress") == 1, "Type-18 wait advances after the actual case deduction commits");
        });
        Scenario("clock", (db, economy, quests, path) =>
        {
            var now = DateTimeOffset.Parse("2026-12-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
            var clock = new WorldClock(catalog, db, content, role, () => quests.CurrentMap, () => now); quests.Clock = clock;
            var action = content.Actions.First(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 26 && p.Value.I("MapID") == 100).Value;
            Stage(db, quests, action.I("ID"));
            var output = Report(quests, action.I("ID")); var notification = output.Single(e => catalog.Commands[e.Command].Name == "SC_GAMETIME_SLIP_NTF");
            check(catalog.Decode(notification).I("slip_to_time") == long.Parse(action.Text("server_param1"), System.Globalization.CultureInfo.InvariantCulture), "Quest time uses authored minute units and the native time-change notification");
            now = now.AddSeconds(4); var before = clock.MapInfo().I("current_gametime");
            check(Report(quests, action.I("ID")).Count == 1 && clock.MapInfo().I("current_gametime") == before, "A retried clock effect cannot rewind an already advancing clock");
            var weather = content.Actions.First(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 37).Value;
            Stage(db, quests, weather.I("ID")); var weatherChange = Report(quests, weather.I("ID"));
            check(weatherChange.Any(e => catalog.Commands[e.Command].Name == "SC_GAMETIME_SLIP_NTF" && catalog.Decode(e).I("cur_weather") == 2) && clock.MapInfo().I("current_gametime") == before, "Derived weather action preserves the current minute and emits native weather state");
            var timeBefore = Convert.ToHexString(db.Setting("world_clock_" + role)); var rejected = false;
            try { clock.ApplyQuest(minutes: 1440, weather: 2); } catch (ArgumentException) { rejected = true; }
            check(rejected && timeBefore == Convert.ToHexString(db.Setting("world_clock_" + role)), "Invalid authored time cannot partly change weather or clock state");
        });
        Scenario("savepoints", (db, economy, quests, path) =>
        {
            foreach (var a in content.Actions.Where(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 31).Select(p => p.Value))
            {
                Stage(db, quests, a.I("ID")); var output = Report(quests, a.I("ID")); var id = long.Parse(a.Text("server_param2"), System.Globalization.CultureInfo.InvariantCulture);
                var world = content.Maps[content.Systems.Savepoints[id].I("MapID")].I("WorldID");
                check(catalog.Decode(output[0]).I("progress") == 1 && db.Query("SELECT id FROM qy_savepoint_current WHERE role=$p0 AND world=$p1", role, world).Single().I("id") == id, "Quest savepoint selection uses its destination world: " + a.I("ID"));
                check(quests.CurrentMap != null && (content.Maps[quests.CurrentMap.Value].I("WorldID") == world || output.All(e => catalog.Commands[e.Command].Name is not ("SC_SAVEPOINT_UNLOCK" or "SC_SAVEPOINT_SYNC"))), "Parallel-world selection does not publish an incompatible current-world savepoint");
            }
        });
        Scenario("spawn", (db, economy, quests, path) =>
        {
            const long id = 7011700400; Stage(db, quests, id);
            var position = new WorldPosition(db, content, role); position.Store(city, Of(("x", 100), ("y", 200), ("z", 300)));
            check(catalog.Decode(Report(quests, id)[0]).I("progress") == 1 && quests.ActiveSpawn(city) == null && position.Position(city)!.Child("position").I("x") == 100, "Authored spawn queues without teleporting, overwriting the logout location, or granting travel access");
            quests.ActivateSpawn(city); var spawn = quests.ActiveSpawn(city)!;
            check(spawn.Child("position").I("x") == 159453 && spawn.Child("rotation").I("y") == -151, "Activated spawn keeps authored centimeter position and degree rotation with deterministic rounding");
            using (var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql")))
            {
                var restored = new Quests(catalog, reopened, content, role);
                check(JsonSerializer.Serialize(restored.ActiveSpawn(city)) == JsonSerializer.Serialize(spawn), "An admitted quest spawn survives reopening before location acknowledgement");
            }
            quests.ConsumeSpawn(city); quests.ActivateSpawn(city);
            check(quests.ActiveSpawn(city) == null && db.Query("SELECT 1 FROM qy_quest_effect WHERE action=$p0", id).Length == 1, "Acknowledged quest spawn cannot reactivate from a stale queued transform");
            Stage(db, quests, id); db.Execute("DELETE FROM offline_quest_action WHERE action=$p0", id); Report(quests, id);
            check(db.Query("SELECT * FROM qy_quest_spawn").Length == 0, "Rewound quest progress cannot repeat a consumed spawn effect");
            var definition = content.Action(1, id)!; var original = definition["server_param2"];
            try
            {
                definition["server_param2"] = "NaN,1,2"; db.Execute("DELETE FROM qy_quest_effect WHERE action=$p0", id); db.Execute("DELETE FROM offline_quest_action WHERE action=$p0", id);
                check(catalog.Decode(Report(quests, id)[0]).I("progress") == 0 && db.Query("SELECT * FROM qy_quest_spawn").Length == 0 && position.Position(city)!.Child("position").I("x") == 100, "Non-finite authored transform remains pending without partially updating scene state");
            }
            finally { definition["server_param2"] = original; }
        });
        Scenario("functions", (db, economy, quests, path) =>
        {
            var starts = content.Actions.Where(p => p.Key.Type == 2 && p.Value.I("server_target_type") == 47).Select(p => p.Value).Take(2).ToArray();
            var tasks = starts.Select(a => Stage(db, quests, a.I("ID"), 2)).ToArray();
            foreach (var a in starts) { Stage(db, quests, a.I("ID"), 2); Report(quests, a.I("ID"), 2); }
            check(quests.DisabledFunctions().SequenceEqual(new long[] { 160001, 160002 }), "Overlapping authored puzzle restrictions expose the native complete function set");
            using (var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql")))
                check(new Quests(catalog, reopened, content, role).DisabledFunctions().SequenceEqual(quests.DisabledFunctions()), "Function restrictions survive reconnect with independent quest ownership");
            for (var index = 0; index < starts.Length; index++)
            {
                var end = content.Actions.First(p => p.Key.Type == 2 && p.Value.I("server_target_type") == 48 && content.Step(2, p.Value.I("origin_step"))!.I("origin_task_id") == tasks[index]).Value;
                Stage(db, quests, end.I("ID"), 2); var output = Report(quests, end.I("ID"), 2);
                var expected = index == 0 ? new long[] { 160001, 160002 } : [];
                check(quests.DisabledFunctions().SequenceEqual(expected) && output.Any(e => catalog.Commands[e.Command].Name == "SC_DISABLE_FUNCTION_LIST_UPDATE_NTF" && catalog.Decode(e).Numbers("system_id_list").SequenceEqual(expected)), "Puzzle release preserves other owners and sends a complete native set");
            }
        });
        Scenario("namespaced-child", (db, economy, quests, path) =>
        {
            const long id = 8010100600; Stage(db, quests, id); Report(quests, id);
            check(quests.Data(1, 80107) is { Finished: false }, "Namespaced begin starts the authored child without finishing its story");
            var first = quests.Data(1, 80107)!.Value.Data.Child("current_step").I("step_id");
            db.Execute("DELETE FROM offline_quest_action WHERE action=$p0", id); Stage(db, quests, id); Report(quests, id);
            check(quests.Data(1, 80107)!.Value.Data.Child("current_step").I("step_id") == first && db.Query("SELECT 1 FROM offline_quest WHERE task=80107 AND type=1").Length == 1, "Repeated namespaced begin preserves existing child progression");
        });
        LetterChecks.Run(catalog, content, data, temp, check);
        QuestSpawnFlowChecks.Run(catalog, content, data, temp, check);
        var audit = Qyokala.Server.ContentCommands.Audit(content);
        check(audit.Child("counts").I("server_action_types_implemented") == 25 && audit.Child("counts").I("server_action_types_pending") == 12, "Measured quest coverage separates 25 handlers from 12 unresolved types");
        foreach (var pending in audit.Rows("server_action_types").Where(r => !r.Flag("implemented")))
            check(pending.Text("pending_reason").Length > 0 && pending.Text("next_evidence").Length > 0, "Every unresolved quest type has an explicit blocker and next evidence: " + pending.I("type"));
    }
}
