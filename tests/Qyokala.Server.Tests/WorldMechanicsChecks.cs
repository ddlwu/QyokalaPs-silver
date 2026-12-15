using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class WorldMechanicsChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001, subregion = 100001001002, mind = 212001001001;
        var path = Path.Combine(temp, "world-mechanics.sqlite3");
        var now = DateTimeOffset.Parse("2026-12-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            _ = new GameApplication(catalog, db, content, 93, 32014);
            var position = new WorldPosition(db, content, role) { CurrentMap = city };
            var location = Of(("x", 154767), ("y", 39095), ("z", 32214));
            position.Sync(Of(("map_id", subregion), ("location", location)));
            check(position.Position(city)!.Child("position").I("x") == 154767 && position.Position(subregion)!.Child("position").I("x") == 154767, "Same-world subregion location persists under both authenticated and reported logical map IDs");
            var before = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY map")); var rejected = false;
            try { position.Sync(Of(("map_id", 211001001001L), ("location", location))); } catch (ProtocolException) { rejected = true; }
            check(rejected && before == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY map")), "A different world cannot overwrite position even when it shares the same physical level");
            rejected = false;
            try { position.Sync(Of(("map_id", subregion), ("location", Of(("x", WorldPosition.Limit + 1))))); } catch (ProtocolException) { rejected = true; }
            check(rejected && before == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY map")), "Out-of-bound alias coordinates roll back without changing either location row");
            var clock = new WorldClock(catalog, db, content, role, () => city, () => now);
            Message Align() => catalog.Decode(clock.Handle("CS_GAMETIME_ALIGN_REQ", new())!.Single());
            Message Set(Message value) => catalog.Decode(clock.Handle("CS_GAMETIME_SETUP_REQ", value)!.Single());
            check(content.WorldMechanics.GameTimeRate == 15 && content.WorldMechanics.WeatherTypes.SetEquals(new long[] { 1, 2, 3, 4 }), "Environment rate and weather identities match the recovered build metadata");
            var first = Align(); now = now.AddSeconds(4);
            check(Align().I("cur_time") == (first.I("cur_time") + 1) % 1440, "Persistent world clock advances one game minute per four real seconds at the authored 15x rate");
            check(Set(Of(("slip_to_time", 1560), ("weather", 2))).I("result") == 0 && Align().I("cur_time") == 120 && Align().I("cur_weather") == 2, "Native forward-across-midnight requests preserve their wire value and normalize the persistent minute");
            before = Convert.ToHexString(db.Setting("world_clock_" + role));
            check(Set(Of(("slip_to_time", 2880), ("weather", 2))).I("result") != 0 && Set(Of(("slip_to_time", 10), ("weather", 999))).I("result") != 0 && before == Convert.ToHexString(db.Setting("world_clock_" + role)), "Invalid weather and over-two-day requests cannot mutate clock state");
            var reason = catalog.Enum("EnmGameTimeLockReason", "ENM_GAME_TIME_LOCK_REASON_TRACKED_TASK");
            check(Set(Of(("slip_to_time", 600), ("weather", 3), ("lock", reason))).I("result") == catalog.Code("ENM_TEXT_TASK_TRACK_NOT_TRACKED"), "Tracked-task clock lock requires an actual unfinished tracked quest");
            var quest = content.Profile.Child("initial_quest");
            db.Execute("INSERT INTO offline_quest_track VALUES($p0,$p1,$p2,$p3)", role, city, quest.I("task_type"), quest.I("task_id"));
            check(Set(Of(("slip_to_time", 600), ("weather", 3), ("lock", reason))).I("lock") == reason, "Clock setup returns the exact native oneof lock reason");
            now = now.AddHours(2);
            check(Align().I("cur_time") == 600 && Set(Of(("slip_to_time", 700), ("weather", 1))).I("result") != 0, "Tracked clock lock freezes progression and rejects unqualified manual changes");
            check(Set(Of(("slip_to_time", 600), ("weather", 0), ("unlock", reason))).I("result") == 0 && Align().I("cur_weather") == 3, "Unlock preserves a valid weather when the native request delegates selection to the server");
            now = now.AddSeconds(4); var advanced = Align().I("cur_time"); now = now.AddMinutes(-10);
            check(Align().I("cur_time") == advanced, "Wall-clock rollback cannot rewind the last observed world time");
            var economy = new Economy(catalog, db, content, role); var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
            Message VehicleData() => catalog.Decode(economy.Handle("CS_VEHICLE_DATA_REQ", new())!.Single());
            var baseline = VehicleData();
            check(baseline.Child("vehicle_data").Rows("owned").Length == 0 && baseline.Child("vehicle_data").Rows("unowned").Single().I("id") == 1001, "Vehicle catalog distinguishes an unowned native template from actual vehicle instances");
            var grant = economy.Grant(22300002, 1, "fixture:vehicle", gm); var added = catalog.Decode(grant.Single(r => r.Command == catalog.Ids["SC_VEHICLE_ADD_NOTIFY"])).Child("new_one");
            var uid = added.I("uid");
            check(uid > 0 && added.I("id") == 1001 && added.Numbers("skin_ids").SequenceEqual(new long[] { 201001002 }) && economy.OwnedQuantity(22300002) == 1, "Authored vehicle-skin reward creates one owned vehicle instance and emits a native add notification");
            check(economy.Grant(22300002, 1, "fixture:vehicle-retry", gm).Count == 0 && db.Query("SELECT * FROM qy_vehicle").Length == 1, "Duplicate vehicle-skin grants cannot create another instance or unlock notification");
            check(catalog.Decode(economy.Handle("CS_VEHICLE_CHANGE_REQ", Of(("uid", uid), ("skin_id", 201001003)))!.Single()).I("result") != 0 && catalog.Decode(economy.Handle("CS_VEHICLE_CHANGE_REQ", Of(("uid", uid + 100), ("skin_id", 201001002)))!.Single()).I("result") != 0, "Vehicle changes reject unowned skins and foreign instance IDs");
            var skinGrant = economy.Grant(22300003, 1, "fixture:second-skin", gm);
            check(catalog.Decode(skinGrant.Single(r => r.Command == catalog.Ids["SC_VEHICLE_SKIN_ADD_NOTIFY"])).I("uid") == uid, "A second skin updates the existing vehicle instance through the native skin notification");
            check(catalog.Decode(economy.Handle("CS_VEHICLE_CHANGE_REQ", Of(("uid", uid), ("skin_id", 201001003)))!.Single()).I("result") == 0 && VehicleData().Child("equipped").I("skin_id") == 201001003, "Owned vehicle skin selection persists and is returned by the complete native snapshot");
            rejected = false;
            try { economy.Exchange([], [(22300001, 1), (long.MaxValue, 1)], "fixture:vehicle-rollback", gm); } catch (ArgumentException) { rejected = true; }
            check(rejected && economy.OwnedQuantity(22300001) == 0 && db.Query("SELECT * FROM qy_vehicle").Length == 1, "A later failed grant rolls back an earlier vehicle-skin unlock in the same reward transaction");
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, db, content, role);
            check(catalog.Decode(economy.Handle("CS_VEHICLE_DATA_REQ", new())!.Single()).Child("equipped").I("skin_id") == 201001003, "Equipped vehicle and skin ownership survive a database reopen");
            var clock = new WorldClock(catalog, db, content, role, () => city, () => now);
            check(catalog.Decode(clock.Handle("CS_GAMETIME_ALIGN_REQ", new())!.Single()).I("cur_time") == 601, "Clock anchor and rollback protection survive a backend restart");
        }
        using (var db = new ProfileStore(Path.Combine(temp, "mind-palace-travel.sqlite3"), Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 94, 32014);
            db.Execute("UPDATE offline_quest SET finished=1 WHERE role=$p0", role); app.Quests.Begin(1, 11002); db.Execute("UPDATE offline_quest SET step=11002008 WHERE role=$p0 AND type=1 AND task=11002", role); db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", city, role);
            List<Envelope> Call(string name, Message value) { var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), value)))!; }
            Message Reply(List<Envelope> rows, string name) => catalog.Decode(rows.Single(r => r.Command == catalog.Ids[name]));
            Message Enter(long map) => Of(("role_id", role), ("map_id", map));
            Call("CS_ACCOUNT_LOGIN", new()); Call("CS_ROLE_LOGIN", Of(("role_id", role))); Call("CS_ENTER_MAP", Enter(city)); Call("CS_FIN_ENTER_MAP", Enter(city));
            Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", Of(("x", 154767), ("y", 39095), ("z", 32214)))));
            check(content.Travel.LoadableMaps.Contains(mind) && app.Quests.AuthorizesMapTravel(city, mind), "Verified Mind Palace package and current authored city quest jointly authorize the previously rejected destination");
            var mindEntry = Enter(mind); mindEntry["map_type"] = catalog.Enum("EnmMapType", "ENM_MAP_PARALLEL_WORLD"); mindEntry["next_return_pos"] = catalog.Enum("EnmReturnPos", "ENM_RETURN_POS_USE");
            var entry = Call("CS_ENTER_MAP", mindEntry);
            check(Reply(entry, "SC_ENTER_MAP").I("result") == 0 && Reply(entry, "SC_MAP_READY_NTF").I("map_id") == mind, "Native Mind Palace entry now produces accepted and map-ready responses instead of error 207");
            var pointsBefore = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_savepoint_current ORDER BY role,world"));
            check(Reply(Call("CS_SAVEPOINT_SYNC", Of(("savepoint_id", 12020019))), "SC_SAVEPOINT_SYNC").I("result") == 0 && pointsBefore == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_savepoint_current ORDER BY role,world")), "Observed late source-world savepoint sync is acknowledged during travel without changing the pending destination or stored point");
            var arrived = Reply(Call("CS_FIN_ENTER_MAP", Enter(mind)), "SC_FIN_ENTER_MAP");
            check(arrived.I("result") == 0 && app.Position.CurrentMap == mind && db.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map") == mind, "Confirmed Mind Palace arrival commits the correct map and authenticated position scope");
            check(arrived.I("world_map_id") == city && arrived.Child("role_info").Child("map_info").I("current_weather") > 0, "Parallel map response retains the actual main-world map and populates native environment state");
            app.Quests.Begin(1, 91001);
            check(Reply(Call("CS_TASK_TRACK_REQ", Of(("world_map_id", 212), ("task", Of(("task_type", 1), ("task_id", 91001))))), "SC_TASK_TRACK_RSP").I("result") == 0, "Captured Mind Palace tutorial tracking uses the admitted parallel world's native ID 212 even though C_WorldData has no row for it");
            check(Reply(Call("CS_TASK_TRACK_REQ", Of(("world_map_id", 999999), ("task", Of(("task_type", 1), ("task_id", 91001))))), "SC_TASK_TRACK_RSP").I("result") != 0, "Parallel tracking admission still rejects an unknown world ID");
            check(Reply(Call("CS_ENTER_MAP", Enter(211001001001)), "SC_ENTER_MAP").I("result") != 0, "A parallel return token cannot authorize another world sharing the city's physical level");
            var rootEntry = Call("CS_ENTER_MAP", Enter(city));
            check(Reply(rootEntry, "SC_ENTER_MAP").I("result") == 0 && Reply(rootEntry, "SC_MAP_READY_NTF").Child("last_logout_location").I("x") == 154767, "Mind Palace can return to its previously entered main world without an unrelated quest destination or admin unlock");
            check(Reply(Call("CS_FIN_ENTER_MAP", Enter(city)), "SC_FIN_ENTER_MAP").I("world_map_id") == city && db.Setting("parallel_return_" + role).Length != 0, "Position-preserving return retains its entry snapshot until location acknowledgement");
            Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", Of(("x", 154767), ("y", 39095), ("z", 32214)))));
            check(db.Setting("parallel_return_" + role).Length == 0, "Matching world position acknowledges and clears the durable return snapshot");
            check(!content.Travel.LoadableMaps.Contains(510001001001), "Directory presence alone does not expose a client test map without an authored story destination");
        }
        using (var db = new ProfileStore(Path.Combine(temp, "parallel-return-reconnect.sqlite3"), Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 95, 32014);
            db.Execute("UPDATE offline_quest SET finished=1 WHERE role=$p0", role); app.Quests.Begin(1, 11002); db.Execute("UPDATE offline_quest SET step=11002008 WHERE role=$p0 AND type=1 AND task=11002", role); db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", city, role);
            List<Envelope> Call(string name, Message value) { var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), value)))!; }
            Message Reply(List<Envelope> rows, string name) => catalog.Decode(rows.Single(r => r.Command == catalog.Ids[name]));
            Message Enter(long map) => Of(("role_id", role), ("map_id", map));
            void Login() { Call("CS_ACCOUNT_LOGIN", new()); Call("CS_ROLE_LOGIN", Of(("role_id", role))); }
            Login(); Call("CS_ENTER_MAP", Enter(city)); Call("CS_FIN_ENTER_MAP", Enter(city));
            Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", Of(("x", 154767), ("y", 39095), ("z", 32214)))));
            var request = Enter(mind); request["next_return_pos"] = catalog.Enum("EnmReturnPos", "ENM_RETURN_POS_NO_USE");
            Call("CS_ENTER_MAP", request);
            app = new(catalog, db, content, 96, 32014); Login();
            check(Reply(Call("CS_ENTER_MAP", Enter(mind)), "SC_ENTER_MAP").I("result") == 0 && Reply(Call("CS_FIN_ENTER_MAP", Enter(mind)), "SC_FIN_ENTER_MAP").I("world_map_id") == city, "Reconnect during parallel entry retains its authored destination and main-world identity");
            var returning = Reply(Call("CS_ENTER_MAP", Enter(city)), "SC_MAP_READY_NTF");
            check(returning.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_DEFAULT_POS") && returning.Child("last_logout_location").Count == 0, "Native NO_USE return mode suppresses the cached world location instead of replaying the old spawn");
            app = new(catalog, db, content, 97, 32014); Login();
            check(Reply(Call("CS_ENTER_MAP", Enter(city)), "SC_ENTER_MAP").I("result") == 0 && Reply(Call("CS_FIN_ENTER_MAP", Enter(city)), "SC_FIN_ENTER_MAP").I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_DEFAULT_POS") && db.Setting("parallel_return_" + role).Length != 0, "Reconnect during a NO_USE return preserves default spawning until a new world location is confirmed");
            Call("CS_LOCATION_SYNC", Of(("map_id", subregion), ("location", Of(("x", 155000), ("y", 39100), ("z", 32214)))));
            check(db.Setting("parallel_return_" + role).Length == 0 && app.Position.Position(city)!.Child("position").I("x") == 155000, "Accepted logical-region location confirms the return and replaces the old world position");
            db.SetSetting("parallel_return_" + role, "{\"world\":100001001001,\"parallel\":211001001001,\"mode\":1}"u8.ToArray());
            var rejected = false;
            try { app = new(catalog, db, content, 98, 32014); Login(); } catch (ProtocolException) { rejected = true; }
            check(rejected && db.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map") == city, "Invalid persisted parallel context cannot authorize a different main world or mutate the committed map");
        }
    }
}
