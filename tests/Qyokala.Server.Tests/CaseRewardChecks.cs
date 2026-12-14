using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class CaseRewardChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "case-reward-fixture.sqlite3"); const long role = GameApplication.Role;
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 106, 32014); var cases = app.Quests.Cases; var economy = new Economy(catalog, db, content, role);
            Message Claim(long id) => catalog.Decode(cases.Handle("CS_CASE_CLAIM_REWARD_REQ", Of(("case_id", id)))![0]);
            cases.Unlock(4001);
            check(Claim(4001).I("result") == catalog.Code("ENM_TEXT_CASE_NOT_FINISHED") && db.Query("SELECT * FROM qy_reward_receipt WHERE source='case:4001'").Length == 0, "An unlocked but unplayed region case cannot claim its authored reward");
            // A completed-region snapshot is a fixture, not a claim that advance type 4 is playable.
            var leaf = content.Cases.Stages.Values.First(s => s.I("CaseID") == 4001 && s.Numbers("NextStageList").Length == 0).I("ID");
            var state = Of(("case_id", 4001), ("finished_phase", leaf), ("clue_status", content.Cases.Clues.Values.Where(c => c.I("CaseID") == 4001).Select(c => Of(("clue_id", c.I("ID")), ("gain_time", 1), ("on_slot", true), ("deduced", true), ("node_id", content.Cases.ClueUi[c.I("ID")].Numbers("NodeID").FirstOrDefault()))).ToArray()));
            db.Execute("UPDATE qy_case SET data=$p0 WHERE role=$p1 AND id=4001", catalog.Encode("msg.ProcessingCase", state), role);
            var drops = economy.FixedDrop(content.Cases.Cases[4001].I("Reward"));
            check(drops.SequenceEqual(new[] { (770002L, 30L), (1L, 15000L), (11201002L, 5L), (12230001L, 5L) }), "Region case uses the exact four authored reward rows without substituting currencies or quantities");
            var material = economy.Stack(12230001);
            db.Execute("INSERT INTO offline_inventory VALUES($p0,12230001,$p1) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, content.Items[12230001].I("HoldLimit"));
            var amounts = drops.Select(d => economy.OwnedQuantity(d.Item)).ToArray();
            check(Claim(4001).I("result") != 0 && drops.Select(d => economy.OwnedQuantity(d.Item)).SequenceEqual(amounts) && db.Query("SELECT state FROM qy_reward_receipt WHERE role=$p0 AND source='case:4001'", role).Single().Text("state") == "pending", "A late material-cap failure rolls back earlier case currency grants and retains a pending reward reason");
            var current = catalog.Decode(cases.Handle("CS_CASE_DATA", new())!.Single()).Rows("processing_case").Single();
            check(!current.Flag("reward_claimed"), "Failed case reward cannot mark the native reward flag complete");
            db.Execute("UPDATE offline_inventory SET count=$p0 WHERE role=$p1 AND item=12230001", material, role);
            amounts = drops.Select(d => economy.OwnedQuantity(d.Item)).ToArray(); var success = Claim(4001);
            check(success.I("result") == 0 && drops.Select((d, i) => economy.OwnedQuantity(d.Item) == amounts[i] + d.Count).All(v => v) && success.Rows("reward_items").Select(r => (r.I("item_id"), r.I("count"))).SequenceEqual(drops), "Successful native case claim grants and reports the exact authored reward atomically");
            amounts = drops.Select(d => economy.OwnedQuantity(d.Item)).ToArray();
            check(Claim(4001).I("result") == catalog.Code("ENM_TEXT_CASE_REWARD_ALREADY_CLAIMED") && drops.Select(d => economy.OwnedQuantity(d.Item)).SequenceEqual(amounts), "Retried case claim receives the native already-claimed error without duplicate assets");
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var cases = new Cases(catalog, db, content, role); var state = catalog.Decode(cases.Handle("CS_CASE_DATA", new())!.Single()).Rows("processing_case").Single();
            check(state.Flag("reward_claimed") && db.Query("SELECT state FROM qy_reward_receipt WHERE role=$p0 AND source='case:4001'", role).Single().Text("state") == "granted", "Case reward flag and economic receipt remain consistent after reopen");
        }
    }
}
