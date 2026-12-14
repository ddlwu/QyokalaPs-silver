using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class BulkGrantChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role;
        var path = Path.Combine(temp, "bulk-grants.sqlite3");
        var schema = Path.Combine(data, "schema.sql");
        var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        var roster = content.Items.Values.Where(i => i.I("UseType") == content.Economy.UseEffects.I("AddCharacter")).Select(i => i.Numbers("Param").Single()).ToHashSet();
        var skinIds = content.Items.Values.Where(i => i.I("UseType") == content.Economy.UseEffects.I("AddCharacterSkin") && Economy.Supports(content, i.I("ID"), out _)).Select(i => i.Numbers("Param").Single()).ToHashSet();
        byte[] team; long[] gearIds, motiveIds; long skinOwner;
        using (var db = new ProfileStore(path, schema))
        {
            var app = new GameApplication(catalog, db, content, 51, 30014);
            var economy = new Economy(catalog, db, content, role);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name];
                return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            List<Envelope> Assets(List<Envelope> replies) => replies.Where(r => r.Command != catalog.Ids["SC_CHAT_SEND_MSG"] && r.Command != catalog.Ids["SC_CHAT_MSG_NTF"]).ToList();
            List<Envelope> Chat(string command)
            {
                var replies = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", command)));
                check(catalog.Decode(replies[0]).I("result") == 0 && replies.Last().Command == catalog.Ids["SC_CHAT_MSG_NTF"], "Bulk command completes the actual chat request/acknowledgement path: " + command);
                return replies;
            }
            string Text(List<Envelope> replies) => catalog.Decode(replies.Last()).Child("msg").Text("content");
            Call("CS_ACCOUNT_LOGIN", new());
            team = db.Query("SELECT data FROM qy_team WHERE role=$p0", role).Single().Bytes("data");
            var quests = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY role,type,task"));
            var initialMap = db.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map");

            var characters = Chat("/give all characters");
            check(roster.Count == 21 && economy.Characters().Select(c => c.I("character_id")).ToHashSet().SetEquals(roster), "Character command unlocks every authored unlock item, excluding nine non-unlockable templates");
            check(economy.Characters().All(c => economy.Attributes(c.I("inst_id"))?.Length > 0), "Every bulk-unlocked character has an actual build-matched attribute profile");
            check(Text(characters).Contains("characters 21/21", StringComparison.Ordinal) && Assets(characters).Any(n => n.Command == catalog.Ids["SC_NTF_CHARACTER_UPDATE"]), "Character ownership coverage and native unlock notifications agree");
            check(economy.Wallet().Length == 0 && economy.Equipment().Length == 0 && economy.Motives().Length == 0 && economy.Bag().Length == 0, "Character category does not grant wallets, gear, or materials");
            check(Assets(Chat("/give all characters")).Count == 0, "Repeated character category does not create duplicates");

            var weapons = Chat("/give all weapons");
            var equipment = economy.Equipment(); var motives = economy.Motives();
            check(equipment.Select(e => e.I("tid")).ToHashSet().SetEquals(content.Economy.MainEquipment.Keys.Concat(content.Economy.SubEquipment.Keys)) && equipment.Length == 1455, "Weapon category includes all 175 main and 1280 sub equipment templates once");
            check(motives.Select(m => m.I("motive_id")).ToHashSet().SetEquals(content.Economy.Motives.Keys) && motives.Length == 72, "Weapon category includes all 72 motives using native unique instances");
            check(Assets(weapons).Any(n => n.Command == catalog.Ids["SC_EQUIPMENT_ADD_NTF"]) && Assets(weapons).Any(n => n.Command == catalog.Ids["SC_MOTIVE_ADD_NTF"]) && Assets(weapons).All(n => n.Body.Length <= Wire.MaxBytes && catalog.Decode(n) != null), "Weapon bulk updates round-trip real protocol descriptors within packet bounds");
            gearIds = equipment.Select(e => e.I("uid")).ToArray(); motiveIds = motives.Select(m => m.I("motive_uniq_id")).ToArray();
            check(Assets(Chat("/give all weapons")).Count == 0 && gearIds.SequenceEqual(economy.Equipment().Select(e => e.I("uid"))) && motiveIds.SequenceEqual(economy.Motives().Select(m => m.I("motive_uniq_id"))), "Repeated weapons preserve all original unique IDs");
            check(economy.Wallet().Length == 0 && economy.Bag().Length == 0, "Weapon category does not add unrelated currency or bag stacks");

            var currency = Chat("/give all currency 2500");
            check(economy.Wallet().Length == 14 && economy.Wallet().All(m => m.I("amount") == 2500), "Explicit currency target populates all 14 authored money types");
            check(Assets(currency).Count == 14 && Assets(currency).All(n => n.Command == catalog.Ids["SC_MONEY_UPDATE"]) && Assets(currency).Select(n => catalog.Decode(n).I("type")).Distinct().Count() == 14, "Fifteen currency item aliases produce fourteen absolute wallet notifications");
            check(economy.Balance(13) == 2500 && economy.Stack(770013) == 0 && economy.Stack(21100007) == 0, "Currency aliases do not double a balance or leak into inventory");
            economy.Grant(1, 1, "fixture:bulk-existing-balance", gm);
            check(Assets(Chat("/give all currency 1000")).Count == 0 && economy.Balance(1) == 2501, "Top-up never lowers or adds to an already higher balance");
            Chat("/give all currency");
            check(economy.Wallet().All(m => m.I("amount") == 1_000_000), "Default local administrator target is one million per currency type");
            var ceiling = content.Items[1].I("HoldLimit");
            db.Execute("UPDATE qy_wallet SET amount=$p0 WHERE role=$p1 AND type=1", ceiling, role);
            check(Assets(Chat("/give all currency")).Count == 0 && economy.Balance(1) == ceiling, "An existing balance at the authored holding limit is preserved");

            var audit = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n");
            foreach (var invalid in new[] { "/give all currency 0", "/give all currency -1", "/give all currency 1000001", "/give all currency 999999999999999999999", "/give all currency 1e6", "/give all currency １２３", "/give all currency 1000 extra", "/give all characters 5", "/give all weapons 5", "/give all costumes extra", "/give all unknown" })
            {
                var reply = Chat(invalid);
                check(Assets(reply).Count == 0 && (Text(reply).StartsWith("Use /give all", StringComparison.Ordinal) || Text(reply).StartsWith("Currency target must", StringComparison.Ordinal)), "Malformed bulk command returns guidance without asset notifications: " + invalid);
            }
            check(db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n") == audit, "Rejected category and numeric arguments do not write asset audit records");
            var invalidCategory = false;
            try { economy.GiveAll((BulkGrantCategory)999); } catch (ArgumentException) { invalidCategory = true; }
            check(invalidCategory, "Direct callers cannot pass an undefined bulk category");

            var costumes = Chat("/give all costumes");
            check(skinIds.Count > 0 && economy.Unlocks("character_skin").ToHashSet().SetEquals(skinIds) && Assets(costumes).Any(n => n.Command == catalog.Ids["SC_CHARACTER_SKIN_UNLOCK_NTF"]), "Costume category grants every supported costume and its native unlock notification");
            check(Assets(Chat("/give all costumes")).Count == 0, "Repeated costumes do not repeat bonus grants");
            skinOwner = economy.Characters().Single(c => c.I("character_id") == 1501).I("inst_id");
            var skin = Call("CS_CHARACTER_CHANGE_SKIN_REQ", Of(("inst_id", skinOwner), ("skin_id", 101501002)));
            check(catalog.Decode(skin[0]).I("result") == 0 && economy.Characters().Single(c => c.I("inst_id") == skinOwner).I("skin_id") == 101501002, "Bulk-unlocked costume can be equipped through the native request");

            var all = Chat("/give all");
            check(economy.Stack(11201003) == 999 && economy.Balance(1) == ceiling && economy.Wallet().Where(m => m.I("type") != 1).All(m => m.I("amount") == 1_000_000), "Combined give-all retains material targets and existing higher balances");
            check(Text(all).Contains("characters 21/21", StringComparison.Ordinal) && Text(all).Contains("equipment 1455/1455", StringComparison.Ordinal) && Text(all).Contains("motives 72/72", StringComparison.Ordinal) && Text(all).Contains("currencies 14/14", StringComparison.Ordinal), "Combined reply reports actual coverage for the requested roster, gear, motives, and currencies");
            audit = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n");
            check(Assets(Chat("/give all")).Count == 0 && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n") == audit, "Combined command is idempotent after all category grants");
            check(team.SequenceEqual(db.Query("SELECT data FROM qy_team WHERE role=$p0", role).Single().Bytes("data")) && quests == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY role,type,task")) && initialMap == db.Query("SELECT map FROM qy_player WHERE id=$p0", role).Single().I("map"), "Bulk commands preserve active team, protagonist selection, story progress, and map");
        }
        using (var reopened = new ProfileStore(path, schema))
        {
            var app = new GameApplication(catalog, reopened, content, 52, 30014);
            var economy = new Economy(catalog, reopened, content, role);
            check(economy.Characters().Select(c => c.I("character_id")).ToHashSet().SetEquals(roster) && gearIds.SequenceEqual(economy.Equipment().Select(e => e.I("uid"))) && motiveIds.SequenceEqual(economy.Motives().Select(m => m.I("motive_uniq_id"))), "All bulk ownership and instance identities survive reconnect initialization");
            check(economy.Unlocks("character_skin").ToHashSet().SetEquals(skinIds) && economy.Characters().Single(c => c.I("inst_id") == skinOwner).I("skin_id") == 101501002, "Costume ownership and selected appearance survive reopening the database");
            check(economy.Balance(1) == content.Items[1].I("HoldLimit") && economy.Balance(13) == 1_000_000 && economy.Stack(11201003) == 999 && team.SequenceEqual(reopened.Query("SELECT data FROM qy_team WHERE role=$p0", role).Single().Bytes("data")), "Wallets, materials, and the original team survive reopening");
            check(reopened.Query("PRAGMA foreign_key_check").Length == 0 && reopened.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Bulk grants preserve SQLite integrity");
        }
        using (var db = new ProfileStore(Path.Combine(temp, "bulk-rollback.sqlite3"), schema))
        {
            _ = new GameApplication(catalog, db, content, 53, 30014);
            var economy = new Economy(catalog, db, content, role);
            economy.GiveAll(BulkGrantCategory.Currency, 1);
            db.Execute("UPDATE qy_wallet SET amount=0 WHERE role=$p0", role);
            var audit = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n");
            db.Execute("CREATE TEMP TRIGGER reject_bulk_currency BEFORE UPDATE ON qy_wallet WHEN NEW.type=3 BEGIN SELECT RAISE(ABORT,'Synthetic bulk failure'); END");
            var rejected = false;
            try { economy.GiveAll(BulkGrantCategory.Currency, 1000); } catch (Microsoft.Data.Sqlite.SqliteException) { rejected = true; }
            check(rejected && economy.Wallet().All(m => m.I("amount") == 0) && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n") == audit, "A failure after earlier currency updates rolls back the entire bulk command and audit trail");
            db.Execute("DROP TRIGGER reject_bulk_currency");
            check(economy.GiveAll(BulkGrantCategory.Currency, 1000).Notifications.Count == 14 && economy.Wallet().All(m => m.I("amount") == 1000), "A rolled-back bulk command can be retried successfully");
        }
    }
}
