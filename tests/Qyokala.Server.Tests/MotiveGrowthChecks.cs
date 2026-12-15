using System.Text.Json;
using Microsoft.Data.Sqlite;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class MotiveGrowthChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role;
        var rules = content.MotiveProgression;
        var reference = Message.Json(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures/motive_progression_reference.json")));
        var material = rules.Constants["LevelUpItemID1"];
        foreach (var row in reference.Rows("plans"))
        {
            var plan = rules.Plan(row.I("rare"), 1, 0, 0, rules.ExpItems[material] * row.I("count"));
            check(plan.Level == row.I("level") && plan.Exp == row.I("exp") && plan.Money == row.I("money"), "Motive experience and currency match the independent client-function result: rarity " + row.I("rare") + ", count " + row.I("count"));
        }
        foreach (var rare in rules.BaseRecycleExp.Keys)
            foreach (var (br, cap) in rules.Caps)
            {
                var level = cap - 1; var cost = rules.Costs[(rare, level)];
                var exact = rules.Plan(rare, level, 0, br, cost.I("MaxExp"));
                var excess = rules.Plan(rare, level, 0, br, cost.I("MaxExp") + 7);
                check(exact.Level == cap && exact.Exp == 0 && exact.Excess == 0 && excess.Excess == 7 && excess.Money == cost.I("Money"), "Each authored rarity/break cap preserves exact cost and separates overflow: " + rare + "/" + br);
            }
        var least = rules.ExpItems.Values.Min(); var recycleRate = rules.Constants["ExpRecycleRate"];
        var boundary = least * 10000 / recycleRate;
        check(rules.RecycleItems(boundary).Length == 0 && rules.RecycleItems(boundary + 1).Single().Count == 2, "Local client-adapter refund quantization retains its strict lower threshold and final ceil behavior");
        var path = Path.Combine(temp, "motive-amplify.sqlite3"); long target = 0, expectedLevel = 0, expectedExp = 0; string durable = "";
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 151, 32014); var economy = new Economy(catalog, db, content, role); economy.Initialize();
            db.Execute("DELETE FROM offline_quest");
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Message Response(List<Envelope> replies) => catalog.Decode(replies.Single(r => r.Command == catalog.Ids["SC_MOTIVE_LEVEUP"]));
            Message Request(long id, long count = 1, long[]? feeds = null, Message[]? items = null) => Of(("motive_uniq_id", id), ("items", items ?? (count == 0 ? [] : new[] { Of(("item_id", material), ("count", count)) })), ("motive_uniq_ids", feeds ?? []));
            void Save(long id, Action<Message> update)
            {
                var m = economy.Motives().Single(m => m.I("motive_uniq_id") == id); update(m);
                db.Execute("UPDATE qy_motive SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.CmdMotiveData", m), role, id);
            }
            string Snapshot() => JsonSerializer.Serialize(new { motives = db.Query("SELECT * FROM qy_motive ORDER BY uid"), items = db.Query("SELECT * FROM offline_inventory ORDER BY item"), wallet = db.Query("SELECT * FROM qy_wallet ORDER BY type"), audit = db.Query("SELECT * FROM qy_asset_audit ORDER BY rowid") });
            void Reject(Message request, string code, string label)
            {
                var before = Snapshot(); var replies = Call("CS_MOTIVE_LEVEUP", request);
                check(Response(replies).I("result") == catalog.Code("ENM_TEXT_" + code) && replies.Count == 1 && Snapshot() == before, label);
            }
            Call("CS_ACCOUNT_LOGIN", new()); Call("CS_ROLE_LOGIN", Of(("role_id", role)));
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
            economy.Grant(rules.CurrencyItem, 1_000_000, "test:amplify-coins", gm);
            foreach (var id in rules.ExpItems.Keys) economy.Grant(id, 999, "test:amplify-material", gm);
            var character = economy.Characters().First(); var characterId = character.I("inst_id");
            var definition = content.Economy.Motives.Values.First(m => m.I("Rare") == 5 && m.I("Identity") == content.Characters[character.I("character_id")].I("Identity_Type"));
            economy.Grant(definition.I("ID"), 4, "test:amplify-target", gm);
            target = economy.Motives()[0].I("motive_uniq_id"); var feed = economy.Motives()[1].I("motive_uniq_id"); var locked = economy.Motives()[2].I("motive_uniq_id"); var worn = economy.Motives()[3].I("motive_uniq_id");
            Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", target), ("inst_id", characterId)));
            var beforeStats = economy.Attributes(characterId)!; var beforeMoney = economy.Balance(1); var beforeItems = economy.Stack(material);
            var success = Call("CS_MOTIVE_LEVEUP", Request(target)); var response = Response(success); var saved = economy.Motives().Single(m => m.I("motive_uniq_id") == target);
            check(response.I("result") == 0 && response.I("motive_uniq_id") == target && response.I("old_level") == 1 && response.I("new_level") == 2 && response.I("exp") == 800 && saved.I("level") == 2 && saved.I("exp") == 800, "Observed Amplify native request stores rarity-5 level 1 to 2 with 800 remainder experience");
            check(economy.Stack(material) == beforeItems - 1 && economy.Balance(1) == beforeMoney - 200, "Amplify consumes one actual 1600-EXP material and exactly 200 native coins");
            check(success.Any(r => r.Command == catalog.Ids["SC_MOTIVE_ADD_NTF"]) && success.Any(r => r.Command == catalog.Ids["SC_OUTSIDE_ATTRIB_NTF"]) && economy.Attributes(characterId)!.Any(r => beforeStats.Any(b => b.I("attrib_type") == r.I("attrib_type") && r.I("total_base") > b.I("total_base"))), "Equipped Motive upgrade emits durable native data and real increased owner attributes");
            var requestDiagnostic = GameplayDiagnostics.Request(catalog, new(new() { [2] = (ulong)catalog.Ids["CS_MOTIVE_LEVEUP"] }, catalog.Encode(catalog.Type(catalog.Ids["CS_MOTIVE_LEVEUP"]), Request(target))))!;
            check(requestDiagnostic.Rows("items").Single().I("count") == 1 && GameplayDiagnostics.Reply(catalog, success[0])!.I("new_level") == 2, "Amplify diagnostics record bounded material identities, quantities and actual resulting level");
            Reject(Request(9999999), "MOTIVE_UID_INVALID", "Unknown upgrade target returns the native UID error without spending");
            Reject(Request(target, 0), "MOTIVE_LEVELUP_ITEM_INVALID", "Empty Amplify cannot grant free experience");
            Reject(Request(target, uint.MaxValue), "MOTIVE_LEVELUP_ITEM_INVALID", "Oversized material quantities are bounded before mutation");
            Reject(Request(target, items: [Of(("item_id", 11201001), ("count", 1))]), "MOTIVE_LEVELUP_ITEM_INVALID", "Character experience items cannot become Motive experience");
            Reject(Request(target, items: [Of(("item_id", material), ("count", 1)), Of(("item_id", material), ("count", 1))]), "MOTIVE_REPEAT", "Duplicate material entries cannot bypass validation");
            Reject(Request(target, 0, [feed, feed]), "MOTIVE_REPEAT", "Duplicate Motive material instances fail atomically");
            Reject(Request(target, 0, [target]), "MOTIVE_LEVELUP_USE_SELF", "A Motive cannot consume itself");
            Reject(Request(target, 0, [9999999]), "MOTIVE_UID_INVALID", "Missing feed instance cannot grant experience");
            Save(locked, m => m["lock_state"] = 1L);
            Reject(Request(target, 0, [locked]), "MOTIVE_LOCKED", "Locked Motive material remains owned and unchanged");
            Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", worn), ("inst_id", characterId)));
            Reject(Request(target, 0, [worn]), "MOTIVE_EQUIPED", "Equipped Motive material cannot be destroyed");
            Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", target), ("inst_id", characterId)));
            var souvenir = content.Economy.Motives.Values.First(m => m.I("MotiveType") == rules.SouvenirType);
            economy.Grant(souvenir.I("ID"), 1, "test:souvenir", gm); var souvenirId = economy.Motives().Single(m => m.I("motive_id") == souvenir.I("ID")).I("motive_uniq_id");
            Reject(Request(target, 0, [souvenirId]), "MOTIVE_SOUVENIR_CANNOT_COST", "Souvenir cards cannot become Amplify materials");
            db.Execute("INSERT INTO qy_player(id,name,second_name,map) SELECT 999,name,second_name,map FROM qy_player WHERE id=$p0", role);
            db.Execute("UPDATE qy_motive SET role=999 WHERE uid=$p0", worn);
            Reject(Request(target, 0, [worn]), "MOTIVE_UID_INVALID", "Another role's Motive instance cannot become material");
            db.Execute("UPDATE qy_motive SET role=$p0 WHERE uid=$p1", role, worn);
            Save(worn, m => m["exp"] = (long)uint.MaxValue);
            Reject(Request(target, 0, [worn]), "MOTIVE_CONF_INVALID", "Corrupt material experience cannot bypass saved-state validation");
            Save(worn, m => m["exp"] = 0L);
            var beforeFeed = economy.Motives().Single(m => m.I("motive_uniq_id") == target); var expected = rules.Plan(5, beforeFeed.I("level"), beforeFeed.I("exp"), 0, rules.RecycleExperience(5, 1));
            var fed = Call("CS_MOTIVE_LEVEUP", Request(target, 0, [feed]));
            check(Response(fed).I("result") == 0 && Response(fed).I("new_level") == expected.Level && economy.Motives().All(m => m.I("motive_uniq_id") != feed) && catalog.Decode(fed.Single(r => r.Command == catalog.Ids["SC_MOTIVE_REMOVE_NTF"])).Numbers("motive_uniq_ids").SequenceEqual([feed]), "Valid unlocked Motive material is consumed once with its authored rarity experience and native removal event");
            Reject(Request(target, 0, [feed]), "MOTIVE_UID_INVALID", "Repeating a consumed-instance request cannot charge or grant twice");
            var oldMoney = economy.Balance(1); db.Execute("UPDATE qy_wallet SET amount=0 WHERE role=$p0 AND type=1", role);
            Reject(Request(target, 10), "PARAM_NOT_VALID", "Insufficient coins roll back material spending and asset audits");
            db.Execute("UPDATE qy_wallet SET amount=$p0 WHERE role=$p1 AND type=1", oldMoney, role);
            var oldCount = economy.Stack(material); db.Execute("UPDATE offline_inventory SET count=0 WHERE role=$p0 AND item=$p1", role, material);
            Reject(Request(target), "PARAM_NOT_VALID", "Missing EXP material cannot alter card or wallet");
            db.Execute("UPDATE offline_inventory SET count=$p0 WHERE role=$p1 AND item=$p2", oldCount, role, material);
            var beforeFailure = Snapshot();
            db.Execute("CREATE TRIGGER fail_motive_growth BEFORE UPDATE OF data ON qy_motive BEGIN SELECT RAISE(ABORT,'test failure'); END");
            var injected = false; try { Call("CS_MOTIVE_LEVEUP", Request(target, 1, [worn])); } catch (SqliteException) { injected = true; }
            db.Execute("DROP TRIGGER fail_motive_growth");
            check(injected && Snapshot() == beforeFailure, "A forced final-card-write failure rolls back spent materials, coins, material instances and audits");
            var goodState = economy.Motives().Single(m => m.I("motive_uniq_id") == target);
            Save(target, m => m["exp"] = (long)uint.MaxValue);
            Reject(Request(target), "MOTIVE_CONF_INVALID", "Corrupt stored experience cannot enter upgrade arithmetic");
            Save(target, m => { m["exp"] = goodState.I("exp"); m["refine"] = 99L; });
            Reject(Request(target), "MOTIVE_CONF_INVALID", "Unavailable refinement attributes are explicitly rejected before consuming resources");
            Save(target, m => { m["refine"] = 1L; m["level"] = 19L; m["exp"] = 0L; });
            var capRequest = Request(target, 50); var capPlan = rules.Plan(5, 19, 0, 0, rules.ExpItems[material] * 50); var refunds = rules.RecycleItems(capPlan.Excess); var countsBefore = rules.ExpItems.Keys.ToDictionary(id => id, economy.Stack);
            var capped = Call("CS_MOTIVE_LEVEUP", capRequest); var capReply = Response(capped);
            check(capReply.I("result") == 0 && capReply.I("new_level") == 20 && capReply.I("exp") == 0 && capReply.Rows("recycle_items").Select(r => (r.I("item_id"), r.I("count"))).SequenceEqual(refunds), "Overflow reaches the authored break cap and returns explicitly labelled local-policy recycle items");
            check(rules.ExpItems.Keys.All(id => economy.Stack(id) == countsBefore[id] - (id == material ? 50 : 0) + refunds.Where(r => r.Item == id).Sum(r => r.Count)), "Refund response matches the actual material balance changes exactly");
            Reject(Request(target), "MOTIVE_LEVEL_REACHED_MAX", "Further Amplify at the current break cap returns the native cap error without charging");
            expectedLevel = 20; expectedExp = 0; durable = JsonSerializer.Serialize(economy.Motives());
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, db, content, role); economy.Initialize(); var m = economy.Motives().Single(m => m.I("motive_uniq_id") == target);
            check(m.I("level") == expectedLevel && m.I("exp") == expectedExp && JsonSerializer.Serialize(economy.Motives()) == durable && economy.Characters().All(c => economy.Attributes(c.I("inst_id")) != null), "Amplified equipped Motive and owner attributes survive SQLite reopening without resetting progress");
        }
    }
}
