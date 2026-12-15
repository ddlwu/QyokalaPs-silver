using System.Text.Json;
using Microsoft.Data.Sqlite;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class MotiveOperationChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role; var rules = content.MotiveProgression;
        var path = Path.Combine(temp, "motive-refine-break-decompose.sqlite3"); string final = "";
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 181, 33014); var economy = new Economy(catalog, db, content, role); economy.Initialize(); db.Execute("DELETE FROM offline_quest");
            List<Envelope> Call(string name, Message value) { var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), value)))!; }
            Message Reply(List<Envelope> replies, string name) => catalog.Decode(replies.Single(r => r.Command == catalog.Ids[name]));
            string Snapshot() => JsonSerializer.Serialize(new { m = db.Query("SELECT * FROM qy_motive ORDER BY uid"), bag = economy.Bag(), wallet = economy.Wallet(), audit = db.Query("SELECT * FROM qy_asset_audit ORDER BY rowid") });
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
            long New(long id)
            {
                economy.Grant(id, 1, "test:motive-operation", gm); return economy.Motives().Max(m => m.I("motive_uniq_id"));
            }
            void Save(long uid, Action<Message> edit)
            {
                var state = economy.Motives().Single(m => m.I("motive_uniq_id") == uid); edit(state);
                db.Execute("UPDATE qy_motive SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.CmdMotiveData", state), role, uid);
            }
            void Reject(string name, Message value, string code, string label)
            {
                var before = Snapshot(); var replies = Call(name, value); var response = name.Replace("CS_", "SC_", StringComparison.Ordinal);
                check(Reply(replies, response).I("result") == catalog.Code("ENM_TEXT_" + code) && before == Snapshot(), label);
            }
            Message Refine(long uid, params long[] materials) => Of(("motive_uniq_id", uid), ("refine_motive_uniq_ids", materials));
            Message Decompose(params long[] ids) => Of(("motive_uniq_ids", ids));
            Call("CS_ACCOUNT_LOGIN", new()); Call("CS_ROLE_LOGIN", Of(("role_id", role)));
            var character = economy.Characters().First(); var inst = character.I("inst_id");
            var template = content.Economy.Motives.Values.First(m => m.I("Rare") == 5 && m.I("Identity") == content.Characters[character.I("character_id")].I("Identity_Type") && rules.RefineCaps[m.I("ID")] == 5);
            var target = New(template.I("ID")); var first = New(template.I("ID")); var second = New(template.I("ID")); var unused = New(template.I("ID"));
            Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", target), ("inst_id", inst)));
            Save(target, m => m["lock_state"] = 1L); var attributesBefore = JsonSerializer.Serialize(economy.Attributes(inst));
            Reject("CS_MOTIVE_REFINEUP", Refine(target, first, first), "MOTIVE_REPEAT", "Repeated refinement material UID cannot be consumed twice");
            Reject("CS_MOTIVE_REFINEUP", Refine(target, target), "MOTIVE_LEVELUP_USE_SELF", "Refinement cannot destroy its own target");
            Save(first, m => m["lock_state"] = 1L);
            Reject("CS_MOTIVE_REFINEUP", Refine(target, first), "MOTIVE_LOCKED", "Locked duplicate refinement source remains intact");
            Save(first, m => m["lock_state"] = 0L);
            var wrong = New(content.Economy.Motives.Keys.First(id => id != template.I("ID")));
            Reject("CS_MOTIVE_REFINEUP", Refine(target, wrong), "MOTIVE_LEVELUP_ITEM_INVALID", "Different Motive templates cannot count as matching duplicates");
            var protectedSource = New(template.I("ID")); Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", protectedSource), ("inst_id", inst)));
            Reject("CS_MOTIVE_REFINEUP", Refine(target, protectedSource), "MOTIVE_EQUIPED", "Equipped refinement sources cannot be consumed");
            Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", target), ("inst_id", inst)));
            db.Execute("INSERT INTO qy_player(id,name,second_name,map) SELECT 999,name,second_name,map FROM qy_player WHERE id=$p0", role);
            db.Execute("UPDATE qy_motive SET role=999 WHERE uid=$p0", first);
            Reject("CS_MOTIVE_REFINEUP", Refine(target, first), "MOTIVE_UID_INVALID", "Another role's duplicate is not a refinement material");
            db.Execute("UPDATE qy_motive SET role=$p0 WHERE uid=$p1", role, first);
            var beforeFailure = Snapshot(); db.Execute("CREATE TEMP TRIGGER fail_refine BEFORE UPDATE OF data ON qy_motive BEGIN SELECT RAISE(ABORT,'test failure'); END");
            var failed = false; try { Call("CS_MOTIVE_REFINEUP", Refine(target, first)); } catch (SqliteException) { failed = true; }
            db.Execute("DROP TRIGGER fail_refine"); check(failed && Snapshot() == beforeFailure, "Failed target refinement write restores deleted duplicates and audits atomically");
            Save(first, m => m["refine"] = 2L); Save(second, m => m["refine"] = 2L);
            var walletBefore = JsonSerializer.Serialize(economy.Wallet()); var refined = Call("CS_MOTIVE_REFINEUP", Refine(target, first, second, unused)); var response = Reply(refined, "SC_MOTIVE_REFINEUP");
            check(response.I("result") == 0 && response.I("old_refine") == 1 && response.I("current_refine") == 5 && economy.Motives().All(m => m.I("motive_uniq_id") != first && m.I("motive_uniq_id") != second) && economy.Motives().Any(m => m.I("motive_uniq_id") == unused), "Refined duplicates contribute their tiers in order; extra material after the cap is left owned");
            check(JsonSerializer.Serialize(economy.Wallet()) == walletBefore && JsonSerializer.Serialize(economy.Attributes(inst)) != attributesBefore && refined.Any(r => r.Command == catalog.Ids["SC_OUTSIDE_ATTRIB_NTF"]) && economy.Motives().Single(m => m.I("motive_uniq_id") == target).I("lock_state") == 1, "Refinement changes equipped attributes, preserves target lock and does not invent a coin fee");
            Reject("CS_MOTIVE_REFINEUP", Refine(target, unused), "MOTIVE_REFINE_MAX", "Max refinement rejects further materials without deleting them");
            var expItem = rules.Constants["LevelUpItemID1"]; economy.Grant(expItem, 1, "test:refined-amplify", gm); economy.Grant(1, 200, "test:refined-amplify-coins", gm);
            var amplified = Call("CS_MOTIVE_LEVEUP", Of(("motive_uniq_id", target), ("items", new[] { Of(("item_id", expItem), ("count", 1)) })));
            check(Reply(amplified, "SC_MOTIVE_LEVEUP").I("result") == 0 && economy.Motives().Single(m => m.I("motive_uniq_id") == target).I("refine") == 5 && economy.Attributes(inst) != null, "A fully refined equipped Motive can still Amplify through the normal native item-cost path");
            Reject("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target)), "MOTIVE_NEED_LEVEL_UP", "Breakthrough requires the current tier's level cap");
            economy.Grant(1, 1_000_000, "test:break-funding", gm);
            var costs = rules.BreakCosts.Where(p => p.Key.Template == template.I("BreakTemplateID")).Select(p => p.Value).ToArray();
            foreach (var item in costs.SelectMany(c => c.Numbers("CostItemID")).Distinct()) economy.Grant(item, 999 - economy.Stack(item), "test:break-materials", gm);
            Save(target, m => { m["level"] = rules.Caps[0]; m["exp"] = 0L; });
            var initialCost = rules.BreakCosts[(template.I("BreakTemplateID"), 0)]; var firstCostItem = initialCost.Numbers("CostItemID")[0];
            var savedCount = economy.Stack(firstCostItem); db.Execute("UPDATE offline_inventory SET count=0 WHERE role=$p0 AND item=$p1", role, firstCostItem);
            Reject("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target)), "MOTIVE_BREAK_ITEM_NOT_ENOUGH", "Missing breakthrough materials preserve all other balances and progress");
            db.Execute("UPDATE offline_inventory SET count=$p0 WHERE role=$p1 AND item=$p2", savedCount, role, firstCostItem);
            var savedMoney = economy.Balance(1); db.Execute("UPDATE qy_wallet SET amount=0 WHERE role=$p0 AND type=1", role);
            Reject("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target)), "MOTIVE_BREAK_MONEY_NOT_ENOUGH", "Insufficient breakthrough coins do not consume materials");
            db.Execute("UPDATE qy_wallet SET amount=$p0 WHERE role=$p1 AND type=1", savedMoney, role);
            beforeFailure = Snapshot(); db.Execute("CREATE TEMP TRIGGER fail_break BEFORE UPDATE OF data ON qy_motive BEGIN SELECT RAISE(ABORT,'test failure'); END");
            failed = false; try { Call("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target))); } catch (SqliteException) { failed = true; }
            db.Execute("DROP TRIGGER fail_break"); check(failed && Snapshot() == beforeFailure, "Failed breakthrough write restores paid materials, coins and audits");
            for (var tier = 0L; tier < rules.BreakCaps[template.I("BreakTemplateID")]; tier++)
            {
                Save(target, m => { m["level"] = rules.Caps[tier]; m["exp"] = 0L; });
                var cost = rules.BreakCosts[(template.I("BreakTemplateID"), tier)];
                if (tier == 1)
                {
                    Reject("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target)), "MOTIVE_BREAK_NEED_WORLD_LEVEL", "Second breakthrough checks its authored current-tier world requirement");
                    db.Execute("UPDATE qy_progression SET world=$p0 WHERE role=$p1", content.Economy.WorldLevels.Keys.Max(), role);
                }
                var moneyBefore = economy.Balance(1); var countsBefore = cost.Numbers("CostItemID").ToDictionary(id => id, economy.Stack);
                var broken = Call("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target))); var br = Reply(broken, "SC_MOTIVE_BREAK");
                check(br.I("result") == 0 && br.I("old_break_level") == tier && br.I("new_break_level") == tier + 1 && economy.Balance(1) == moneyBefore - cost.I("CostCurrency") && cost.Numbers("CostItemID").Select((id, n) => economy.Stack(id) == countsBefore[id] - cost.Numbers("CostItemCount")[n]).All(x => x), "Native breakthrough pays exact authored item/coin costs for tier " + tier);
                check(economy.Attributes(inst) != null && broken.Any(r => r.Command == catalog.Ids["SC_OUTSIDE_ATTRIB_NTF"]), "Refined equipped Motive attributes remain available after breakthrough " + tier);
            }
            var finalState = economy.Motives().Single(m => m.I("motive_uniq_id") == target);
            check(finalState.I("skin_id") == template.I("BreakSkinID") && finalState.I("break_level") == 7, "The seventh authored breakthrough selects the matching configured break skin");
            Reject("CS_MOTIVE_BREAK", Of(("motive_uniq_id", target)), "MOTIVE_BREAK_REACHED_MAX", "Final breakthrough cap cannot charge again");
            var blue = content.Economy.Motives.Values.First(m => m.I("Rare") == 3 && m.I("MotiveType") != rules.SouvenirType); var source = New(blue.I("ID"));
            var souvenir = New(content.Economy.Motives.Values.First(m => m.I("MotiveType") == rules.SouvenirType).I("ID"));
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(souvenir), "MOTIVE_DECOMPOSE_SOUVENIR", "Souvenir decomposition uses its native protected-card error without deleting it");
            Save(souvenir, m => m["break_level"] = 7L);
            Reject("CS_MOTIVE_BREAK", Of(("motive_uniq_id", souvenir)), "MOTIVE_CONF_INVALID", "A generic numerical attribute profile does not authorize an impossible souvenir breakthrough tier");
            Save(souvenir, m => m["break_level"] = 0L);
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(source, source), "MOTIVE_REPEAT", "Duplicate decomposition IDs cannot multiply refunds");
            Save(source, m => m["lock_state"] = 1L);
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(source), "MOTIVE_LOCKED", "Locked decomposition source is preserved"); Save(source, m => m["lock_state"] = 0L);
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(unused), "MOTIVE_DECOMPOSE_SSR", "Five-star cards cannot be decomposed");
            Save(source, m => m["exp"] = 1L);
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(source), "MOTIVE_DECOMPOSE_DEVELOPED", "Developed-card settlement remains explicitly gated rather than discarding invested experience"); Save(source, m => m["exp"] = 0L);
            var award = rules.DecomposeItems(rules.RecycleExperience(3, 1));
            foreach (var item in award) { var amount = content.Items[item.Item].I("HoldLimit") - economy.Stack(item.Item); if (amount > 0) economy.Grant(item.Item, amount, "test:full-decompose-output", gm); }
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(source), "PARAM_NOT_VALID", "A full refund stack rolls back source deletion and audits");
            foreach (var item in award) economy.Exchange([(item.Item, item.Count)], [], "test:make-refund-room", gm);
            var beforeRefund = award.ToDictionary(i => i.Item, i => economy.Stack(i.Item)); var decomposed = Call("CS_MOTIVE_DECOMPOSE", Decompose(source));
            check(Reply(decomposed, "SC_MOTIVE_DECOMPOSE").I("result") == 0 && economy.Motives().All(m => m.I("motive_uniq_id") != source) && award.All(i => economy.Stack(i.Item) == beforeRefund[i.Item] + i.Count), "Base-level normal card decomposition removes one real instance and grants the exact documented local refund");
            Reject("CS_MOTIVE_DECOMPOSE", Decompose(source), "MOTIVE_UID_INVALID", "A consumed decomposition instance cannot refund twice");
            final = JsonSerializer.Serialize(economy.Motives());
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, db, content, role); economy.Initialize();
            check(JsonSerializer.Serialize(economy.Motives()) == final && economy.Characters().All(c => economy.Attributes(c.I("inst_id")) != null), "Refined, fully broken and skinned Motive state survives SQLite reopening with valid owner attributes");
        }
    }
}
