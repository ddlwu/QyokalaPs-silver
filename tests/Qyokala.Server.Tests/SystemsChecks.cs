using System.Text;
using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class SystemsChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "systems.sqlite3"); var schema = Path.Combine(data, "schema.sql");
        const long role = GameApplication.Role; long equippedMotive = 0, selectedSkin = 0;
        using (var db = new ProfileStore(path, schema))
        {
            var app = new GameApplication(catalog, db, content, 71, 30014); var economy = new Economy(catalog, db, content, role);
            List<Envelope> Call(string name, Message request)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!;
            }
            Message First(string name, Message request) => catalog.Decode(Call(name, request)[0]);
            void Chat(string value)
            {
                var reply = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", value)));
                check(catalog.Decode(reply[0]).I("result") == 0, "Admin chat completes: " + value);
            }
            First("CS_ACCOUNT_LOGIN", new()); var login = First("CS_ROLE_LOGIN", Of(("role_id", role))); var map = login.I("map_id");
            Call("CS_ENTER_MAP", Of(("role_id", role), ("map_id", map))); var finish = Call("CS_FIN_ENTER_MAP", Of(("role_id", role), ("map_id", map)));
            check(catalog.Decode(finish[0]).I("result") == 0, "Systems fixture enters the authored map");
            var story = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task"));
            economy.GiveAll();
            var male = economy.Characters().Single(c => c.I("character_id") == content.Male).I("inst_id");
            var partner = economy.Characters().First(c => c.I("character_id") != content.Male);
            Message Team(long id) => Of(("team_id", id), ("name", Encoding.UTF8.GetBytes("ignored request name")), ("member_data", new[] { Of(("member_slot_id", 1), ("inst_id", male), ("character_id", content.Male)), Of(("member_slot_id", 2), ("inst_id", partner.I("inst_id")), ("character_id", partner.I("character_id"))) }));
            var update = First("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", Team(1))));
            check(update.I("result") == 0 && update.Rows("attrib_data").Length == 2 && Encoding.UTF8.GetString(update.Child("team_data").Bytes("name")) == "Qyokala", "Editing the active team preserves its name and supplies both character attribute rows");
            check(First("CS_CHARACTER_SWITCH_MEMBER", Of(("member_slot", 2))).I("result") == 0 && First("CS_CHARACTER_TEAMS", new()).Child("cur_team").I("using_member_slot") == 2, "Normal playable-member switching persists the selected slot");
            check(First("CS_CHARACTER_SWITCH_MEMBER", Of(("member_slot", 4))).I("result") != 0, "An empty character slot cannot be selected");
            First("CS_CHARACTER_UPDATE_TEAM", Of(("team_data", Team(2))));
            var teams = First("CS_CHARACTER_TEAMS", new());
            check(teams.Rows("teams").Length == 2 && teams.Child("cur_team").Child("team_data").I("team_id") == 1 && teams.Child("cur_team").I("using_member_slot") == 2, "Editing a second saved team does not switch the active team/member");
            check(First("CS_CHARACTER_SWITCH_TEAM", Of(("team_id", 2))).Rows("attrib_data").Length == 2, "Switching to a stored team supplies native attributes");
            check(First("CS_CHARACTER_SWITCH_TEAM", Of(("team_id", 31))).I("result") != 0, "Missing saved teams cannot be selected");
            var rename = First("CS_CHARACTER_UPDATE_TEAM_NAME", Of(("team_id", 2), ("name", Encoding.UTF8.GetBytes("Second team"))));
            check(rename.I("result") == 0 && Encoding.UTF8.GetString(rename.Child("team_data").Bytes("name")) == "Second team", "The dedicated native team-name operation persists UTF-8");
            check(First("CS_CHARACTER_UPDATE_TEAM_NAME", Of(("team_id", 2), ("name", new byte[] { 255 }))).I("result") != 0, "Invalid UTF-8 team names are rejected");
            check(First("CS_SWITCH_MAIN_CHARACTER", Of(("team_data", Team(2)), ("using_member_slot", 1))).I("result") == 0 && First("CS_SWITCH_MAIN_CHARACTER", Of(("team_data", Team(2)), ("using_member_slot", 2))).I("result") != 0, "Main-character switching requires the actual saved male protagonist");

            var point = content.Systems.Savepoints.Values.First(p => p.I("MapID") == map); var id = point.I("ID"); var location = SystemsContent.Vector(point);
            check(First("CS_SAVEPOINT_SYNC", Of(("savepoint_id", long.MaxValue))).I("result") != 0, "Unknown savepoint IDs cannot be selected");
            var another = content.Systems.Savepoints.Values.First(p => content.Maps.GetValueOrDefault(p.I("MapID"))?.I("WorldID") != content.Maps[map].I("WorldID"));
            check(First("CS_SAVEPOINT_UNLOCK", Of(("savepoint_id", another.I("ID")))).I("result") != 0, "Savepoint unlock rejects another world's point");
            check(First("CS_SAVEPOINT_UNLOCK", Of(("savepoint_id", id))).I("result") != 0, "Non-default savepoint cannot unlock without an authenticated location");
            var range = content.Systems.SavepointTemplates[point.I("TemplateID")].I("ActivateRange");
            var far = Of(("x", (long)Math.Round(location[0]) + range + 1), ("y", (long)Math.Round(location[1])), ("z", (long)Math.Round(location[2])));
            app.UdpLocation(new(new() { [1] = 1, [2] = (ulong)catalog.Ids["CS_LOCATION_SYNC"] }, catalog.Encode(catalog.Type(catalog.Ids["CS_LOCATION_SYNC"]), Of(("map_id", map), ("location", far)))));
            check(First("CS_SAVEPOINT_UNLOCK", Of(("savepoint_id", id))).I("result") != 0, "A location outside the exact authored activation radius cannot unlock a savepoint");
            var position = Of(("x", (long)Math.Round(location[0])), ("y", (long)Math.Round(location[1])), ("z", (long)Math.Round(location[2])));
            var packet = catalog.Encode(catalog.Type(catalog.Ids["CS_LOCATION_SYNC"]), Of(("map_id", map), ("location", position)));
            app.UdpLocation(new(new() { [1] = 1, [2] = (ulong)catalog.Ids["CS_LOCATION_SYNC"] }, packet));
            check(First("CS_SAVEPOINT_UNLOCK", Of(("savepoint_id", id))).I("result") == 0 && First("CS_SAVEPOINT_SYNC", Of(("savepoint_id", id))).I("result") == 0, "A savepoint can be unlocked nearby and synchronized through the native messages");
            var selected = First("CS_CHARACTER_TEAMS", new());
            check(db.Query("SELECT id FROM qy_savepoint_current WHERE role=$p0", role).Single().I("id") == id && First("CS_SAVEPOINT_UNLOCK", Of(("savepoint_id", id))).I("result") == 0, "Savepoint selection is durable and repeated unlocks are idempotent");

            var gates = First("CS_UNLOCK_DATA_GET", new());
            check(gates.Rows("unlock_feature_list").Any(f => f.I("feature_id") == 1001) && gates.Rows("unlock_feature_list").All(f => f.I("feature_id") != 1002), "Level-one feature opens while an unaccepted story-step feature stays locked");
            check(First("CS_UNLOCK_FEATURE_PLAY_ANIMATION_REQ", Of(("feature_id", 1001))).I("result") == 0 && First("CS_UNLOCK_DATA_GET", new()).Rows("unlock_feature_list").Single(f => f.I("feature_id") == 1001).Flag("is_read"), "Feature animation acknowledgement persists the read state");
            var node = content.Systems.Tables.Rows("p_talentskillcontenttable").First(r => r.I("CharacterID") == content.Male && r.I("Level") == 1);
            check(First("CS_TALENT_LEVEL_UP", Of(("inst_id", male), ("node_id", node.I("NodeID")))).I("result") != 0, "Talent upgrade cannot bypass the character breakthrough requirement");
            Chat("/reputation max"); Chat("/character max");
            check(economy.LevelData().I("team_level") == 80 && economy.LevelData().I("world_level_max") == 7 && economy.Characters().All(c => c.I("level") == 80), "Admin maximum progression uses the authored level-80/world-7 profiles");
            check(First("CS_TALENT_LEVEL_UP", Of(("inst_id", male), ("node_id", node.I("NodeID")))).I("result") == 0 && First("CS_TALENT_QUERY", new()).Rows("infos").Single(i => i.I("inst_id") == male).Rows("nodes").Any(n => n.I("node_id") == node.I("NodeID") && n.I("level") == 1), "Eligible talent upgrade spends authored costs and appears in the native query");
            var awaken = content.Characters[content.Male].I("Awaken_Item_Id"); var before = economy.Stack(awaken);
            check(First("CS_CONSTELLATION_ACTIVE_REQ", Of(("unique_id", male), ("point", 2))).I("result") != 0, "Constellation activation enforces ordered points");
            check(First("CS_CONSTELLATION_ACTIVE_REQ", Of(("unique_id", male), ("point", 1))).I("result") == 0 && economy.Stack(awaken) == before - 1, "Constellation activation consumes exactly the authored awakening item");
            check(First("CS_CONSTELLATION_ACTIVE_REQ", Of(("unique_id", male), ("point", 1))).I("result") == 0 && economy.Stack(awaken) == before - 1, "Repeated constellation activation cannot consume its cost twice");
            Chat("/talent max"); Chat("/constellation max");
            check(economy.Characters().All(c => economy.Attributes(c.I("inst_id")) != null) && First("CS_CONSTELLATION_QUERY_REQ", new()).Rows("constellation_elems").All(c => c.Numbers("points").Length == 6 && c.Numbers("points").All(p => p == 1)), "Max talents/constellations preserve valid combined attributes and six native point flags per character");
            check(First("CS_CHANGE_WORLD_LEVEL", Of(("world_level", 1))).I("result") == 0 && economy.LevelData().I("world_level_cur") == 1 && economy.LevelData().I("world_level_max") == 7 && First("CS_CHANGE_WORLD_LEVEL", Of(("world_level", 8))).I("result") != 0, "World-level changes preserve the unlocked maximum and reject unknown levels");
            check(JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")) == story, "Maximum commands and normal progression operations do not fabricate quest completion");

            var milestone = First("CS_TASK_ACTIVITY_DATA_REQ", Of(("activity_id", 1002)));
            check(milestone.I("result") == 0 && milestone.Rows("activity_data").Any(t => t.I("activity_task_id") == 10101 && t.Flag("is_finished")), "Reputation level milestone follows the authored player-level condition");
            var claim = First("CS_TASK_ACTIVITY_REWARD_REQ", Of(("activity_task_id", 10101))); var balance = economy.Balance(3);
            check(claim.I("result") == 0 && claim.Rows("reward_items").Any(r => r.I("item_id") == 770002 && r.I("count") == 200), "Activity milestone claims grant the exact authored BindDiamond reward");
            check(First("CS_TASK_ACTIVITY_REWARD_REQ", Of(("activity_task_id", 10101))).I("result") == 0 && economy.Balance(3) == balance, "Activity claim retries do not grant twice");
            var shop = First("CS_SHOP_GOODS", Of(("shop_id", 1)));
            check(shop.I("result") == 0 && shop.Rows("goods").Any(g => g.I("id") == 10100001 && g.Flag("precond_met")), "Static shop exposes its authored item and cost");
            var item = content.Systems.Goods[10100001]; var stock = economy.Stack(item.I("ItemID")); var coins = economy.Balance(1);
            check(First("CS_SHOP_BUY", Of(("shop_id", 1), ("goods", new[] { Of(("id", 10100001), ("num", 2)) }))).I("result") == 0 && economy.Stack(item.I("ItemID")) == stock + 2 && economy.Balance(1) == coins - 2400, "Static shop purchase applies actual quantities and costs atomically");
            var second = content.Systems.Goods[10100002];
            db.Execute("UPDATE qy_wallet SET amount=$p0 WHERE role=$p1 AND type=1", item.I("CostNum") + second.I("CostNum") - 1, role);
            stock = economy.Stack(item.I("ItemID")); coins = economy.Balance(1);
            check(First("CS_SHOP_BUY", Of(("shop_id", 1), ("goods", new[] { Of(("id", 10100001), ("num", 1)), Of(("id", 10100002), ("num", 1)) }))).I("result") != 0 && economy.Stack(item.I("ItemID")) == stock && economy.Balance(1) == coins, "A later insufficient cart cost rolls back earlier purchased items and currency");
            var boxes = economy.Stack(60200003); var material = economy.Stack(12350001); var otherMaterial = economy.Stack(12350002);
            check(First("CS_ITEM_USE_COUNT", Of(("item_id", 60200003), ("item_num", 2), ("params", new long[] { 12350001, 12350002 }))).I("result") == 0 && economy.Stack(60200003) == boxes - 2 && economy.Stack(12350001) == material + 20 && economy.Stack(12350002) == otherMaterial + 20, "Selection boxes grant both authored choices for each consumed box");
            boxes = economy.Stack(60200003);
            check(First("CS_ITEM_USE_COUNT", Of(("item_id", 60200003), ("item_num", 1), ("params", new long[] { 12350001, 12350001 }))).I("result") != 0 && economy.Stack(60200003) == boxes, "Duplicate selection cannot replace two distinct reward choices");
            check(First("CS_ITEM_USE_COUNT", Of(("item_id", 60200003), ("item_num", 1), ("params", new long[] { 12350001, 1 }))).I("result") != 0 && economy.Stack(60200003) == boxes, "A reward outside the authored selection box is rejected without consuming the box");

            var eligible = content.Systems.MotiveSkins.Values.First(s => content.Economy.Motives.TryGetValue(s.I("MotiveID"), out var m) && m.I("BreakSkinID") != s.I("ID"));
            equippedMotive = economy.Motives().First(m => m.I("motive_id") == eligible.I("MotiveID")).I("motive_uniq_id"); selectedSkin = eligible.I("ID");
            check(First("CS_MOTIVE_CHANGE_SKIN_REQ", Of(("motive_uniq_id", equippedMotive), ("skin_id", selectedSkin))).I("result") == 0 && economy.Motives().Single(m => m.I("motive_uniq_id") == equippedMotive).I("skin_id") == selectedSkin, "An unlocked weapon skin can be selected on its actual weapon");
            var foreign = content.Systems.MotiveSkins.Values.First(s => s.I("MotiveID") != eligible.I("MotiveID"));
            check(First("CS_MOTIVE_CHANGE_SKIN_REQ", Of(("motive_uniq_id", equippedMotive), ("skin_id", foreign.I("ID")))).I("result") != 0, "Another weapon's skin cannot be applied");
            var pools = First("CS_Get_Pool_Info_Req", new()); var beforeGacha = economy.Balance(1);
            check(pools.Rows("pool_info").Length == 7 && pools.Rows("pool_info").All(p => p.I("ret") != 0) && First("CS_Do_Gacha_Req", Of(("pool_id", 1001))).I("result") != 0 && economy.Balance(1) == beforeGacha, "Shipped gacha stays closed without verified rates and never consumes currency");
            check(First("CS_PATROL_MONSTER_POS_REQ", new()).I("result") == 0, "Empty patrol block requests return the specified empty result");
            var block = content.Systems.Tables.Rows("p_patrolmonsterclustertable").First(r => r.I("BlockID") > 0).I("BlockID");
            check(First("CS_PATROL_MONSTER_POS_REQ", Of(("block_list", new[] { block }))).I("result") != 0, "Missing patrol coordinates are reported instead of fabricated spawn locations");
            check(db.Query("PRAGMA foreign_key_check").Length == 0 && db.Query("PRAGMA quick_check").Single().Text("quick_check") == "ok", "New gameplay systems preserve SQLite integrity");
        }
        using (var db = new ProfileStore(path, schema))
        {
            var app = new GameApplication(catalog, db, content, 72, 30014); var economy = new Economy(catalog, db, content, role);
            check(db.Query("SELECT id FROM qy_saved_team WHERE role=$p0", role).Length == 2 && db.Query("SELECT id FROM qy_savepoint_current WHERE role=$p0", role).Length == 1, "Saved teams and current savepoint survive database reopen");
            check(economy.Motives().Single(m => m.I("motive_uniq_id") == equippedMotive).I("skin_id") == selectedSkin && db.Query("SELECT * FROM qy_constellation").Length == 126 && db.Query("SELECT * FROM qy_talent").Length > 0, "Weapon skins, talents, and constellation ownership survive database reopen");
            check(economy.LevelData().I("team_level") == 80 && economy.LevelData().I("world_level_cur") == 1 && db.Query("SELECT * FROM qy_activity_claim").Length == 1, "Progression maximum, current world selection, and claimed reputation milestone survive reopen");
            List<Envelope> Call(string name, Message message)
            {
                var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), message)))!;
            }
            Call("CS_ACCOUNT_LOGIN", new()); var login = catalog.Decode(Call("CS_ROLE_LOGIN", Of(("role_id", role)))[0]);
            var savedPoint = db.Query("SELECT id FROM qy_savepoint_current WHERE role=$p0", role).Single().I("id"); var map = login.I("map_id");
            Call("CS_ENTER_MAP", Of(("role_id", role), ("map_id", map)));
            var finish = catalog.Decode(Call("CS_FIN_ENTER_MAP", Of(("role_id", role), ("map_id", map)))[0]);
            check(login.I("current_savepoint") == savedPoint && finish.I("current_savepoint") == savedPoint && finish.Numbers("unlocked_savepoints").Contains(savedPoint), "Login and map snapshots retain the chosen savepoint instead of normalizing it to zero");
        }
    }
}
