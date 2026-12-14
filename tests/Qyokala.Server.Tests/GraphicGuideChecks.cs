using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class GraphicGuideChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "graphic-guides.sqlite3");
        const long role = GameApplication.Role;
        long[] readIds;
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 101, 32014);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Message Reply(string name, Message request) => catalog.Decode(Call(name, request)[0]);
            Call("CS_ACCOUNT_LOGIN", new());
            var economy = new Economy(catalog, db, content, role);
            var list = Reply("CS_REQ_GUIDE_INFO", new());
            check(list.I("result") == 0 && list.Rows("guide_list").Length == 110 && list.Rows("guide_list").All(r => r.I("state") == catalog.Enum("EnmGuideState", "ENM_GUIDE_STATE_INVALID")), "Graphic-guide query returns the exact recovered catalog with unread states");
            readIds = content.GraphicGuides.Guides.Values.Where(r => r.I("unlockCondition") == 0).OrderBy(r => r.I("ID")).Take(2).Select(r => r.I("ID")).ToArray();
            check(readIds.Length == 2, "Recovered catalog contains unconditional graphic guides for the protocol regression");
            var before = economy.Balance(content.Economy.CurrencyItems[770002]);
            var report = Of(("guide_id", readIds)); var results = Call("CS_REQ_READ_GUIDE", report); var reply = catalog.Decode(results[0]);
            check(reply.I("result") == 0 && reply.Rows("guide_info").Select(r => r.I("guide_id")).SequenceEqual(readIds) && reply.Rows("guide_info").All(r => r.I("state") == catalog.Enum("EnmGuideState", "ENM_GUIDE_STATE_READED")), "Repeated guide IDs complete through the full dispatcher without the scalar cast exception");
            check(economy.Balance(content.Economy.CurrencyItems[770002]) == before + 2 && results.Any(r => r.Command == catalog.Ids["SC_MONEY_UPDATE"]), "Two guide rewards grant the authored one-unit fixed currency reward each");
            var audit = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n");
            check(Reply("CS_REQ_READ_GUIDE", report).I("result") == 0 && economy.Balance(content.Economy.CurrencyItems[770002]) == before + 2 && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n") == audit, "Repeated guide-read packets do not duplicate currency, reward receipts, or audit entries");
            var locked = content.GraphicGuides.Guides.Values.First(r => r.I("unlockCondition") > 0);
            var snapshot = JsonSerializer.Serialize(economy.Wallet());
            check(Reply("CS_REQ_READ_GUIDE", Of(("guide_id", new[] { locked.I("ID") }))).I("result") != 0 && JsonSerializer.Serialize(economy.Wallet()) == snapshot, "Locked guide rewards cannot be claimed by an arbitrary read packet");
            check(Reply("CS_REQ_READ_GUIDE", Of(("guide_id", new[] { readIds[0], readIds[0] }))).I("result") != 0 && Reply("CS_REQ_READ_GUIDE", Of(("guide_id", new[] { uint.MaxValue - 1L }))).I("result") != 0 && Reply("CS_REQ_READ_GUIDE", new()).I("result") != 0, "Duplicate, absent, and empty guide-read lists are rejected without disconnecting");
            var rookieEvent = content.GraphicGuides.UnlockEvents.Values.First(e => e.I("SubType") == content.Systems.Enums.Child("GlobalEventSub").I("GES_RookieGuideStart") && e.List("Args").Length == 1 && content.Collectibles.Guides.ContainsKey(long.Parse((string)e.List("Args")[0])));
            var group = long.Parse((string)rookieEvent.List("Args")[0]);
            var condition = content.Systems.Tables.Rows("p_unlockconditiontable").First(c => c.Numbers("FinishEvents").SequenceEqual(new[] { rookieEvent.I("ID") }));
            var gatedGuide = content.GraphicGuides.Guides.Values.First(g => g.I("unlockCondition") == condition.I("ID"));
            check(Reply("CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ", Of(("guide_id", group))).I("result") == 0 && Reply("CS_REQ_READ_GUIDE", Of(("guide_id", new[] { gatedGuide.I("ID") }))).I("result") == 0, "Persisted native rookie-guide completion satisfies the recovered tutorial-start unlock event");
            var payload = Of(("guide_id", readIds)); var id = catalog.Ids["CS_REQ_READ_GUIDE"];
            var summary = GameplayDiagnostics.Request(catalog, new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), payload)));
            check(summary!.Numbers("guide_id").SequenceEqual(readIds), "Guide diagnostics retain the actual repeated IDs needed to diagnose client reports");
            check(db.Query("PRAGMA foreign_key_check").Length == 0, "Graphic-guide reward/state persistence retains foreign keys");
        }
        using var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql"));
        var stored = reopened.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind='graphic_guide'", role).Select(r => r.I("id")).ToHashSet();
        check(readIds.All(stored.Contains), "Read graphic guides survive a server restart");
    }
}
