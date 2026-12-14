using System.Security.Cryptography;
using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class ProfileCopyChecks
{
    public static void Run(string source, Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var before = SHA256.HashData(File.ReadAllBytes(source));
        var copy = Path.Combine(temp, "profile-upgrade.sqlite3"); File.Copy(source, copy, false);
        using (var db = new ProfileStore(copy, Path.Combine(data, "schema.sql")))
        {
            var oldMap = db.Query("SELECT map FROM qy_player WHERE id=$p0", GameApplication.Role).Single().I("map");
            var quests = db.Query("SELECT type,task,step,finished FROM offline_quest WHERE role=$p0 ORDER BY type,task", GameApplication.Role);
            var recoveringStoryOwnership = db.Query("SELECT 1 FROM qy_quest_pending WHERE role=$p0 AND type=1 AND task=11001 AND action=1100100100", GameApplication.Role).Length == 1;
            var rosterBeforeEntry = JsonSerializer.Serialize(db.Query("SELECT instance,character,level FROM qy_character ORDER BY instance"));
            var teamBeforeEntry = db.Query("SELECT data FROM qy_team WHERE role=$p0", GameApplication.Role).Single().Bytes("data");
            var positionsBeforeEntry = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position WHERE role=$p0 ORDER BY map", GameApplication.Role));
            var app = new GameApplication(catalog, db, content, 91, 32014);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Call("CS_ACCOUNT_LOGIN", new());
            var login = catalog.Decode(Call("CS_ROLE_LOGIN", Of(("role_id", GameApplication.Role)))[0]);
            check(login.I("result") == 0 && login.I("map_id") == oldMap, "Save-copy upgrade retains the user's committed map");
            Call("CS_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", oldMap)));
            var firstFinish = Call("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", oldMap)));
            check(catalog.Decode(firstFinish.Single(r => r.Command == catalog.Ids["SC_FIN_ENTER_MAP"])).I("result") == 0, "Upgraded saved city accepts normal map completion");
            var economy = new Economy(catalog, db, content, GameApplication.Role); var wallet = economy.Wallet();
            Call("CS_FIN_ENTER_MAP", Of(("role_id", GameApplication.Role), ("map_id", oldMap)));
            check(wallet.Length == economy.Wallet().Length && wallet.All(w => economy.Balance(w.I("type")) == w.I("amount")), "Repeated city finish does not duplicate recovered quest rewards");
            long ExpectedStep(Message quest)
            {
                if (recoveringStoryOwnership && quest.I("type") == 1 && quest.I("task") == 11001 && quest.I("step") == 11001001) return 11001002;
                var step = content.Step(quest.I("type"), quest.I("step"));
                var rollback = step?.I("rollback_step_when_fail") ?? 0;
                if (!quest.Flag("finished") && rollback > 0 && step!.Numbers("actions").Any(id => content.Action(quest.I("type"), id)?.I("target_type") == 1001)) return rollback;
                return quest.I("step");
            }
            var afterLoginQuests = db.Query("SELECT type,task,step,finished FROM offline_quest WHERE role=$p0 ORDER BY type,task", GameApplication.Role);
            check(quests.All(q => afterLoginQuests.Any(after => after.I("type") == q.I("type") && after.I("task") == q.I("task") && after.I("step") == ExpectedStep(q) && after.I("finished") == q.I("finished"))),
                "Save-copy login preserves quest steps except explicit ownership recovery and the authored interrupted-battle checkpoint. Before=" + JsonSerializer.Serialize(quests) + "; after=" + JsonSerializer.Serialize(afterLoginQuests));
            check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok" && db.Query("PRAGMA foreign_key_check").Length == 0, "Upgraded save-copy SQLite integrity");
            check(economy.Characters().All(c => economy.Attributes(c.I("inst_id")) != null), "All owned characters in the saved profile have recovered attributes");
            var team = db.Query("SELECT data FROM qy_team WHERE role=$p0", GameApplication.Role).Single().Bytes("data");
            var story = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest WHERE role=$p0 ORDER BY type,task", GameApplication.Role));
            var positions = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position WHERE role=$p0 ORDER BY map", GameApplication.Role));
            economy.GiveAll();
            var roster = content.Items.Values.Where(i => i.I("UseType") == content.Economy.UseEffects.I("AddCharacter")).Select(i => i.Numbers("Param").Single()).ToHashSet();
            check(roster.IsSubsetOf(economy.Characters().Select(c => c.I("character_id")).ToHashSet()) && economy.Equipment().Select(e => e.I("tid")).ToHashSet().IsSupersetOf(content.Economy.MainEquipment.Keys.Concat(content.Economy.SubEquipment.Keys)) && economy.Motives().Select(m => m.I("motive_id")).ToHashSet().IsSupersetOf(content.Economy.Motives.Keys), "Bulk grants work on the upgraded real-save copy and cover the full authored roster and gear");
            check(economy.Wallet().Length == content.Economy.Money.Count && economy.Wallet().All(w => w.I("amount") >= Math.Min(Economy.BulkCurrencyTarget, content.Items[content.Economy.Money[w.I("type")].I("ItemID")].I("HoldLimit"))) && economy.GiveAll().Notifications.Count == 0, "Saved-profile currency top-up reaches every type and remains idempotent");
            check(team.SequenceEqual(db.Query("SELECT data FROM qy_team WHERE role=$p0", GameApplication.Role).Single().Bytes("data")) && story == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest WHERE role=$p0 ORDER BY type,task", GameApplication.Role)) && positions == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position WHERE role=$p0 ORDER BY map", GameApplication.Role)), "Bulk grants preserve the real-save copy's team, quest steps, and positions");
            if (recoveringStoryOwnership)
            {
                check(db.Query("SELECT 1 FROM qy_quest_pending WHERE action=1100100100").Length == 0 && app.Quests.Data(1, 11001)!.Value.Data.Child("current_step").I("step_id") == 11001002, "The captured city-save copy recovers the stuck ownership action during native login and stops at the next authored step");
                check(rosterBeforeEntry == JsonSerializer.Serialize(db.Query("SELECT instance,character,level FROM qy_character ORDER BY instance")) && teamBeforeEntry.SequenceEqual(db.Query("SELECT data FROM qy_team WHERE role=$p0", GameApplication.Role).Single().Bytes("data")) && positionsBeforeEntry == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_position WHERE role=$p0 ORDER BY map", GameApplication.Role)), "Real-save quest recovery preserves the roster, selected team, and all recorded map positions");
            }
        }
        check(before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(source))), "Compatibility check leaves the original backup unchanged");
    }
}
