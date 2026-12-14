using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class EconomyChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role;
        var path = Path.Combine(temp, "economy.sqlite3");
        var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        var reference = Message.Json(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures/owned_attributes_reference.json")));
        check(reference.Text("client_sha256") == Catalog.ClientSha256, "Owned attribute reference matches the current client build");
        foreach (var row in reference.Rows("cases"))
        {
            var actual = content.OwnedAttributes.Build(row.I("character"), row.I("level"), row.I("break_level"), row.Numbers("equipment"), row.I("motive"));
            var expected = row.Rows("attributes");
            check(actual != null && actual.Length == expected.Length && actual.All(a => expected.Any(e => e.I("attrib_type") == a.I("attrib_type") && e.I("total_base") == a.I("total_base") && e.I("total_add") == a.I("total_add") && e.I("total_multi") == a.I("total_multi"))), $"Owned calculation matches independently executed native combination {row.I("character")}/{row.I("level")}");
        }
        void Reject(Action f, string name)
        {
            try { f(); } catch (Exception e) when (e is ArgumentException or ProtocolException or OverflowException) { check(true, name); return; }
            check(false, name);
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 40, 30014);
            var economy = new Economy(catalog, db, content, role);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Call("CS_ACCOUNT_LOGIN", new());
            var coins = economy.Grant(1, 500, "test:coins", gm);
            check(coins.Count == 1 && coins[0].Command == catalog.Ids["SC_MONEY_UPDATE"] && catalog.Decode(coins[0]).I("amount") == 500, "Currency uses native money update with resulting balance");
            check(economy.Bag().All(r => r.I("item_id") != 1) && economy.Stack(1) == 0, "Wallet is not duplicated in the bag");
            economy.Grant(770013, 10, "test:alias", gm); economy.Grant(21100007, 20, "test:alias", gm);
            check(economy.Balance(13) == 30, "Verified currency aliases share one balance");
            Reject(() => economy.Grant(1, 0, "test:invalid", gm), "Zero grant rejected");
            Reject(() => economy.Grant(1, long.MaxValue, "test:invalid", gm), "Oversized grant rejected");
            Reject(() => economy.Grant(999999999, 1, "test:unknown", gm), "Unknown item rejected");
            var ceiling = content.Items[1].I("HoldLimit");
            db.Execute("UPDATE qy_wallet SET amount=$p0 WHERE role=$p1 AND type=1", ceiling, role);
            var auditBefore = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n");
            Reject(() => economy.Grant(1, 1, "test:overflow", gm), "HoldLimit cannot wrap or silently clamp");
            check(economy.Balance(1) == ceiling && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n") == auditBefore, "Rejected grant preserves balance and audit");
            db.Execute("UPDATE qy_wallet SET amount=500 WHERE role=$p0 AND type=1", role);
            economy.Grant(11201003, 5, "test:stack", gm);
            check(economy.Stack(11201003) == 5, "Ordinary material persists as a stack");
            var original = economy.Characters().Single(); var characterId = original.I("inst_id");
            var initialAttributes = economy.Attributes(characterId)!;
            check(initialAttributes.Length == content.InitialCharacter.Rows("attributes").Length && initialAttributes.All(row => content.InitialCharacter.Rows("attributes").Any(expected => expected.I("attrib_type") == row.I("attrib_type") && expected.I("total_base") == row.I("total_base") && expected.I("total_add") == row.I("total_add") && expected.I("total_multi") == row.I("total_multi"))), "New owned-attribute calculator preserves the independently captured initial protagonist");
            economy.Grant(11201001, 1, "test:experience-material", gm);
            var levelUp = catalog.Decode(Call("CS_REQ_CHARACTER_LEVEL_UP", Of(("inst_id", characterId), ("items", new[] { Of(("item_id", 11201001), ("count", 1)) })))[0]);
            check(levelUp.I("result") == 0 && levelUp.Child("current_data").I("level") == 2 && levelUp.Child("current_data").I("exp") == 1000 && economy.Balance(1) == 260 && economy.Stack(11201001) == 0, "Character level-up uses exact 2000 material XP, 1000 level cost, and 240 coins");
            var beforeInvalid = economy.Characters().Single().Copy();
            check(catalog.Decode(Call("CS_REQ_CHARACTER_LEVEL_UP", Of(("inst_id", characterId), ("items", new[] { Of(("item_id", 11201003), ("count", uint.MaxValue)) })))[0]).I("result") != 0 && economy.Characters().Single().I("level") == beforeInvalid.I("level"), "Oversized character material request cannot modify growth");
            economy.Grant(1, 240, "test:restore-test-coins", gm);
            economy.Grant(71201011, 2, "test:equipment", gm); economy.Grant(12031001, 2, "test:motive", gm);
            check(economy.Equipment().Length == 2 && economy.Equipment().Select(r => r.I("uid")).Distinct().Count() == 2, "Equipment copies have distinct instance IDs");
            check(economy.Motives().Length == 2 && economy.Motives().All(r => r.I("level") == 1 && r.I("refine") == 1), "Motive copies use recovered initial state");
            check(economy.Bag().All(r => r.I("item_id") != 71201011 && r.I("item_id") != 12031001), "Instanced possessions are absent from stack bag");
            var motiveUid = economy.Motives()[0].I("motive_uniq_id");
            var equipMotive = catalog.Decode(Call("CS_MOTIVE_EQUIP", Of(("motive_uniq_id", motiveUid), ("inst_id", characterId)))[0]);
            check(equipMotive.I("result") == 0 && economy.Characters().Single().I("motive_uniq_id") == motiveUid, "Motive equip persists native character ownership");
            check(catalog.Decode(Call("CS_MOTIVE_UNEQUIP", Of(("motive_uniq_id", motiveUid), ("inst_id", characterId)))[0]).I("result") == 0 && economy.Characters().Single().I("motive_uniq_id") == 0, "Motive unequip restores empty ownership");
            check(catalog.Decode(Call("CS_EQUIPMENT_WEAR", Of(("uid", economy.Equipment()[0].I("uid")), ("owner_uid", characterId)))[0]).I("result") != 0, "Level-two character cannot wear level-twenty equipment");
            db.Execute("UPDATE qy_character SET level=20 WHERE instance=$p0", characterId);
            var gearUid = economy.Equipment()[0].I("uid");
            check(catalog.Decode(Call("CS_EQUIPMENT_WEAR", Of(("uid", gearUid), ("owner_uid", characterId)))[0]).I("result") == 0 && economy.Equipment()[0].I("owner_uid") == characterId, "Eligible character can equip the recovered equipment slot");
            check(economy.Attributes(characterId) != null, "Equipped character attributes remain available");
            check(catalog.Decode(Call("CS_EQUIPMENT_UNWEAR", Of(("uid", gearUid), ("owner_uid", characterId)))[0]).I("result") == 0, "Equipment unwear persists");
            db.Execute("UPDATE qy_character SET level=2 WHERE instance=$p0", characterId);
            var equipmentUid = economy.Equipment()[0].I("uid");
            check(catalog.Decode(Call("CS_EQUIPMENT_LOCK", Of(("uid", equipmentUid), ("lock_state", true)))[0]).I("result") == 0 && economy.Equipment()[0].Flag("is_lock"), "Equipment lock is persistent");
            check(catalog.Decode(Call("CS_EQUIPMENT_LOCK", Of(("uid", equipmentUid + 9999), ("lock_state", true)))[0]).I("result") != 0, "Unknown equipment cannot be locked");
            check(catalog.Decode(Call("CS_EQUIPMENT_DATA", Of(("page", uint.MaxValue)))[0]).I("result") != 0, "Out-of-range equipment page is rejected");
            var reward = economy.Reward("test:prologue", 600000);
            check(reward.Granted && economy.Balance(1) == 40500 && economy.Balance(3) == 50 && economy.Stack(11201003) == 10 && economy.Stack(12240001) == 5, "Official system prologue drop grants exact recovered amounts");
            check(economy.LevelData().I("team_level") == 3 && economy.LevelData().I("team_exp") == 275, "800 experience crosses the actual 250 and 275 level costs");
            check(!economy.Reward("test:prologue", 600000).Granted && economy.Balance(1) == 40500, "Repeated reward source cannot grant twice");
            var pending = economy.Reward("test:missing", 92140001);
            check(!pending.Granted && pending.Notifications.Count == 0 && db.Query("SELECT state FROM qy_reward_receipt WHERE source='test:missing'")[0].Text("state") == "pending", "Missing reward is recorded pending without fabricated contents");
            db.Execute("UPDATE qy_wallet SET amount=$p0 WHERE role=$p1 AND type=1", ceiling, role);
            var expBefore = economy.LevelData().I("team_exp"); var premiumBefore = economy.Balance(3);
            check(!economy.Reward("test:atomic", 600000).Granted && economy.LevelData().I("team_exp") == expBefore && economy.Balance(3) == premiumBefore, "Later reward failure rolls back earlier experience and premium currency");
            db.Execute("UPDATE qy_wallet SET amount=40500 WHERE role=$p0 AND type=1", role);
            check(economy.Reward("test:atomic", 600000).Granted && !economy.Reward("test:atomic", 600000).Granted, "Pending reward can retry once after its blocking condition clears");
            var lastPrologue = content.Tasks[(1, 10001)].Numbers("steps")[^1];
            db.Execute("UPDATE offline_quest SET step=$p0 WHERE role=$p1 AND type=1 AND task=10001", lastPrologue, role);
            var beforeQuest = economy.Balance(1);
            app.Quests.Advance(1, 10001);
            check(economy.Balance(1) == beforeQuest + 40000 && db.Query("SELECT state FROM qy_reward_receipt WHERE source='quest:1:10001'")[0].Text("state") == "granted", "Completing the actual prologue quest grants its system reward");
            check(app.Quests.SettleRewards().Count == 0 && economy.Balance(1) == beforeQuest + 40000, "Finished-quest recovery cannot grant the same reward twice");
            economy.Grant(11401001, 6, "test:craft-material", gm);
            var recipeRequest = Of(("recipe_id", 22), ("compose_times", 2), ("consume_groups", new[] { Of(("consume_id", 22), ("items", new[] { Of(("item_id", 11401001), ("count", 6)) })) }));
            check(catalog.Decode(Call("CS_COMPOSE_EXECUTE", recipeRequest)[0]).I("result") == 0 && economy.Stack(11401001) == 0 && economy.Stack(11401002) == 2, "Crafting consumes three authored materials per result");
            check(catalog.Decode(Call("CS_COMPOSE_EXECUTE", recipeRequest)[0]).I("result") != 0 && economy.Stack(11401002) == 2, "Repeated crafting cannot spend missing materials or duplicate results");
            economy.Grant(21501018, 1, "test:gem", gm);
            Message Team(params long[] gems) => Of(("team_id", 1), ("member_data", new[] { Of(("member_slot_id", 1), ("inst_id", characterId), ("character_id", content.Male), ("gem_slots", gems.Select((id, n) => Of(("gem_slot_id", n + 1), ("gem_itemid", id))).ToArray())) }));
            var gemTeam = Team(21501018);
            check(catalog.Decode(Call("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", gemTeam)))[0]).I("result") == 0, "Owned ordinary gem can be equipped within the first world cost limit");
            var savedGem = catalog.Decode(Call("CS_CHARACTER_TEAMS", new())[0]).Rows("teams")[0].Rows("member_data")[0].Rows("gem_slots")[0];
            check(savedGem.I("gem_itemid") == 21501018 && savedGem.I("gem_state") == catalog.Enum("EnmGemStatus", "VALID"), "Server calculates and persists native gem validity");
            check(catalog.Decode(Call("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", Team(21501019))))[0]).I("result") != 0, "Unowned gem is rejected");
            economy.Grant(21501019, 1, "test:second-gem", gm);
            check(catalog.Decode(Call("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", Team(21501018, 21501019))))[0]).I("result") != 0, "Gem cost increases by 1 then 2 and cannot exceed the world budget");
            check(catalog.Decode(Call("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", Team(21501018, 21501018))))[0]).I("result") != 0, "One gem ID cannot occupy two slots in a team");
            var all = economy.GiveAll();
            check(all.Notifications.Count > 0 && economy.Equipment().Length >= 1455 && economy.Motives().Length >= 72 && economy.Bag().Any(r => r.I("item_id") == 21501018), "Give all includes real equipment, motives, and ordinary gem stacks");
            var instanceCount = economy.Equipment().Length + economy.Motives().Length;
            var repeat = economy.GiveAll();
            check(repeat.Notifications.Count == 0 && economy.Equipment().Length + economy.Motives().Length == instanceCount, "Repeated give all is idempotent and does not multiply instances");
            foreach (var notification in all.Notifications)
                check(catalog.Decode(notification) != null && notification.Body.Length <= Wire.MaxBytes, "Bulk notification round-trips through actual descriptor and transport bounds");
            var pages = catalog.Decode(Call("CS_EQUIPMENT_DATA", Of(("page", 1)))[0]);
            check(pages.I("page_max") > 1 && pages.Rows("data").Length == 128, "Large instance inventory is paginated");
            db.Execute("UPDATE qy_wallet SET amount=1000 WHERE role=$p0 AND type=13", role);
            db.Execute("INSERT INTO offline_inventory VALUES($p0,770013,1400)", role);
            db.Execute("INSERT INTO offline_inventory VALUES($p0,21100007,1200)", role);
            economy.Initialize(); economy.Initialize();
            check(economy.Balance(13) == 1400 && economy.Stack(770013) == 0 && economy.Stack(21100007) == 0, "Legacy duplicate aliases migrate once using the highest known balance");
            check(db.Query("PRAGMA foreign_key_check").Length == 0 && db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Economy operations preserve SQLite integrity");
        }
        using (var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, reopened, content, role);
            check(economy.Balance(13) == 1400 && economy.Equipment().Length >= 1455 && economy.Motives().Length >= 72, "Wallet and instance inventories survive database reopen");
            check(!economy.Reward("test:prologue", 600000).Granted, "Reward idempotency survives database reopen");
        }
    }
}
