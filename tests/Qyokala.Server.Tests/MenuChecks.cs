using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class MenuChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "main-menus.sqlite3"); const long role = GameApplication.Role;
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 61, 32014); var economy = new Economy(catalog, db, content, role);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Message First(string name, Message request) => catalog.Decode(Call(name, request)[0]);
            Call("CS_ACCOUNT_LOGIN", new());
            var login = First("CS_ROLE_LOGIN", Of(("role_id", role))); var map = login.I("map_id");
            Call("CS_ENTER_MAP", Of(("role_id", role), ("map_id", map))); Call("CS_FIN_ENTER_MAP", Of(("role_id", role), ("map_id", map)));
            var quest = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task"));
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
            check(content.Menus.NewbieStages.Count == 8 && content.Menus.NewbieTargets.Count == 52 && content.Menus.Achievements.Count == 265 && content.Menus.StoreGoods.Count == 42,
                "Menu content contains the recovered stage, target, achievement, and Store definitions");
            var audit = Qyokala.Server.MenuAudit.Audit(content);
            check(audit.Rows("main_menus").Length == 17 && audit.Rows("main_menus").All(m => !m.Flag("ui_tested_this_audit")) && audit.Rows("main_menus").Single(m => m.Text("label") == "Partners").Text("native_group") == "MainMenu_TeamShow", "Every screenshot menu maps to its actual native jump and distinguishes backend evidence from UI testing");
            var newbie = First("CS_NEWBIE_GET_DATA_REQUEST", new());
            check(newbie.I("result") == 0 && newbie.Rows("newbies").Length == 52 && newbie.Rows("stages").Length == 8 && newbie.Rows("stages").Single(s => s.I("stage_id") == 1).Flag("is_unlocked") && newbie.Rows("stages").Where(s => s.I("stage_id") != 1).All(s => !s.Flag("is_unlocked")), "Phase Plan supplies every authored target and explicitly local sequential stage state");
            check(First("CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST", Of(("newbie_id", 101))).I("result") != 0 && First("CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST", Of(("stage_id", 1))).I("result") != 0,
                "Unfinished character-level target and stage cannot grant Phase Plan rewards");
            db.Execute("UPDATE qy_character SET level=20 WHERE role=$p0", role);
            var updated = First("CS_NEWBIE_GET_DATA_REQUEST", new());
            check(updated.Rows("newbies").Single(n => n.I("newbie_id") == 101).Flag("is_finish") && updated.Rows("newbies").Single(n => n.I("newbie_id") == 102).I("progress") == 0,
                "Actual character level satisfies its authored objective without inventing a savepoint unlock");
            var claim = First("CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST", Of(("newbie_id", 101)));
            var after = JsonSerializer.Serialize(economy.Bag()); var levels = JsonSerializer.Serialize(economy.LevelData());
            check(claim.I("result") == 0 && First("CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST", Of(("newbie_id", 101))).I("result") == 0 && after == JsonSerializer.Serialize(economy.Bag()) && levels == JsonSerializer.Serialize(economy.LevelData()),
                "Phase Plan target rewards commit once and remain idempotent across retried claims");
            db.Execute("UPDATE qy_character SET level=1 WHERE role=$p0", role);
            check(First("CS_NEWBIE_GET_DATA_REQUEST", new()).Rows("newbies").Single(n => n.I("newbie_id") == 101).Flag("is_finish"), "Recorded objective completion does not regress when the underlying character state changes");
            check(First("CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST", Of(("newbie_id", 999999))).I("result") != 0 && First("CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST", Of(("stage_id", 2))).I("result") != 0,
                "Unknown target IDs and locked later stages reject reward claims");
            var achievement = content.Menus.Achievements.Values.First(a => a.I("SubType") == content.Systems.Enums.Child("GlobalEventSub").I("GES_Task") && a.List("Args").SequenceEqual(new object[] { "10001" }));
            var achievementQuery = First("CS_ACHIEVEMENT_QUERY", new()).Child("data");
            check(achievementQuery.Rows("achievement_list").Length == 265 && achievementQuery.Rows("achievement_group_list").Length == 21 && achievementQuery.Rows("achievement_list").Single(a => a.I("achievement_id") == achievement.I("ID")).I("finish_time") == 0,
                "Achievement menu has complete native lists and an unfinished story does not earn its completion reward");
            db.Execute("UPDATE offline_quest SET finished=1 WHERE role=$p0 AND type=1 AND task=10001", role);
            var finishedAchievement = First("CS_ACHIEVEMENT_QUERY", new()).Child("data").Rows("achievement_list").Single(a => a.I("achievement_id") == achievement.I("ID"));
            check(finishedAchievement.I("finish_time") > 0 && finishedAchievement.I("progress") == achievement.I("NeedCount"), "Persisted task completion produces a durable achievement finish timestamp");
            var rewardRequest = Of(("all_achievement_ids", new[] { achievement.I("ID") }));
            check(First("CS_ACHIEVEMENT_CLAIM_REWARD", rewardRequest).I("result") == 0, "Finished achievement grants its authored reward");
            var wallet = JsonSerializer.Serialize(economy.Wallet());
            var retry = First("CS_ACHIEVEMENT_CLAIM_REWARD", rewardRequest);
            check(retry.I("result") == 0 && retry.Numbers("all_achievement_ids").SequenceEqual(new[] { achievement.I("ID") }) && wallet == JsonSerializer.Serialize(economy.Wallet()), "Achievement retry acknowledges the claimed ID without duplicating its currency reward");
            check(First("CS_ACHIEVEMENT_CLAIM_REWARD", Of(("all_achievement_ids", new[] { achievement.I("ID"), achievement.I("ID") }))).I("result") != 0, "Duplicate IDs in a reward batch are rejected");
            db.Execute("UPDATE offline_quest SET finished=0 WHERE role=$p0 AND type=1 AND task=10001", role);
            var store = First("CS_STORE_GOODS_LIST_REQ", Of(("charge_type", 4)));
            check(store.I("result") == 0 && store.I("charge_type") == 4 && store.Rows("goods").Length == 33 && store.Rows("goods").Single(g => g.I("id") == 30030).Text("original_price") == "160", "Store returns the authored item catalog and native price bytes instead of result 100");
            check(content.Menus.ChargeTypes.All(type => First("CS_STORE_GOODS_LIST_REQ", Of(("charge_type", type))).I("result") == 0), "Each native Store tab returns a valid list, including locally empty categories");
            check(First("CS_STORE_GOODS_LIST_REQ", Of(("charge_type", uint.MaxValue))).I("result") != 0, "Unknown Store categories are rejected");
            var gifts = First("CS_STORE_GOODS_LIST_REQ", Of(("charge_type", 3))).Rows("goods");
            check(gifts.Length == 9 && gifts.Where(g => g.I("currency_type") == content.Menus.Enums.Child("StoreCurrencyType").I("FiatCurrency")).All(g => g.Flag("system_disable") && g.I("limit_count_once") == 0 && g.Bytes("original_price").Length == 0), "Real-money products remain visibly disabled without fabricated SDK prices or external orders");
            economy.Grant(770002, 1000, "fixture:store-funds", gm);
            var product = content.Menus.StoreGoods[30030]; var beforeQuantity = economy.OwnedQuantity(product.I("Item_Id")); var beforeFunds = economy.OwnedQuantity(770002);
            var buy = First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 4), ("id", 30030), ("num", 2)));
            check(buy.I("result") == 0 && economy.OwnedQuantity(product.I("Item_Id")) == beforeQuantity + 2 * product.I("Item_num") && economy.OwnedQuantity(770002) == beforeFunds - 320,
                "Native Store purchase deducts exact game currency and grants actual items atomically");
            var state = JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag());
            check(First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 3), ("id", 30030), ("num", 1))).I("result") != 0 && First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 4), ("id", 30030), ("num", 0))).I("result") != 0 && First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 4), ("id", 30030), ("num", 1001))).I("result") != 0 && state == JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag()),
                "Cross-category and out-of-bound Store purchases preserve the save");
            check(First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 4), ("id", 30004), ("num", 1))).I("result") != 0 && state == JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag()), "Unrecovered monthly reset policies cannot consume Store currency");
            var ledger = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_shop_purchase ORDER BY role,goods,period"));
            check(First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 4), ("id", 30030), ("num", 100))).I("result") != 0 && state == JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag()) && ledger == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_shop_purchase ORDER BY role,goods,period")), "Insufficient Store funds preserve assets and the purchase ledger");
            var item = product.I("Item_Id"); var held = economy.OwnedQuantity(item); var cap = content.Items[item].I("HoldLimit");
            void SetHeld(long value)
            {
                if (content.Economy.CurrencyItems.TryGetValue(item, out var currency)) db.Execute("INSERT INTO qy_wallet VALUES($p0,$p1,$p2) ON CONFLICT(role,type) DO UPDATE SET amount=excluded.amount", role, currency, value);
                else db.Execute("INSERT INTO offline_inventory VALUES($p0,$p1,$p2) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, item, value);
            }
            SetHeld(cap);
            var cappedState = JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag());
            var auditCount = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit").Single().I("n");
            check(First("CS_STORE_GOODS_BUY_REQ", Of(("charge_type", 4), ("id", 30030), ("num", 1))).I("result") != 0 && cappedState == JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag()) && ledger == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_shop_purchase ORDER BY role,goods,period")) && auditCount == db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit").Single().I("n"), "An item-cap failure after spending rolls back the debit, reward, ledger, and audit rows");
            SetHeld(held);
            var skills = First("CS_WORLD_SKILL_TREE_DATA_REQ", new());
            check(skills.I("result") == 0 && skills.Rows("trees").SelectMany(t => t.Rows("nodes")).Count() == 45 && skills.Rows("trees").All(t => t.I("skill_points") == 0 && t.Rows("nodes").All(n => n.I("level") == 0)), "Detective skill query returns all authored nodes with the explicit local untrained state");
            check(First("CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ", Of(("node_id", 1), ("tree_type", 1))).I("result") == catalog.Code("ENM_TEXT_WORLD_SKILL_TREE_NO_SKILL_POINTS") && state == JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(economy.Bag()), "Unfunded skill upgrades return the native no-points error without spending the user's assets");
            check(First("CS_MONEY_CHARGE_GOODS_LIST_REQ", new()).I("result") == 0, "Offline top-up catalog responds without starting a payment path");
            foreach (var name in new[] { "CS_ACTIVITY_LIST_REQ", "CS_DUNGEONS_FULL_DATA", "CS_REQ_CHARACTER_LIST", "CS_CHARACTER_TEAMS", "CS_INTEL_CENTER_INFO_REQ", "CS_ITEM_BAG_GET_LIST", "CS_REQ_TASK_LIST", "CS_Get_Pool_Info_Req", "CS_MAP_GET_ALL_TARGETS", "CS_REQ_AFFINITY_INFO", "CS_HOUSE_INFO_REQ", "CS_CASE_DATA", "CS_LETTER_ALL_REQ", "CS_MAIL_GET_LIST", "CS_REQ_SETTING" })
            {
                var result = Call(name, new()); check(result.Count > 0 && result.All(r => catalog.Decode(r) != null), "Screenshot menu initialization remains decodable: " + name);
            }
            check(quest == JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")) && db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok" && db.Query("PRAGMA foreign_key_check").Length == 0,
                "Menu queries and rewards do not skip story steps or corrupt the disposable database");
            Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/level max")));
            var progress = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/character max")));
            check(progress.Where(r => r.Command == catalog.Ids["SC_NEWBIE_PROGRESS_UPDATE_NTF"]).SelectMany(r => catalog.Decode(r).Rows("newbies")).Any(n => n.I("newbie_id") == 201 && n.Flag("is_finish")), "Character growth pushes changed Phase Plan targets to an already-open client without requiring a new query");
            check(progress.Any(r => r.Command == catalog.Ids["SC_ACHIEVEMENT_COMPLETE_NOTIFY"]), "State changes push native achievement progress notifications after the achievement snapshot is requested");
            var repeatedProgress = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/character max")));
            check(repeatedProgress.All(r => r.Command != catalog.Ids["SC_NEWBIE_PROGRESS_UPDATE_NTF"] && r.Command != catalog.Ids["SC_ACHIEVEMENT_COMPLETE_NOTIFY"]), "An unchanged repeated action does not flood the client with duplicate objective progress notifications");
        }
        using var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql"));
        check(reopened.Query("SELECT 1 FROM qy_unlock WHERE role=$p0 AND kind='newbie_claim' AND id=101", role).Length == 1 && reopened.Query("SELECT finished FROM qy_objective_progress WHERE role=$p0 AND kind='newbie' AND id=101", role).Single().I("finished") > 0,
            "Phase Plan claims and monotonic objective state survive reopening");
    }
}
