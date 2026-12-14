using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class LifecycleChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        using var db = new ProfileStore(Path.Combine(temp, "role-logout.sqlite3"), Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 90, 32014);
        Envelope Request(string name, Message value) => new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), value));
        List<Envelope> Call(string name, Message value) => app.Process(Request(name, value))!;
        Message First(string name, Message value) => catalog.Decode(Call(name, value)[0]);
        Call("CS_ACCOUNT_LOGIN", new()); var login = First("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role))); var map = login.I("map_id");
        var entry = Of(("role_id", GameApplication.Role), ("map_id", map)); Call("CS_ENTER_MAP", entry); Call("CS_FIN_ENTER_MAP", entry);
        var location = Of(("map_id", map), ("location", Of(("x", 123), ("y", 234), ("z", 345))));
        Call("CS_LOCATION_SYNC", location);
        check(First("CS_REQ_ROLE_LOGOUT", Of(("role_id", 999))).I("result") != 0 && app.Position.CurrentMap == map, "A wrong-role logout cannot terminate the current world session");
        var quests = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task"));
        var before = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY map"));
        var logout = First("CS_REQ_ROLE_LOGOUT", Of(("role_id", GameApplication.Role)));
        check(logout.I("result") == 0 && logout.I("role_id") == GameApplication.Role && app.Position.CurrentMap == null, "Native role logout succeeds and clears active world scope");
        Call("CS_LOCATION_SYNC", Of(("map_id", map), ("location", Of(("x", 999)))));
        var rejectedUdp = false; try { app.UdpLocation(Request("CS_LOCATION_SYNC", location)); } catch (ProtocolException) { rejectedUdp = true; }
        check(rejectedUdp && before == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY map")), "Late TCP/UDP locations after logout cannot alter the saved position");
        check(First("CS_ENTER_MAP", entry).I("result") != 0 && First("CS_REQ_ROLE_LOGOUT", Of(("role_id", GameApplication.Role))).I("result") != 0, "Logged-out sessions require role login before map entry or another logout");
        check(First("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role))).I("map_id") == map, "The same authenticated connection can log into its saved map again");
        Call("CS_ENTER_MAP", entry); Call("CS_FIN_ENTER_MAP", entry);
        check(app.Position.CurrentMap == map && before == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position ORDER BY map")) && quests == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")), "Logout and relog preserve map coordinates and quest progression");
    }
}
