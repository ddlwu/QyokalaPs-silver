using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class FastTravelChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001;
        var schema = Path.Combine(data, "schema.sql");
        using var db = new ProfileStore(Path.Combine(temp, "fast-travel.sqlite3"), schema);
        List<(string Kind, Message Value)> events = [];
        var app = new GameApplication(catalog, db, content, 83, 32014, (kind, value) => events.Add((kind, value.Copy())));
        Envelope Request(string name, Message value) => new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), value));
        List<Envelope> Call(string name, Message value) => app.Process(Request(name, value))!;
        Message Reply(List<Envelope> replies, string name) => catalog.Decode(replies.Single(r => r.Command == catalog.Ids[name]));
        Message First(string name, Message value) => catalog.Decode(Call(name, value)[0]);
        Message Enter(long target, long teleport = 0, long savepoint = 0)
        {
            var result = Of(("role_id", role), ("map_id", target));
            if (teleport != 0) result["teleport_id"] = teleport;
            if (savepoint != 0) result["savepoint_id"] = savepoint;
            return result;
        }
        Message Coordinates(Message point)
        {
            var values = SystemsContent.Vector(point); return Of(("x", (long)Math.Truncate(values[0])), ("y", (long)Math.Truncate(values[1])), ("z", (long)Math.Truncate(values[2])));
        }
        string Positions() => JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY role,map"));
        db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", city, role);
        db.Execute("UPDATE offline_quest SET finished=1 WHERE role=$p0", role);
        Call("CS_ACCOUNT_LOGIN", new()); Call("CS_ROLE_LOGIN", Of(("role_id", role))); Call("CS_ENTER_MAP", Enter(city)); Call("CS_FIN_ENTER_MAP", Enter(city));
        var point = content.Travel.Teleports.Values.First(p => p.I("MapID") == city && p.I("TemplateID") != content.Travel.DefaultTeleportTemplate);
        var id = point.I("ID"); var location = Coordinates(point);
        check(content.Travel.Teleports.Count == 92 && content.Systems.Savepoints.Count == 240 && content.Travel.Subregions.Count == 20, "Fast travel loads all recovered teleport, savepoint and subregion definitions");
        check(First("CS_REQ_CHECK_TELEPORT", Of(("teleport_id", id), ("location", location))).I("result") != 0 && Positions() == "[]", "A locked point cannot approve local teleport or write a destination");
        check(First("CS_REQ_UNLOCK_TELEPORT", Of(("teleport_id", id))).I("result") != 0, "Teleport activation requires a validated nearby position");
        var range = content.Travel.TeleportTemplates[point.I("TemplateID")].I("ActivateRange"); var outside = location.Copy(); outside["x"] = outside.I("x") + range + 2;
        Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", outside)));
        check(First("CS_REQ_UNLOCK_TELEPORT", Of(("teleport_id", id))).I("result") != 0, "Activation outside the authored radius is rejected");
        Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", location)));
        check(First("CS_REQ_UNLOCK_TELEPORT", Of(("teleport_id", id))).I("result") == 0 && First("CS_REQ_UNLOCK_TELEPORT", Of(("teleport_id", id))).I("result") == 0, "Actual nearby activation persists and repeated unlock is idempotent");
        check(First("CS_REQ_CHECK_TELEPORT", Of(("teleport_id", id), ("location", location))).I("result") == 0, "An unlocked same-world point receives its native success acknowledgement");
        var beforeInvalid = Positions();
        check(First("CS_REQ_CHECK_TELEPORT", Of(("teleport_id", id), ("location", Of(("x", WorldPosition.Limit + 1))))).I("result") != 0 && First("CS_REQ_CHECK_TELEPORT", Of(("teleport_id", id))).I("result") != 0 && beforeInvalid == Positions(), "Invalid or missing teleport coordinates cannot overwrite the saved location");
        var scripted = Of(("x", location.I("x") + 300), ("y", location.I("y") + 20), ("z", location.I("z")));
        check(First("CS_REQ_CHECK_TELEPORT", Of(("teleport_id", 0), ("location", scripted))).I("result") == 0 && app.Position.Position(city)!.Child("position").I("x") == scripted.I("x"), "Native scripted same-map teleport records its supplied position without an unsupported result");
        var otherWorldPoint = content.Travel.Teleports.Values.First(p => p.I("TemplateID") == content.Travel.DefaultTeleportTemplate && content.Maps[p.I("MapID")].I("WorldID") != 100 && content.Travel.LoadableMaps.Contains(p.I("MapID")));
        check(Reply(Call("CS_ENTER_MAP", Enter(otherWorldPoint.I("MapID"), otherWorldPoint.I("ID"))), "SC_ENTER_MAP").I("result") != 0, "A built-in default point cannot bypass another world's story access before the explicit admin unlock");
        var questBefore = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")); var positionBefore = Positions();
        var economy = new Economy(catalog, db, content, role); var assetsBefore = JsonSerializer.Serialize(economy.Bag()) + JsonSerializer.Serialize(economy.Wallet());
        var unlock = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/unlock all")));
        check(db.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind='teleport'", role).Select(r => r.I("id")).ToHashSet().SetEquals(content.Travel.Teleports.Keys) && db.Query("SELECT id FROM qy_savepoint WHERE role=$p0", role).Select(r => r.I("id")).ToHashSet().SetEquals(content.Systems.Savepoints.Keys), "Unlock all persists every authored teleport and savepoint");
        check(db.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind='map'", role).Select(r => r.I("id")).ToHashSet().SetEquals(content.Travel.LoadableMaps) && db.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind='subregion'", role).Length == 20, "Unlock all opens eligible logical maps and every known subregion");
        var visibleSubregions = content.Travel.Subregions.Keys.Where(region => content.Travel.Regions.ContainsKey(region / 1000)).ToHashSet();
        check(unlock.Any(r => r.Command == catalog.Ids["SC_UNLOCK_TELEPORT_NTF"]) && unlock.Where(r => r.Command == catalog.Ids["SC_UNLOCK_SUB_REGION_NTF"]).Select(r => catalog.Decode(r).I("sub_region_id")).ToHashSet().SetEquals(visibleSubregions) && positionBefore == Positions() && questBefore == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")) && assetsBefore == JsonSerializer.Serialize(economy.Bag()) + JsonSerializer.Serialize(economy.Wallet()), "Admin unlocking emits native notifications without moving the player, completing quests or granting exploration loot");
        var unlockAgain = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/unlock all")));
        check(unlockAgain.All(r => r.Command != catalog.Ids["SC_UNLOCK_TELEPORT_NTF"] && r.Command != catalog.Ids["SC_UNLOCK_SUB_REGION_NTF"]), "Repeated admin unlock does not replay region and teleport unlock notifications");
        var regions = First("CS_REQ_REGION_PROGRESS", new()).Rows("region_progress");
        check(regions.SelectMany(r => r.Rows("sub_region_progress")).Select(r => r.I("sub_region_id")).ToHashSet().SetEquals(visibleSubregions) && regions.SelectMany(r => r.Rows("sub_region_progress")).All(r => r.I("cur_progress") == 0 && r.Numbers("claimed_progress_value").Length == 0), "Unlocked map visibility uses declared parent regions without fabricating completed exploration or claimed rewards");
        var entered = Call("CS_ENTER_MAP", Enter(city, id)); var ready = Reply(entered, "SC_MAP_READY_NTF");
        check(Reply(entered, "SC_ENTER_MAP").I("teleport_id") == id && ready.I("teleport_id") == id && ready.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_TELEPORT"), "Same-map fast travel preserves the explicit native point and teleport birth mode");
        var another = content.Travel.Teleports.Values.First(p => p.I("MapID") == city && p.I("ID") != id);
        check(Reply(Call("CS_ENTER_MAP", Enter(city, another.I("ID"))), "SC_ENTER_MAP").I("result") != 0, "A retry cannot substitute another point during loading");
        Call("CS_FIN_ENTER_MAP", Enter(city));
        var stale = location.Copy(); stale["x"] = stale.I("x") + 100_000;
        var beforeStale = Positions(); app.UdpLocation(Request("CS_LOCATION_SYNC", Of(("map_id", city), ("location", stale))));
        check(Positions() == beforeStale && events.Any(e => e.Kind == "MAP_STALE_POSITION_IGNORED"), "A delayed pre-teleport UDP location cannot replace the pending arrival");
        check(!app.UdpLocation(Request("CS_LOCATION_SYNC", Of(("map_id", 100001001002L), ("location", stale)))) && Positions() == beforeStale, "The arrival guard also ignores delayed packets reported under an accepted subregion alias");
        Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", location)));
        check(db.Setting("map_entry_point_1337").Length == 0 && app.Position.Position(city)!.Child("position").I("x") == location.I("x"), "A nearby arrival confirms the spawn and clears its persistent point intent");
        var savepoint = content.Systems.Savepoints.Values.First(p => p.I("MapID") == city); var saveId = savepoint.I("ID");
        ready = Reply(Call("CS_ENTER_MAP", Enter(city, savepoint: saveId)), "SC_MAP_READY_NTF");
        check(ready.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_SAVE_POINT") && ready.I("savepoint_id") == saveId && ready.I("current_savepoint") == saveId, "Explicit savepoint travel uses its native savepoint spawn instead of the cached logout position");
        var finish = Reply(Call("CS_FIN_ENTER_MAP", Enter(city)), "SC_FIN_ENTER_MAP");
        check(finish.I("current_savepoint") == saveId && finish.Numbers("unlocked_savepoints").Length == content.Systems.Savepoints.Values.Count(p => content.Maps[p.I("MapID")].I("WorldID") == 100) && finish.Numbers("unlocked_teleport_id_list").Length == content.Travel.Teleports.Values.Count(p => content.Maps[p.I("MapID")].I("WorldID") == 100), "Map completion publishes complete world-filtered unlock snapshots");
        Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", Coordinates(savepoint))));
        var remote = content.Travel.Teleports.Values.First(p => p.I("MapID") != city && content.Maps[p.I("MapID")].I("WorldID") == 100);
        var destination = remote.I("MapID");
        check(!content.AvailableMaps.Contains(destination) && content.Travel.LoadableMaps.Contains(destination), "A native subregion is loadable through its already-verified physical level");
        Call("CS_ENTER_MAP", Enter(destination, remote.I("ID")));
        check(db.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map") == city, "Fast travel keeps the committed source until arrival");
        var interruptedPath = Path.Combine(temp, "interrupted-fast-travel.sqlite3"); db.Backup(interruptedPath);
        using (var interruptedDb = new ProfileStore(interruptedPath, schema))
        {
            var interrupted = new GameApplication(catalog, interruptedDb, content, 84, 32014);
            interrupted.Process(Request("CS_ACCOUNT_LOGIN", new()));
            var login = Reply(interrupted.Process(Request("CS_ROLE_LOGIN", Of(("role_id", role))))!, "SC_ROLE_LOGIN");
            var retry = interrupted.Process(Request("CS_ENTER_MAP", Enter(destination)))!;
            var retriedReady = Reply(retry, "SC_MAP_READY_NTF");
            check(login.I("map_id") == destination && retriedReady.I("teleport_id") == remote.I("ID") && retriedReady.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_TELEPORT"), "Reconnect resumes the accepted point and birth mode without resetting to a map default");
            interrupted.Process(Request("CS_FIN_ENTER_MAP", Enter(destination)));
            check(interruptedDb.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map") == destination, "Resumed point arrival commits its correct logical map");
        }
        Call("CS_FIN_ENTER_MAP", Enter(destination));
        check(First("CS_REQ_CHECK_TELEPORT", Of(("teleport_id", remote.I("ID")), ("location", Coordinates(remote)))).I("result") == 0, "The same-world subregion finishes its native teleport approval chain");
        var bad = Enter(destination, id, saveId); var beforeBad = Positions();
        check(Reply(Call("CS_ENTER_MAP", bad), "SC_ENTER_MAP").I("result") != 0 && beforeBad == Positions(), "Conflicting savepoint/teleport selectors cannot mutate location");
        var foreign = content.Travel.Teleports.Values.First(p => content.Maps[p.I("MapID")].I("WorldID") != 100);
        check(Reply(Call("CS_ENTER_MAP", Enter(destination, foreign.I("ID"))), "SC_ENTER_MAP").I("result") != 0, "A point from another world cannot be applied to the requested map");
        db.SetSetting("map_entry_point_1337", "{\"map\":true,\"teleport\":1,\"savepoint\":0}"u8.ToArray());
        var invalidStoredPoint = new GameApplication(catalog, db, content, 89, 32014); invalidStoredPoint.Process(Request("CS_ACCOUNT_LOGIN", new()));
        var invalidRejected = false;
        try { invalidStoredPoint.Process(Request("CS_ROLE_LOGIN", Of(("role_id", role)))); } catch (ProtocolException) { invalidRejected = true; }
        check(invalidRejected && db.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map") == destination, "Malformed stored selector types are rejected without changing the committed map");
        db.Execute("DELETE FROM local_feature_setting WHERE name='map_entry_point_1337'");
        check(db.Query("PRAGMA quick_check").Single().Text("quick_check") == "ok" && db.Query("PRAGMA foreign_key_check").Length == 0, "Fast travel and admin unlock preserve database integrity");
        LegacyRepair(catalog, content, schema, temp, check);
    }
    private static void LegacyRepair(Catalog catalog, Content content, string schema, string temp, Action<bool, string> check)
    {
        var rule = content.Travel.ContinuityRules.Single(); var source = rule.I("source_map"); var target = rule.I("target_map"); const long role = GameApplication.Role;
        using var db = new ProfileStore(Path.Combine(temp, "legacy-story-position.sqlite3"), schema);
        var app = new GameApplication(catalog, db, content, 85, 32014);
        app.Quests.Begin(rule.I("task_type"), rule.I("task_id")); app.Quests.Begin(rule.I("task_type"), rule.I("recovery_task"));
        db.Execute("UPDATE offline_quest SET finished=1 WHERE role=$p0 AND task!=$p1", role, rule.I("recovery_task"));
        db.Execute("UPDATE offline_quest SET step=$p0 WHERE role=$p1 AND task=$p2", rule.Numbers("recovery_steps").Last(), role, rule.I("recovery_task"));
        db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", target, role);
        var street = Of(("x", 154767), ("y", 39095), ("z", 32214)); var wrong = Of(("x", 15853), ("y", 71669), ("z", 36771));
        app.Position.Store(source, street); app.Position.Store(target, wrong);
        var questBefore = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task"));
        List<(string Kind, Message Value)> events = [];
        List<Envelope> Send(GameApplication game, string name, Message value) => game.Process(new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), value)))!;
        app = new(catalog, db, content, 86, 32014, (kind, value) => events.Add((kind, value.Copy())));
        Send(app, "CS_ACCOUNT_LOGIN", new()); Send(app, "CS_ROLE_LOGIN", Of(("role_id", role)));
        var ready = catalog.Decode(Send(app, "CS_ENTER_MAP", Of(("role_id", role), ("map_id", target))).Single(r => r.Command == catalog.Ids["SC_MAP_READY_NTF"]));
        check(ready.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_POSITION") && new[] { "x", "y", "z" }.All(axis => ready.Child("last_logout_location").I(axis) == street.I(axis)) && events.Count(e => e.Kind == "MAP_LEGACY_STORY_POSITION_REPAIRED") == 1, "A captured-shape legacy save near the wrong default resumes at its actual pre-handoff street position");
        check(questBefore == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")), "Legacy position recovery does not reset or advance the restaurant quest");
        app.Position.Store(target, wrong);
        app = new(catalog, db, content, 87, 32014); Send(app, "CS_ACCOUNT_LOGIN", new()); Send(app, "CS_ROLE_LOGIN", Of(("role_id", role)));
        check(app.Position.Position(target)!.Child("position").I("x") == wrong.I("x"), "Legacy correction is one-time and cannot keep snapping a player back on every login");
        db.Execute("DELETE FROM qy_unlock WHERE role=$p0 AND kind='story_spawn_repair'", role);
        var elsewhere = wrong.Copy(); elsewhere["x"] = 200_000; app.Position.Store(target, elsewhere);
        app = new(catalog, db, content, 88, 32014); Send(app, "CS_ACCOUNT_LOGIN", new()); Send(app, "CS_ROLE_LOGIN", Of(("role_id", role)));
        check(app.Position.Position(target)!.Child("position").I("x") == elsewhere.I("x"), "A save already away from the erroneous default is not relocated by the legacy repair policy");
    }
}
