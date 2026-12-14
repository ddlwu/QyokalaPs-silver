using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class QuestServerActionChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001, storyCity = 211001001001;
        void Scenario(string name, Action<ProfileStore, Economy, Quests> run)
        {
            using var db = new ProfileStore(Path.Combine(temp, "quest-action-" + name + ".sqlite3"), Path.Combine(data, "schema.sql"));
            _ = new GameApplication(catalog, db, content, 77, 32014); db.Execute("DELETE FROM offline_quest");
            var economy = new Economy(catalog, db, content, role); var quests = new Quests(catalog, db, content, role, economy) { CurrentMap = city };
            run(db, economy, quests);
            check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Quest action scenario integrity: " + name);
        }
        Message Report(Quests quests, long id, long progress = 1) => catalog.Decode(quests.Handle("CS_TASK_ACTION_UPDATE", Of(("task_type", 1), ("action_id", id), ("progress", progress)))![0]);
        void Stage(ProfileStore db, Quests quests, long action, long kind = 1)
        {
            var definition = content.Action(kind, action)!; var task = content.Step(kind, definition.I("origin_step"))!.I("origin_task_id");
            quests.Begin(kind, task); db.Execute("UPDATE offline_quest SET step=$p0,activated=1 WHERE role=$p1 AND type=$p2 AND task=$p3", definition.I("origin_step"), role, kind, task);
        }
        Scenario("grant-spend", (db, economy, quests) =>
        {
            Stage(db, quests, 3101700300);
            check(Report(quests, 3101700300, 0).I("progress") == 0 && economy.Stack(21400012) == 0, "Authored interaction must signal before quest item grant");
            check(Report(quests, 3101700300).I("progress") == 1 && economy.Stack(21400012) == 1, "Authored type-one item pair grants its exact quest item");
            check(Report(quests, 3101700300).I("progress") == 1 && economy.Stack(21400012) == 1, "Repeated quest grant packet cannot duplicate the item");
            Stage(db, quests, 3101704000);
            check(Report(quests, 3101704000).I("progress") == 1 && economy.Stack(21400012) == 0, "Authored matching removal spends the quest item once");
            check(Report(quests, 3101704000).I("progress") == 1 && economy.Stack(21400012) == 0, "Repeated quest spend packet is idempotent");
            // Simulate an authored checkpoint replay; effect receipts survive progress rewind.
            Stage(db, quests, 3101700300); db.Execute("DELETE FROM offline_quest_action WHERE action=3101700300");
            check(Report(quests, 3101700300).I("progress") == 1 && economy.Stack(21400012) == 0, "Checkpoint replay cannot grant a second copy of an already consumed quest item");
        });
        Scenario("atomic-cost", (db, economy, quests) =>
        {
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM"); Stage(db, quests, 310152000);
            economy.Grant(21400001, 1, "fixture:quest-cost", gm);
            check(Report(quests, 310152000).I("progress") == 0 && economy.Stack(21400001) == 1, "Incomplete multi-item cost rolls back every earlier deduction");
            check(db.Query("SELECT reason FROM qy_quest_pending WHERE action=310152000").Length == 1 && db.Query("SELECT 1 FROM qy_quest_effect WHERE action=310152000").Length == 0, "Blocked quest cost has a diagnostic and no successful effect receipt");
            foreach (var id in new[] { 21400002L, 21400003L, 21400004L }) economy.Grant(id, 1, "fixture:quest-cost", gm);
            quests.Pump(city);
            check(new[] { 21400001L, 21400002L, 21400003L, 21400004L }.All(id => economy.Stack(id) == 0) && db.Query("SELECT 1 FROM qy_quest_effect WHERE action=310152000").Length == 1, "Previously signalled action retries atomically when the missing costs arrive");
        });
        Scenario("owned-condition", (db, economy, quests) =>
        {
            Stage(db, quests, 1100206101); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=1100206101 AND progress=1").Length == 0, "Owned-character item predicate cannot be completed by a forged progress flag");
            check(Report(quests, 1100206101).I("progress") == 0, "Unsatisfied ownership predicate remains waiting after a client report");
            economy.Grant(11041004, 1, "fixture:owned-character", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM")); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=1100206101 AND progress=1").Length == 1, "Quest ownership predicates count the actual owned character rather than a removed voucher");
        });
        Scenario("level-condition", (db, economy, quests) =>
        {
            Stage(db, quests, 999890100); db.Execute("UPDATE qy_progression SET level=19"); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=999890100 AND progress=1").Length == 0, "Team level nineteen cannot satisfy the authored level-twenty gate");
            db.Execute("UPDATE qy_progression SET level=20"); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=999890100 AND progress=1").Length == 1, "Actual persisted team level satisfies the authored gate");
        });
        Scenario("preowned-story-character", (db, economy, quests) =>
        {
            const long actionId = 1100100100;
            Stage(db, quests, actionId); quests.CurrentMap = storyCity;
            var grant = EconomyContent.ParseItem(content.Action(1, actionId)!.Text("server_param1").Replace('#', '='));
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
            economy.Grant(grant.Item, grant.Count, "fixture:preowned-story", gm);
            var owned = db.Query("SELECT instance,character,level FROM qy_character ORDER BY instance");
            var inventory = System.Text.Json.JsonSerializer.Serialize(economy.Bag());
            var result = Report(quests, actionId);
            check(result.I("result") == 0 && result.I("progress") == 1 && quests.Data(1, 11001)!.Value.Data.Child("current_step").I("step_id") == 11001002,
                "Already-owned story character completes its ownership effect and advances only to the next authored cutscene step");
            check(System.Text.Json.JsonSerializer.Serialize(owned) == System.Text.Json.JsonSerializer.Serialize(db.Query("SELECT instance,character,level FROM qy_character ORDER BY instance")) && inventory == System.Text.Json.JsonSerializer.Serialize(economy.Bag()),
                "Story ownership recovery preserves character instances and does not duplicate first-unlock materials");
            check(db.Query("SELECT 1 FROM qy_quest_effect WHERE action=$p0", actionId).Length == 1 && db.Query("SELECT 1 FROM qy_quest_pending WHERE action=$p0", actionId).Length == 0 &&
                db.Query("SELECT delta FROM qy_asset_audit WHERE source=$p0", "quest-action:1:11001:" + actionId).Single().I("delta") == 0, "Recovered story unlock writes one effect receipt and a zero-delta ownership audit");
            var auditCount = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n");
            check(Report(quests, actionId).I("progress") == 1 && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit")[0].I("n") == auditCount, "Repeated recovered story action cannot award extra assets");
            var duplicateRejected = false;
            try { economy.Grant(grant.Item, 1, "fixture:ordinary-duplicate", gm); } catch (ArgumentException) { duplicateRejected = true; }
            check(duplicateRejected, "Quest ownership recovery does not invent a generic character-duplicate conversion policy");
        });
        Scenario("city-subquest", (db, economy, quests) =>
        {
            Stage(db, quests, 110010600);
            check(Report(quests, 110010600).I("result") != 0 && quests.Data(1, 11000) == null, "City subquest cannot start from a different world");
            quests.CurrentMap = storyCity;
            check(Report(quests, 110010600, 0).I("progress") == 0 && quests.Data(1, 11000) == null, "Parent client action must signal before starting the authored subquest");
            check(Report(quests, 110010600).I("progress") == 1 && quests.Data(1, 11000) is { Finished: false } child && child.Data.Child("current_step").I("step_id") == 1100100, "City parent starts the exact authored subquest and preserves its first cutscene step");
            var before = quests.Data(1, 11000)!.Value.Data.Child("current_step").I("step_id"); Report(quests, 110010600); quests.Pump(storyCity);
            check(quests.Data(1, 11000)!.Value.Data.Child("current_step").I("step_id") == before && db.Query("SELECT COUNT(*) AS n FROM offline_quest WHERE type=1 AND task=11000")[0].I("n") == 1, "Repeated parent signal cannot reset or fast-forward its child cutscene");
            quests.CurrentMap = city; check(Report(quests, 110010600).I("progress") == 1, "Late duplicate action acknowledgement survives leaving the original world");
        });
        Scenario("cross-namespace-wait", (db, economy, quests) =>
        {
            var action = content.Actions.Values.Single(a => a.I("server_target_type") == 20 && a.Text("server_param1") == "9034" && a.Text("server_param2") == "2");
            Stage(db, quests, action.I("ID")); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=$p0 AND progress=1", action.I("ID")).Length == 0, "Finished-subquest predicate waits for the declared namespace");
            quests.Begin(2, 9034); db.Execute("UPDATE offline_quest SET finished=1 WHERE type=2 AND task=9034"); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=$p0 AND progress=1", action.I("ID")).Length == 1, "Type-one parent observes completion of the authored type-two child");
        });
        Scenario("unknown", (db, economy, quests) =>
        {
            var action = content.Actions.First(p => p.Key.Type == 1 && !content.QuestActions.Handles(p.Value.I("server_target_type")) && p.Value.I("MapID") == 100).Value;
            Stage(db, quests, action.I("ID")); List<Message> diagnostics = []; quests.Diagnostic = (_, message) => diagnostics.Add(message); quests.Pump(city);
            check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=$p0 AND progress=1", action.I("ID")).Length == 0 && diagnostics.Any(m => m.I("server_target_type") == action.I("server_target_type")), "Unknown server actions stay incomplete and publish an exact diagnostic");
            var count = diagnostics.Count; quests.Pump(city); check(diagnostics.Count == count, "Unchanged pending action reasons do not flood the log");
        });
        Scenario("case-unlock", (db, economy, quests) =>
        {
            Stage(db, quests, 7010000600);
            check(!quests.Cases.IsUnlocked(3001) && Report(quests, 7010000600).I("progress") == 1 && quests.Cases.IsUnlocked(3001), "Authored type-seven interaction unlocks its actual case rather than remaining silently unavailable");
            check(Report(quests, 7010000600).I("progress") == 1 && db.Query("SELECT * FROM qy_case WHERE id=3001").Length == 1, "Repeated case-unlock action cannot create another owned case");
        });
        Scenario("case-clue", (db, economy, quests) =>
        {
            var grant = content.Actions.First(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 8 && p.Value.I("MapID") == 100 && long.TryParse(p.Value.Text("server_param1"), out var id) && content.Cases.Clues.ContainsKey(id)).Value;
            var clue = long.Parse(grant.Text("server_param1"), System.Globalization.CultureInfo.InvariantCulture); Stage(db, quests, grant.I("ID"));
            check(Report(quests, grant.I("ID")).I("progress") == 1 && quests.Cases.HasClue(clue), "Authored type-eight action grants the exact current-build clue identity");
            var before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id"));
            check(Report(quests, grant.I("ID")).I("progress") == 1 && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "Clue action receipt preserves acquisition state across packet retry");
        });
        Scenario("case-clue-condition", (db, economy, quests) =>
        {
            var condition = content.Actions.First(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 17 && p.Value.I("MapID") == 100 && long.TryParse(p.Value.Text("server_param1"), out var id) && content.Cases.Clues.ContainsKey(id)).Value;
            var clue = long.Parse(condition.Text("server_param1"), System.Globalization.CultureInfo.InvariantCulture); Stage(db, quests, condition.I("ID"));
            check(Report(quests, condition.I("ID")).I("progress") == 0 && !quests.Cases.HasClue(clue), "A clue ownership condition cannot be completed by a client progress claim");
            quests.Cases.GrantClue(clue);
            check(Report(quests, condition.I("ID")).I("progress") == 1, "Type-seventeen condition advances only after actual persisted clue acquisition");
        });
        Scenario("case-clue-batch", (db, economy, quests) =>
        {
            Stage(db, quests, 1103102400);
            check(Report(quests, 1103102400).I("progress") == 1 && quests.Cases.HasClue(1002205) && quests.Cases.HasClue(1002207), "Authored hash-separated clue grant applies every listed clue in one action");
            var before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id"));
            check(Report(quests, 1103102400).I("progress") == 1 && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "Retrying a multi-clue action preserves both gain timestamps and its single effect receipt");
            var definition = content.Action(1, 1103102400)!; var original = definition["server_param1"];
            try
            {
                definition["server_param1"] = "1002201#4294967295";
                db.Execute("DELETE FROM qy_quest_effect WHERE action=1103102400"); db.Execute("DELETE FROM offline_quest_action WHERE action=1103102400"); Stage(db, quests, 1103102400);
                check(Report(quests, 1103102400).I("progress") == 0 && !quests.Cases.HasClue(1002201) && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "A later invalid clue rolls back an earlier valid grant and leaves the entire action pending");
            }
            finally { definition["server_param1"] = original; }
        });
        Scenario("case-clue-mode", (db, economy, quests) =>
        {
            var condition = content.Actions.First(p => p.Key.Type == 1 && p.Value.I("server_target_type") == 17 && p.Value.Text("server_param2") == "2" && p.Value.Text("server_param1").Split('#').All(id => content.Cases.Clues.ContainsKey(long.Parse(id, System.Globalization.CultureInfo.InvariantCulture)))).Value;
            Stage(db, quests, condition.I("ID"));
            foreach (var id in condition.Text("server_param1").Split('#')) quests.Cases.GrantClue(long.Parse(id, System.Globalization.CultureInfo.InvariantCulture));
            quests.CurrentMap = content.Maps.First(p => p.Value.I("WorldID") == condition.I("MapID")).Key;
            check(Report(quests, condition.I("ID")).I("progress") == 0 && db.Query("SELECT reason FROM qy_quest_pending WHERE action=$p0", condition.I("ID")).Any(r => r.Text("reason").Contains("mode 2", StringComparison.Ordinal)), "Unrecovered clue-condition mode two is not silently treated as ordinary ownership, even with all clues owned");
        });
    }
}
