using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class CollectibleChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        using var db = new ProfileStore(Path.Combine(temp, "collectibles.sqlite3"), Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 92, 32014); var economy = new Economy(catalog, db, content, GameApplication.Role);
        Message Call(string name, Message request)
        {
            var id = catalog.Ids[name]; var envelope = new Envelope(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request));
            return catalog.Decode(app.Process(envelope)![0]);
        }
        Call("CS_ACCOUNT_LOGIN", new()); var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        check(economy.Unlocks("head_frame").Contains(22220001) && economy.Unlocks("decoration").Contains(22240001), "Profile defaults follow the actual DefaultUnlock rows");
        check(Call("CS_PROFILE_CHANGE_HEAD_ICON_REQ", Of(("head_icon_id", 22210001))).I("result") != 0, "Unowned profile portrait cannot be selected");
        var portrait = economy.Grant(22210001, 1, "fixture:portrait", gm);
        check(portrait.Any(r => r.Command == catalog.Ids["SC_PROFILE_HEAD_ICON_UNLOCK_NTF"]) && economy.Stack(22210001) == 0, "Portrait unlock uses its native notification without a duplicate bag stack");
        check(Call("CS_PROFILE_CHANGE_HEAD_ICON_REQ", Of(("head_icon_id", 22210001))).I("result") == 0 && Call("CS_PROFILE_FULL_DATA_REQ", new()).Child("profile_data").I("head_icon_id") == 22210001, "Selected portrait persists in full profile data");
        check(economy.Grant(22210001, 1, "fixture:repeat-portrait", gm).Count == 0, "Repeated cosmetic grant is idempotent");
        economy.Grant(21700132, 1, "fixture:book", gm);
        var book = content.Collectibles.Books.Values.First(b => b.I("ItemID") == 21700132);
        check(Call("CS_URBAN_MEMORY_READ_BOOK_REQUEST", Of(("book_item_id", book.I("ID")))).I("result") == 0 && economy.Stack(21700132) == 1, "BookUIID resolves to the owned book and reading preserves it");
        check(Call("CS_URBAN_MEMORY_READ_BOOK_REQUEST", Of(("book_item_id", 21700132))).I("result") == 0 && db.Query("SELECT COUNT(*) AS n FROM qy_book_read")[0].I("n") == 1, "ItemID book reads share one persistent read record");
        check(Call("CS_URBAN_MEMORY_READ_BOOK_REQUEST", Of(("book_item_id", 21700001))).I("result") != 0, "Unowned books cannot be marked read");
        check(economy.Reward("fixture:book-quest", 414113).Granted, "Recovered automatic book reward no longer blocks the entire quest reward");
        var male = economy.Characters().Single(c => c.I("character_id") == content.Male).I("inst_id");
        economy.Grant(22315012, 1, "fixture:skin", gm);
        check(economy.Unlocks("character_skin").Contains(101501002) && economy.Unlocks("head_icon").Contains(22210049), "Skin unlock grants its configured additional portrait atomically");
        check(Call("CS_CHARACTER_CHANGE_SKIN_REQ", Of(("inst_id", male), ("skin_id", 101501002))).I("result") != 0, "Another character's skin cannot replace the protagonist");
        var item = content.Items.Values.Single(i => i.I("UseType") == content.Economy.UseEffects.I("AddCharacter") && i.Numbers("Param").SequenceEqual([1501L])).I("ID");
        economy.Grant(item, 1, "fixture:skin-owner", gm); var owner = economy.Characters().Single(c => c.I("character_id") == 1501).I("inst_id");
        check(Call("CS_CHARACTER_CHANGE_SKIN_REQ", Of(("inst_id", owner), ("skin_id", 101501002))).I("result") == 0 && economy.Characters().Single(c => c.I("inst_id") == owner).I("skin_id") == 101501002, "Unlocked skin selection persists on its actual owner");
        check(Call("CS_CHARACTER_CHANGE_SKIN_REQ", Of(("inst_id", owner), ("skin_id", 0))).I("result") == 0, "Default skin is restored with the native zero identifier");
        var furniture = economy.Grant(33700001, 2, "fixture:furniture", gm);
        check(furniture.Any(n => n.Command == catalog.Ids["SC_FURNITURE_INVENTORY_NTF"]) && economy.Stack(33700001) == 0 && economy.FurnitureCount(9) == 2, "Furniture vouchers convert to the actual furniture inventory identifier");
        check(Call("CS_FURNITURE_GET_INVENTORY_REQ", new()).Rows("inventory").Single().I("count") == 2, "Native furniture inventory query preserves the owned count");
        check(Call("CS_FURNITURE_SAVE_HOUSE_PLACEMENT_REQ", Of(("house_id", 1))).I("result") != 0 && economy.FurnitureCount(9) == 2, "Unimplemented house placement returns an explicit error and preserves furniture ownership");
        var rejected = false; try { economy.Grant(33700001, 98, "fixture:furniture-overflow", gm); } catch (ArgumentException) { rejected = true; }
        check(rejected && economy.FurnitureCount(9) == 2, "Furniture holding overflow rolls back without clamping or duplication");
        var creatures = economy.Grant(29900001, 2, "fixture:silver-creature", gm);
        check(creatures.Any(n => n.Command == catalog.Ids["SC_SILVER_CREATURE_ADD_NTF"]) && economy.SilverCreatures().Length == 2 && economy.Stack(29900001) == 0, "Supported creature vouchers create unique native instances rather than bag placeholders");
        var creatureRows = Call("CS_SILVER_CREATURE_REQ", new()).Rows("silver_creature_info_list");
        check(creatureRows.Select(r => r.I("uniq_id")).Distinct().Count() == 2 && creatureRows.All(r => r.I("level") == content.Collectibles.SilverCreatures[81001].I("Level")), "Creature query publishes unique IDs and the exact configured base level");
        var active = creatureRows[0].I("uniq_id");
        check(Call("CS_REQ_SILVER_CREATURE_IN_BATTLE", Of(("uniq_id", active))).I("result") == 0 && Call("CS_SILVER_CREATURE_REQ", new()).I("in_battle_uniq_id") == active, "Native summon selection persists for an owned creature");
        check(Call("CS_REQ_SILVER_CREATURE_IN_BATTLE", Of(("uniq_id", active + 100000))).I("result") != 0 && Call("CS_SILVER_CREATURE_REQ", new()).I("in_battle_uniq_id") == active, "Unowned creature selection cannot replace the active creature");
        check(Call("CS_REQ_SILVER_CREATURE_LEAVE_BATTLE", new()).I("uniq_id") == active && Call("CS_SILVER_CREATURE_REQ", new()).I("in_battle_uniq_id") == 0, "Creature unsummon clears the stored selection");
        check(db.Query("PRAGMA foreign_key_check").Length == 0 && db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Collectible and skin operations preserve database integrity");
    }
}
