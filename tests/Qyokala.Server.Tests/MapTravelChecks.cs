using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class MapTravelChecks
{
    public static void Run(Catalog catalog, Content content, string data, string directory, Action<bool, string> check)
    {
        using var db = new ProfileStore(Path.Combine(directory, "map-travel.sqlite3"), Path.Combine(data, "schema.sql"));
        List<(string Kind, Message Data)> events = [];
        var app = new GameApplication(catalog, db, content, 21, 30014, (kind, value) => events.Add((kind, value.Copy())));
        Envelope Request(string name, Message value) => new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), value));
        List<Envelope> Send(string name, Message value) => app.Process(Request(name, value)) ?? throw new Exception("Missing map handler");
        Message Reply(List<Envelope> replies, string name) => catalog.Decode(replies.Single(reply => reply.Command == catalog.Ids[name]));
        Message Enter(long map, long role = GameApplication.Role) => Of(("role_id", role), ("map_id", map));
        long SavedMap() => db.Query("SELECT map FROM qy_player WHERE id=1337")[0].I("map");
        const long airship = 205001001001, storyCity = 211001001001, city = 100001001001;

        Send("CS_ACCOUNT_LOGIN", new()); Send("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)));
        Send("CS_ENTER_MAP", Enter(airship)); Send("CS_FIN_ENTER_MAP", Enter(airship));
        var unauthorized = Reply(Send("CS_ENTER_MAP", Enter(storyCity)), "SC_ENTER_MAP");
        check(unauthorized.I("result") != 0 && SavedMap() == airship, "Available map still requires its active authored quest destination");
        db.Execute("UPDATE offline_quest SET step=1000186 WHERE role=1337 AND type=1 AND task=10001");
        var teamRequest = Of(("team_type", catalog.Enum("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_WORLD")), ("team_src", Of(("src", 100010135UL), ("src_ext", 1UL))));
        check(Reply(Send("CS_SET_TMP_TEAM_REQ", teamRequest), "SC_SET_TMP_TEAM_RSP").I("result") == 0, "Travel fixture starts with the real prologue temporary team");
        db.Execute("UPDATE offline_quest SET step=1000195 WHERE role=1337 AND type=1 AND task=10001");
        foreach (var action in new long[] { 100018600, 100019500, 100019501, 100019502, 100019503 })
            db.Execute("INSERT INTO offline_quest_action VALUES(1337,1,10001,$p0,1)", action);
        db.SetSetting("quest_initial_map_1337", "205001001001"u8.ToArray());
        check(app.Quests.AuthorizesMapTravel(airship, storyCity) && !app.Quests.AuthorizesMapTravel(airship, city), "Only the final Airship destination is authorized");
        var arrivalAction = Of(("task_type", 1), ("action_id", 100019504), ("progress", 1));
        var pending = Reply(Send("CS_TASK_ACTION_UPDATE", arrivalAction), "SC_TASK_ACTION_UPDATE");
        check(pending.I("result") == 0 && pending.I("progress") == 0 && !app.Quests.Data(1, 10001)!.Value.Finished, "Client travel action is acknowledged without inventing arrival");
        check(Reply(Send("CS_FIN_ENTER_MAP", Enter(storyCity)), "SC_FIN_ENTER_MAP").I("result") != 0, "Map completion requires an accepted entry");
        check(Reply(Send("CS_ENTER_MAP", Enter(storyCity, 999)), "SC_ENTER_MAP").I("result") != 0 && SavedMap() == airship, "Wrong-role travel cannot change the save");
        var unsupportedSpawn = Enter(storyCity); unsupportedSpawn["teleport_id"] = 999UL;
        check(Reply(Send("CS_ENTER_MAP", unsupportedSpawn), "SC_ENTER_MAP").I("result") != 0, "Unknown teleport destination remains gated");
        Send("CS_LOCATION_SYNC", Of(("map_id", airship), ("location", Of(("x", 100), ("y", 200), ("z", 300)))));
        var accepted = Send("CS_ENTER_MAP", Enter(storyCity));
        check(accepted.Count == 2 && Reply(accepted, "SC_MAP_READY_NTF").I("map_id") == storyCity && Reply(accepted, "SC_ENTER_MAP").I("map_id") == storyCity, "Native ready and entry replies advertise the requested story map");
        check(accepted[0].Command == catalog.Ids["SC_ENTER_MAP"] && accepted[1].Command == catalog.Ids["SC_MAP_READY_NTF"], "Story travel acknowledgement precedes its independent ready notification");
        var readyMessage = Reply(accepted, "SC_MAP_READY_NTF");
        check(new[] { "current_savepoint", "savepoint_id", "teleport_id" }.All(field => readyMessage.ContainsKey(field) && readyMessage.I(field) == 0), "Native travel notification preserves explicit zero spawn selectors on the wire");
        check(Reply(accepted, "SC_MAP_READY_NTF").I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_DEFAULT_POS"), "First city entry uses the authored map default instead of Airship coordinates");
        check(SavedMap() == airship && !app.Quests.Data(1, 10001)!.Value.Finished, "Accepted travel preserves the last committed map and quest until arrival");
        check(db.Setting("pending_map_travel_1337").Length > 0, "Accepted story destination persists as an intent without committing arrival");
        var interruptedPath = Path.Combine(directory, "interrupted-map-travel.sqlite3"); db.Backup(interruptedPath);
        using var interruptedDb = new ProfileStore(interruptedPath, Path.Combine(data, "schema.sql"));
        var interrupted = new GameApplication(catalog, interruptedDb, content, 23, 30014);
        interrupted.Process(Request("CS_ACCOUNT_LOGIN", new()));
        var resumed = Reply(interrupted.Process(Request("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role))))!, "SC_ROLE_LOGIN");
        check(resumed.I("map_id") == storyCity && SavedMap() == airship && !app.Quests.Data(1, 10001)!.Value.Finished,
            "Login after interrupted loading resumes only the accepted destination and keeps the quest pending");
        var resumedEntry = interrupted.Process(Request("CS_ENTER_MAP", Enter(storyCity)))!;
        check(Reply(resumedEntry, "SC_MAP_READY_NTF").I("map_id") == storyCity && resumedEntry[0].Command == catalog.Ids["SC_MAP_READY_NTF"],
            "Resumed initial loading advertises the accepted map through the startup notification order");
        var resumedFinish = Reply(interrupted.Process(Request("CS_FIN_ENTER_MAP", Enter(storyCity)))!, "SC_FIN_ENTER_MAP");
        check(resumedFinish.I("result") == 0 && interruptedDb.Query("SELECT map FROM qy_player WHERE id=1337")[0].I("map") == storyCity &&
            interrupted.Quests.Data(1, 10001)!.Value.Finished && interrupted.Quests.Data(1, 11001) is { Finished: false } && SavedMap() == airship,
            "Resumed loading commits the authored city quest only after a matching arrival on its isolated save");
        check(Reply(Send("CS_ENTER_MAP", Enter(storyCity)), "SC_ENTER_MAP").I("result") == 0, "Pending map-entry retry is idempotent");
        check(Reply(Send("CS_FIN_ENTER_MAP", Enter(city)), "SC_FIN_ENTER_MAP").I("result") != 0 && SavedMap() == airship, "Mismatched completion does not commit another destination");
        Send("CS_LOCATION_SYNC", Of(("map_id", airship), ("location", Of(("x", 999), ("y", 999), ("z", 999)))));
        check(db.Query("SELECT x FROM offline_position WHERE role=1337 AND map=$p0", airship)[0].I("x") == 100, "Old TCP position updates are ignored while traveling");
        var completed = Send("CS_FIN_ENTER_MAP", Enter(storyCity));
        check(Reply(completed, "SC_FIN_ENTER_MAP").I("result") == 0 && SavedMap() == storyCity && app.Position.CurrentMap == storyCity, "Confirmed city entry commits the new map and position scope");
        check(app.Quests.Data(1, 10001)!.Value.Finished && app.Quests.Data(1, 11001) is { Finished: false }, "Confirmed arrival completes the prologue and starts its authored successor");
        check(app.Quests.Data(1, 11001)!.Value.Data.Child("current_step").I("step_id") == 1100140, "The successor begins with the original city introduction scene");
        var arrivalSnapshot = Reply(completed, "SC_FIN_ENTER_MAP").Child("task_data");
        check(arrivalSnapshot.Rows("processing_tasks").All(task => task.I("task_id") != 10001) &&
            arrivalSnapshot.Rows("finished_tasks").Any(task => task.I("task_id") == 10001) &&
            arrivalSnapshot.Rows("processing_tasks").Single(task => task.I("task_id") == 11001).Child("current_step").I("step_id") == 1100140,
            "The city initialization response already contains the completed prologue and original successor scene");
        check(db.Query("SELECT progress FROM offline_quest_action WHERE role=1337 AND type=1 AND task=10001 AND action=100019504")[0].I("progress") == 1 &&
            db.Query("SELECT progress FROM offline_quest_action WHERE role=1337 AND type=1 AND task=10001 AND action=100018600")[0].I("progress") == 1, "Map action completes while the saved boss-victory objective remains intact");
        check(db.Setting("quest_initial_map_1337").Length == 0, "Confirmed story travel clears the obsolete debug login-map override");
        check(db.Setting("pending_map_travel_1337").Length == 0, "Confirmed arrival removes the resumable travel intent");
        check(completed.Count(reply => reply.Command == catalog.Ids["SC_NTF_TASK_PROGRESS_UPDATE"]) == 2, "Arrival emits one prologue completion and one new-quest notification");
        var normalTeam = Reply(completed, "SC_CHARACTER_TEAMS").Child("cur_team");
        check(normalTeam.I("team_type") == 0 && normalTeam.Child("team_data").Rows("member_data").Single().I("character_id") == content.Male &&
            Reply(Send("CS_TMP_CHARACTER_LIST_REQ", new()), "SC_TMP_CHARACTER_LIST_RSP").Rows("list").Length == 0, "Leaving the Airship retires temporary members and restores the saved protagonist");
        check(completed.FindIndex(reply => reply.Command == catalog.Ids["SC_CHARACTER_TEAMS"]) < completed.FindIndex(reply => reply.Command == catalog.Ids["SC_TMP_CHARACTER_DEL_NTF"]), "Owned-team references are restored before temporary IDs are removed");
        var repeated = Send("CS_FIN_ENTER_MAP", Enter(storyCity));
        check(Reply(repeated, "SC_FIN_ENTER_MAP").I("result") == 0 && repeated.All(reply => reply.Command != catalog.Ids["SC_NTF_TASK_PROGRESS_UPDATE"]) && events.Count(row => row.Kind == "MAP_TRAVEL_COMPLETED") == 1, "Repeated finish acknowledgement cannot advance the next quest or repeat travel effects");
        check(Reply(Send("CS_TASK_ACTION_UPDATE", arrivalAction), "SC_TASK_ACTION_UPDATE").I("progress") == 1, "A late travel-action acknowledgement reports the committed arrival");
        var reconnect = new GameApplication(catalog, db, content, 22, 30014);
        reconnect.Process(Request("CS_ACCOUNT_LOGIN", new()));
        check(Reply(reconnect.Process(Request("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role))))!, "SC_ROLE_LOGIN").I("map_id") == storyCity && app.Quests.Data(1, 10001)!.Value.Finished, "Reconnect retains city arrival and completed prologue without replaying the boss");
        check(Reply(Send("CS_ENTER_MAP", Enter(city)), "SC_ENTER_MAP").I("result") != 0, "City free exploration is not unlocked by skipping its introduction quest");
        var cityAction = content.Actions.Values.Single(action => action.I("TaskType") == 1 && action.I("server_target_type") == 46 && action.I("MapID") == 211 && action.Text("server_param1") == "100001001001");
        db.Execute("UPDATE offline_quest SET step=$p0 WHERE role=1337 AND type=1 AND task=11001", cityAction.I("origin_step"));
        var streetPosition = Of(("x", 154767), ("y", 39095), ("z", 32214));
        Send("CS_LOCATION_SYNC", Of(("map_id", storyCity), ("location", streetPosition)));
        var cityEntry = Send("CS_ENTER_MAP", Enter(city));
        check(Reply(cityEntry, "SC_ENTER_MAP").I("result") == 0, "Completing the city introduction authorizes its separate exploration map");
        var cityReady = Reply(cityEntry, "SC_MAP_READY_NTF");
        check(cityReady.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_POSITION") && new[] { "x", "y", "z" }.All(axis => cityReady.Child("last_logout_location").I(axis) == streetPosition.I(axis)), "The observed werewolf-to-exploration handoff preserves the street position instead of the distant map default");
        check(Reply(Send("CS_FIN_ENTER_MAP", Enter(city)), "SC_FIN_ENTER_MAP").I("result") == 0 && SavedMap() == city && app.Quests.Data(1, 11001)!.Value.Finished, "The authored city-exploration transition can complete its quest");
        var exploring = Of(("x", 15853), ("y", 71669), ("z", 36771)); app.Position.Store(city, exploring);
        var explorationLogin = new GameApplication(catalog, db, content, 26, 30014);
        explorationLogin.Process(Request("CS_ACCOUNT_LOGIN", new())); explorationLogin.Process(Request("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role))));
        check(explorationLogin.Position.Position(city)!.Child("position").I("x") == exploring.I("x"), "A new correctly preserved story handoff is marked handled and cannot trigger legacy relocation on later exploration logins");
        db.SetSetting("pending_map_travel_1337", "invalid:destination"u8.ToArray());
        var invalidIntent = new GameApplication(catalog, db, content, 24, 30014);
        invalidIntent.Process(Request("CS_ACCOUNT_LOGIN", new()));
        var rejectedIntent = false;
        try { invalidIntent.Process(Request("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))); }
        catch (ProtocolException) { rejectedIntent = true; }
        check(rejectedIntent && SavedMap() == city, "Corrupt persisted travel intent is rejected without changing the committed map");
        db.SetSetting("pending_map_travel_1337", "100001001001:211001001001"u8.ToArray());
        invalidIntent = new GameApplication(catalog, db, content, 25, 30014);
        invalidIntent.Process(Request("CS_ACCOUNT_LOGIN", new())); rejectedIntent = false;
        try { invalidIntent.Process(Request("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))); }
        catch (ProtocolException) { rejectedIntent = true; }
        check(rejectedIntent && SavedMap() == city, "Unrelated travel intent cannot authorize returning to a completed story");
        check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Map transitions preserve SQLite integrity");
    }
}
