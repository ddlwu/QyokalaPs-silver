using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class ParallelExitChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001, mind = 212001001001;
        using var db = new ProfileStore(Path.Combine(temp, "early-parallel-exit.sqlite3"), Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 131, 32014);
        db.Execute("DELETE FROM offline_quest"); app.Quests.Begin(1, 11002);
        db.Execute("UPDATE offline_quest SET step=11002008,activated=1 WHERE type=1 AND task=11002");
        db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", city, role);
        Envelope Request(string name, Message value) => new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), value));
        List<Envelope> Call(string name, Message value) => app.Process(Request(name, value))!;
        Message Reply(List<Envelope> replies, string name) => catalog.Decode(replies.Single(r => r.Command == catalog.Ids[name]));
        Message Enter(long map) => Of(("role_id", role), ("map_id", map));
        void Login() { Call("CS_ACCOUNT_LOGIN", new()); Call("CS_ROLE_LOGIN", Of(("role_id", role))); }
        Login(); Call("CS_ENTER_MAP", Enter(city)); Call("CS_FIN_ENTER_MAP", Enter(city));
        var source = Of(("x", 154767), ("y", 39095), ("z", 32214));
        Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", source)));
        var entry = Enter(mind); entry["next_return_pos"] = catalog.Enum("EnmReturnPos", "ENM_RETURN_POS_NO_USE");
        Call("CS_ENTER_MAP", entry); Call("CS_FIN_ENTER_MAP", Enter(mind));
        app.Quests.Begin(1, 91001); db.Execute("UPDATE offline_quest SET step=91001006,activated=1 WHERE type=1 AND task=91001");
        var prior = JsonSerializer.Serialize(app.Quests.Data(1, 91001));
        // A mutable last-position row cannot replace the immutable entry snapshot.
        app.Position.Store(city, Of(("x", 100), ("y", 200), ("z", 300)));
        var returnReady = Reply(Call("CS_ENTER_MAP", Enter(city)), "SC_MAP_READY_NTF");
        check(returnReady.I("born_pos_type") == catalog.Enum("EnmBornPosType", "ENM_BORN_POSITION") && returnReady.Child("last_logout_location").I("x") == source.I("x"), "Observed NO_USE early quest exit restores its immutable entry point instead of the far city default");
        check(JsonSerializer.Serialize(app.Quests.Data(1, 91001)) == prior && db.Setting("parallel_resume_" + role).Length != 0, "Early exit preserves unfinished quest state and records a scoped resume permission");
        // Reconnect before completion must retain both its admitted return and position.
        app = new GameApplication(catalog, db, content, 132, 32014); Login();
        check(Reply(Call("CS_ENTER_MAP", Enter(city)), "SC_MAP_READY_NTF").Child("last_logout_location").I("x") == source.I("x"), "Interrupted return resumes the same city entry transform after reconnect");
        var arrived = Reply(Call("CS_FIN_ENTER_MAP", Enter(city)), "SC_FIN_ENTER_MAP");
        check(arrived.Child("last_logout_location").I("x") == source.I("x") && db.Setting("parallel_return_" + role).Length != 0, "Native finish retains the snapshot until the character acknowledges that position");
        var stale = Of(("map_id", city), ("location", Of(("x", 100), ("y", 200), ("z", 300))));
        Call("CS_LOCATION_SYNC", stale);
        check(!app.UdpLocation(Request("CS_LOCATION_SYNC", stale)) && db.Setting("parallel_return_" + role).Length != 0, "Old TCP and UDP city coordinates cannot consume an early-exit return snapshot");
        var valid = Of(("map_id", 100001001002L), ("location", source));
        check(app.UdpLocation(Request("CS_LOCATION_SYNC", valid)) && db.Setting("parallel_return_" + role).Length == 0 && app.Position.Position(city)!.Child("position").I("x") == source.I("x"), "A matching same-level logical-region update commits the restored position once");
        check(!app.Quests.AuthorizesMapTravel(city, mind), "Fixture resumes a real unfinished child after the parent's original travel step has already advanced");
        check(Reply(Call("CS_ENTER_MAP", Enter(211001001001)), "SC_ENTER_MAP").I("result") != 0, "Parallel resume cannot authorize another world with the same physical city level");
        check(Reply(Call("CS_ENTER_MAP", Enter(mind)), "SC_ENTER_MAP").I("result") == 0, "The recorded unfinished quest can be re-entered without an unrelated admin map unlock");
        app = new GameApplication(catalog, db, content, 133, 32014); Login();
        check(Reply(Call("CS_ENTER_MAP", Enter(mind)), "SC_ENTER_MAP").I("result") == 0, "Reconnect during resumed entry revalidates its scoped unfinished-quest permission");
        Call("CS_FIN_ENTER_MAP", Enter(mind));
        Call("CS_ENTER_MAP", Enter(city)); Call("CS_FIN_ENTER_MAP", Enter(city)); Call("CS_LOCATION_SYNC", Of(("map_id", city), ("location", source)));
        db.Execute("UPDATE offline_quest SET finished=1 WHERE type=1 AND task=91001");
        check(Reply(Call("CS_ENTER_MAP", Enter(mind)), "SC_ENTER_MAP").I("result") != 0, "Finished quest state revokes the old parallel resume permission");
        var corrupt = Of(("world", city), ("parallel", mind), ("mode", 2), ("version", 2), ("returning", true), ("restore_entry", true), ("entry", Of(("position", Of(("x", WorldPosition.Limit + 1), ("y", 0), ("z", 0))))));
        db.SetSetting("parallel_return_" + role, JsonSerializer.SerializeToUtf8Bytes(corrupt)); var rejected = false;
        try { app = new GameApplication(catalog, db, content, 134, 32014); Login(); } catch (ProtocolException) { rejected = true; }
        check(rejected, "Invalid stored entry coordinates cannot become a teleport destination");
    }
}
