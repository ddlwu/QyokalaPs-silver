using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class AffinityChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001;
        var now = DateTimeOffset.Parse("2026-12-15T23:59:00Z", System.Globalization.CultureInfo.InvariantCulture);
        void Scenario(string name, Action<ProfileStore, Economy, Affinity, Quests> run)
        {
            using var db = new ProfileStore(Path.Combine(temp, "affinity-" + name + ".sqlite3"), Path.Combine(data, "schema.sql"));
            var app = new GameApplication(catalog, db, content, 121, 32014); db.Execute("DELETE FROM offline_quest");
            var economy = new Economy(catalog, db, content, role); var affinity = new Affinity(catalog, db, content, role, economy, () => now);
            run(db, economy, affinity, app.Quests);
            check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok" && db.Query("PRAGMA foreign_key_check").Length == 0, "Affinity scenario integrity: " + name);
        }
        long Own(ProfileStore db, long character)
        {
            db.Execute("INSERT OR IGNORE INTO qy_character(role,character,level) VALUES($p0,$p1,1)", role, character);
            return db.Query("SELECT instance FROM qy_character WHERE role=$p0 AND character=$p1", role, character).Single().I("instance");
        }
        void Stock(Economy economy, long count = 99) => economy.Grant(21900003, count, "fixture:affinity-gift", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM"));
        Message Call(Affinity service, string name, Message request) => catalog.Decode(service.Handle(name, request)![0]);
        Message Info(Affinity service) => Call(service, "CS_REQ_AFFINITY_INFO", new());
        Message State(Affinity service, long uid) => Info(service).Rows("affinity_list").Single(a => a.I("char_uid") == uid);
        Message Give(Affinity service, long uid, long count = 1) => Call(service, "CS_REQ_AFFINITY_GIFT", Of(("char_uid", uid), ("items", new[] { Of(("item_id", 21900003), ("count", count)) })));
        Scenario("identities", (db, economy, affinity, quests) =>
        {
            var audit = Qyokala.Server.ContentCommands.Audit(content).Rows("server_action_types").Single(r => r.I("type") == 23);
            check(audit.I("actions") == 219 && audit.I("referenced_actions") == 2, "Quest audit distinguishes the two referenced type-23 actions from 217 unused definitions");
            check(content.Affinity.Characters.Count == 19 && content.Affinity.Gifts.Count == 27 && content.Affinity.Levels.Count == 190 && content.Affinity.CharacterDailyLimit == 3 && content.Affinity.TotalDailyLimit == 12, "Native affinity roster, gifts, level rows and daily limits match recovered metadata");
            check(Info(affinity).Rows("affinity_list").Length == 0, "Initial protagonist ownership does not manufacture acquaintances");
            var uid = Own(db, 1004); var state = State(affinity, uid);
            check(state.I("level") == 1 && state.I("remaining_day_gift_cnt") == 3 && state.I("total_gift_count") == 0, "An actual owned acquaintance starts at the authored first level with native quota fields");
            var before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_affinity"));
            check(Give(affinity, long.MaxValue).I("result") == catalog.Code("ENM_TEXT_AFFINITY_INVALID_CHARUID") && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_affinity")), "Unknown character instances cannot create affinity or consume gift items");
            foreach (var id in content.Affinity.Characters) Own(db, id);
            var all = Info(affinity).Rows("affinity_list");
            check(all.Length == 19 && all.Select(a => a.I("char_uid")).Distinct().Count() == 19, "Native info exposes all and only the nineteen authored owned acquaintance instances");
        });
        Scenario("gift-cost-and-level", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); Stock(economy, 3);
            var first = Give(affinity, uid);
            check(first.I("result") == 0 && first.Child("affinity_info").I("exp") == 200 && economy.Stack(21900003) == 2, "Preferred gift uses authored basic 100 plus preferred 100 and consumes one actual item");
            var second = Give(affinity, uid);
            check(second.I("result") == 0 && second.Child("affinity_info").I("level") == 2 && second.Child("affinity_info").I("exp") == 100, "Gifting traverses the authored 300-point first level and keeps the remainder");
            check(Give(affinity, uid).I("result") == 0 && State(affinity, uid).I("remaining_day_gift_cnt") == 0 && Info(affinity).I("total_remaining_day_gift_cnt") == 9, "Every gifted item decrements both ordinary quota counters");
            var before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_affinity"));
            check(Give(affinity, uid).I("result") != 0 && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_affinity")), "Exhausted character quota rejects another gift without changing progress");
        });
        Scenario("atomic-cost", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); Stock(economy, 1); State(affinity, uid);
            var before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_affinity"));
            check(Give(affinity, uid, 2).I("result") != 0 && economy.Stack(21900003) == 1 && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_affinity")) && Info(affinity).I("total_remaining_day_gift_cnt") == 12, "Insufficient item quantity rolls back level, gift count and both quotas");
            var duplicate = Of(("char_uid", uid), ("items", new[] { Of(("item_id", 21900003), ("count", 1)), Of(("item_id", 21900003), ("count", 1)) }));
            check(Call(affinity, "CS_REQ_AFFINITY_GIFT", duplicate).I("result") != 0 && economy.Stack(21900003) == 1, "Duplicate native gift entries cannot bypass quantity or daily checks");
            var invite = Of(("char_uid", uid), ("is_invite", true), ("items", new[] { Of(("item_id", 21900003), ("count", 1)) }));
            check(Call(affinity, "CS_REQ_AFFINITY_GIFT", invite).I("result") != 0 && economy.Stack(21900003) == 1, "Unimplemented invite-session validation does not charge a gift");
        });
        Scenario("daily", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); Stock(economy);
            check(Give(affinity, uid, 3).I("result") == 0, "A native batch consumes the count of items rather than one request slot");
            now = now.AddMinutes(2);
            check(State(affinity, uid).I("remaining_day_gift_cnt") == 3 && Info(affinity).I("total_remaining_day_gift_cnt") == 12, "Labelled UTC midnight policy resets ordinary character and shared quotas");
            Give(affinity, uid); now = now.AddDays(-1);
            check(State(affinity, uid).I("remaining_day_gift_cnt") == 2 && Info(affinity).I("total_remaining_day_gift_cnt") == 11, "Wall-clock rollback cannot replenish a newer saved quota period");
            now = now.AddDays(1);
        });
        Scenario("shared-limit", (db, economy, affinity, quests) =>
        {
            Stock(economy);
            var ids = content.Affinity.Characters.Take(5).Select(id => Own(db, id)).ToArray();
            foreach (var uid in ids.Take(4)) check(Give(affinity, uid, 3).I("result") == 0, "Shared affinity budget accepts a distinct character's valid batch");
            var stock = economy.Stack(21900003);
            check(Give(affinity, ids[4]).I("result") == catalog.Code("ENM_TEXT_AFFINITY_NOT_ENOUGH_TOTAL_GIFT_CNT") && economy.Stack(21900003) == stock, "The fifth character cannot exceed the shared twelve-item daily budget");
        });
        Scenario("reward-and-reads", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); var coins = economy.OwnedQuantity(1);
            var reward = Call(affinity, "CS_REQ_AFFINITY_REWARD", Of(("char_uid", uid)));
            check(reward.I("result") == 0 && economy.OwnedQuantity(1) == coins + 5000 && economy.Stack(11201003) == 3 && economy.Stack(21900019) == 1, "Native level-one reward grants every authored component through the real economy");
            check(Call(affinity, "CS_REQ_AFFINITY_REWARD", Of(("char_uid", uid))).I("result") == catalog.Code("ENM_TEXT_AFFINITY_ALREADY_CLAIMED") && economy.OwnedQuantity(1) == coins + 5000, "Repeated level claim cannot duplicate currency or materials");
            Message ReadStage(long stage) => Call(affinity, "CS_REQ_AFFINITY_READ_STAGE", Of(("char_uid", uid), ("read_stage", stage)));
            check(ReadStage(2).I("result") != 0 && ReadStage(1).I("read_stage") == 1 && ReadStage(0).I("read_stage") == 1, "Read-stage progression accepts unlocked stages and cannot move backward");
            var mixed = Of(("char_uid", uid), ("intel_ids", new long[] { 1004001, uint.MaxValue }));
            check(Call(affinity, "CS_REQ_AFFINITY_READ_INTEL", mixed).I("result") != 0 && State(affinity, uid).Child("red_point_info").Numbers("read_intel_ids").Length == 0, "An invalid later intel identity rolls back an earlier valid read");
            var intel = Of(("char_uid", uid), ("intel_ids", new long[] { 1004001 }));
            check(Call(affinity, "CS_REQ_AFFINITY_READ_INTEL", intel).Numbers("read_intel_ids").SequenceEqual(new long[] { 1004001 }) && Call(affinity, "CS_REQ_AFFINITY_READ_INTEL", intel).Numbers("read_intel_ids").Length == 1, "Authored unlocked intel read persists and remains deduplicated");
            var voice = Of(("char_uid", uid), ("voice_ids", new long[] { 1004001 }));
            check(Call(affinity, "CS_REQ_AFFINITY_READ_VOICE", voice).Numbers("read_voice_ids").SequenceEqual(new long[] { 1004001 }), "Native voice reads use the actual unlocked voice identities");
        });
        Scenario("unrecovered-return", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); Stock(economy);
            for (var day = 0; day < 3; day++) { check(Give(affinity, uid, 3).I("result") == 0, "Gift progress below the unresolved return threshold commits"); now = now.AddDays(1); }
            var before = State(affinity, uid); var stock = economy.Stack(21900003);
            var rejected = Give(affinity, uid);
            check(rejected.I("result") != 0 && economy.Stack(21900003) == stock && State(affinity, uid).I("total_gift_count") == before.I("total_gift_count"), "Unknown return-drop threshold behavior blocks before consuming another gift or changing progress");
        });
        Scenario("quest-quota", (db, economy, affinity, quests) =>
        {
            quests.Begin(1, 41012); db.Execute("UPDATE offline_quest SET step=41012003,activated=1 WHERE type=1 AND task=41012");
            quests.Pump(212001001001);
            check(db.Query("SELECT * FROM qy_affinity_task_gift").Length == 0, "Wrong-world tutorial activation cannot grant a free quest gift");
            var notifications = quests.Pump(city);
            check(notifications.Any(e => catalog.Commands[e.Command].Name == "SC_AFFINITY_INFO_UPDATE_NTF") && db.Query("SELECT remaining FROM qy_affinity_task_gift").Single().I("remaining") == 1, "Type-53 prepares the exact character-specific quota before the attached client guide finishes");
            check(db.Query("SELECT * FROM offline_quest_action WHERE action IN (4101200300,4101200301) AND progress=1").Length == 0 && quests.Data(1, 41012)!.Value.Data.Child("current_step").I("step_id") == 41012003, "Preparing quota does not falsely finish the guide or gift condition");
            quests.Pump(city);
            check(db.Query("SELECT remaining FROM qy_affinity_task_gift").Single().I("remaining") == 1 && db.Query("SELECT * FROM qy_quest_effect WHERE action=4101200300").Length == 1, "Repeated tutorial activation grants its quota exactly once, including before character ownership");
            var uid = Own(db, 1004); Stock(economy, 1);
            var gifted = Give(quests.Affinity, uid);
            check(gifted.I("result") == 0 && gifted.I("task_gift_cnt") == 0 && gifted.Child("affinity_info").I("remaining_day_gift_cnt") == 3 && gifted.I("total_remaining_day_gift_cnt") == 12, "Quest gift uses its dedicated allowance and preserves ordinary daily quotas");
            quests.Pump(city);
            check(db.Query("SELECT * FROM offline_quest_action WHERE action=4101200301 AND progress=1").Length == 1 && quests.Data(1, 41012)!.Value.Data.Child("current_step").I("step_id") == 41012003, "Type-42 recognizes the actual quest gift while still waiting for the attached guide");
            quests.Handle("CS_TASK_ACTION_UPDATE", Of(("task_type", 1), ("action_id", 4101200300L), ("progress", 1)));
            check(quests.Data(1, 41012)!.Value.Data.Child("current_step").I("step_id") == 41012004 && db.Query("SELECT remaining,given FROM qy_affinity_task_gift").Single().I("given") == 1, "Gift and real guide acknowledgement advance only to the authored next story step");
        });
        Scenario("reopen", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); Stock(economy, 2); Give(affinity, uid);
            Call(affinity, "CS_REQ_AFFINITY_READ_INTEL", Of(("char_uid", uid), ("intel_ids", new long[] { 1004001 })));
            var path = db.Query("PRAGMA database_list").Single(r => r.Text("name") == "main").Text("file");
            var before = JsonSerializer.Serialize(State(affinity, uid));
            using var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql"));
            var restored = new Affinity(catalog, reopened, content, role, new Economy(catalog, reopened, content, role), () => now);
            check(JsonSerializer.Serialize(State(restored, uid)) == before && Info(restored).I("total_remaining_day_gift_cnt") == 11, "Affinity progress, read state and both daily quota counters survive reopening");
            check(Give(restored, uid).I("result") == 0 && State(restored, uid).I("total_gift_count") == 2, "Reopened affinity state continues native gifting without duplicating or resetting progress");
        });
        Scenario("reward-rollback", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); State(affinity, uid); var coins = economy.OwnedQuantity(1);
            var limit = content.Items[21900019].I("HoldLimit");
            db.Execute("INSERT INTO offline_inventory VALUES($p0,$p1,$p2) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, 21900019, limit);
            check(Call(affinity, "CS_REQ_AFFINITY_REWARD", Of(("char_uid", uid))).I("result") != 0 && economy.OwnedQuantity(1) == coins && economy.Stack(11201003) == 0 && State(affinity, uid).I("claimed_reward_level") == 0, "A full later reward stack rolls back earlier materials, currency and the claim marker");
        });
        Scenario("recipient-validation", (db, economy, affinity, quests) =>
        {
            var uid = Own(db, 1004); Stock(economy); State(affinity, uid);
            db.Execute("INSERT INTO qy_player VALUES($p0,$p1,$p2,$p3)", role + 1, "fixture"u8.ToArray(), Array.Empty<byte>(), city);
            db.Execute("INSERT INTO qy_character(role,character,level) VALUES($p0,1004,1)", role + 1);
            var other = db.Query("SELECT instance FROM qy_character WHERE role=$p0", role + 1).Single().I("instance");
            check(Give(affinity, other).I("result") == catalog.Code("ENM_TEXT_AFFINITY_INVALID_CHARUID") && State(affinity, uid).I("total_gift_count") == 0, "Another role's real character instance cannot receive gifts from this profile");
            var limited = content.Affinity.Gifts.Values.FirstOrDefault(g => g.Numbers("LimitCharacters").Length > 0);
            if (limited != null)
            {
                var wrong = Own(db, content.Affinity.Characters.First(id => !limited.Numbers("LimitCharacters").Contains(id)));
                var request = Of(("char_uid", wrong), ("items", new[] { Of(("item_id", limited.I("ID")), ("count", 1)) }));
                check(Call(affinity, "CS_REQ_AFFINITY_GIFT", request).I("result") == catalog.Code("ENM_TEXT_AFFINITY_GIFT_CHARACTER_LIMITED"), "Authored restricted gifts reject an unrelated owned recipient");
            }
        });
        Scenario("quota-integrity", (db, economy, affinity, quests) =>
        {
            var rejected = false;
            try { affinity.GrantQuestQuota(1, 41012, 4101200300, 1004, 2); } catch (ArgumentException) { rejected = true; }
            check(rejected && db.Query("SELECT * FROM qy_affinity_task_gift").Length == 0, "A caller cannot replace the authored one-item quest quota with an invented count");
            affinity.GrantQuestQuota(1, 41012, 4101200300, 1004, 1);
            db.Execute("UPDATE qy_affinity_task_gift SET remaining=2 WHERE role=$p0", role); rejected = false;
            try { Info(affinity); } catch (ProtocolException) { rejected = true; }
            check(rejected, "Corrupt saved quest quota cannot manufacture extra free gifts or satisfy a quest predicate");
        });
    }
}
