using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class LetterChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001;
        var path = Path.Combine(temp, "quest-letters.sqlite3");
        using var db = new ProfileStore(path, Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 110, 32014); var quests = app.Quests;
        db.Execute("DELETE FROM offline_quest"); quests.CurrentMap = city;
        var letters = quests.Letters;
        Message Call(string name, Message request) => catalog.Decode(letters.Handle(name, request)![0]);
        Message State(long id) => Call("CS_LETTER_ALL_REQ", new()).Rows("letter_datas").Single(l => l.I("id") == id);
        foreach (var action in content.Actions.Values.Where(a => a.I("server_target_type") is 41 or 50))
        {
            var id = long.Parse(action.Text("server_param1"), System.Globalization.CultureInfo.InvariantCulture);
            check(content.Letters.Letters.ContainsKey(id), "Letter quest predicate resolves the authored current-build letter: " + action.I("ID"));
        }
        check(Call("CS_LETTER_READ_REQ", Of(("letter_id", 31150009))).I("result") != 0 && db.Query("SELECT * FROM qy_letter").Length == 0, "Unreceived letters cannot be read or manufactured by a client request");
        quests.Begin(1, 111001);
        var delivered = letters.DeliverQuestLetters();
        check(delivered.Any(e => catalog.Commands[e.Command].Name == "SC_LETTER_RECV_NTF" && catalog.Decode(e).Child("letter_data").I("id") == 31150009) && letters.DeliverQuestLetters().Count == 0, "Receiving the authored quest delivers its OpenLetterUI letter exactly once");
        check(Call("CS_LETTER_REPLY_REQ", Of(("letter_id", 31150009), ("option_id", 46001))).I("result") != 0 && !letters.Replied(31150009, 0), "Reply requires a persisted read before a valid option can be submitted");
        check(Call("CS_LETTER_READ_REQ", Of(("letter_id", 31150009))).I("result") == 0 && letters.Read(31150009) && !letters.Replied(31150009, 0), "Native read persists without falsely satisfying a reply condition");
        var actionId = 11100100101L;
        var wait = catalog.Decode(quests.Handle("CS_TASK_ACTION_UPDATE", Of(("task_type", 1), ("action_id", actionId), ("progress", 1)))![0]);
        check(wait.I("progress") == 0, "Type-41 reply wait remains incomplete after reading and a forged progress report");
        check(Call("CS_LETTER_REPLY_REQ", Of(("letter_id", 31150009), ("option_id", 6001))).I("result") != 0 && !letters.Replied(31150009, 0), "A valid option from a different letter template cannot satisfy this reply");
        var extra = Of(("letter_id", 31150009), ("option_id", 46001), ("commit_items", new[] { Of(("item_id", 21206002), ("count", 5)) }));
        check(Call("CS_LETTER_REPLY_REQ", extra).I("result") != 0 && !letters.Replied(31150009, 0), "Text replies reject unrequested item submissions");
        var request = Of(("letter_id", 31150009), ("option_id", 46001));
        check(Call("CS_LETTER_REPLY_REQ", request).I("result") == 0 && letters.Replied(31150009, 46001), "Native letter reply records the actual authored selected option");
        var before = JsonSerializer.Serialize(State(31150009));
        check(Call("CS_LETTER_REPLY_REQ", request).I("result") == 0 && before == JsonSerializer.Serialize(State(31150009)), "Identical reply retries preserve timestamps and submitted items");
        quests.Pump(city);
        check(db.Query("SELECT progress FROM offline_quest_action WHERE action=$p0", actionId).Single().I("progress") == 1, "A retained reply predicate completes only after real native reply persistence");
        quests.Begin(1, 111004); letters.DeliverQuestLetters();
        db.Execute("UPDATE offline_quest SET step=111004002 WHERE role=$p0 AND type=1 AND task=111004", role);
        quests.Pump(city);
        check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=11100400200 AND progress=1").Length == 0, "Type-50 read wait does not treat delivery as reading");
        Call("CS_LETTER_READ_REQ", Of(("letter_id", 31150056))); quests.Pump(city);
        check(db.Query("SELECT 1 FROM offline_quest_action WHERE action=11100400200 AND progress=1").Length == 1, "Persisted native read satisfies the matching type-50 predicate");
        check(Call("CS_LETTER_MARK_PAGE_OPENED_REQ", new()).I("result") == 0 && Call("CS_LETTER_ALL_REQ", new()).Flag("has_opened_page"), "Native letter-page opened state persists independently of read status");
        using (var reopened = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var restored = new Quests(catalog, reopened, content, role);
            check(restored.Letters.Replied(31150009, 46001) && restored.Letters.Read(31150056) && restored.Letters.DeliverQuestLetters().Count == 0, "Letter read/reply states and delivery receipts survive reopening");
        }
        check(db.Query("PRAGMA foreign_key_check").Length == 0, "Letter state and all quest foreign keys remain valid");
        void ReceiveFixture(long id)
        {
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            db.Execute("INSERT INTO qy_letter VALUES($p0,$p1,$p2)", role, id, catalog.Encode("msg.LetterData", Of(("id", id), ("state", catalog.Enum("EnmLetterState", "ENM_LETTER_STATE_READ")), ("recv_time", time), ("read_time", time))));
        }
        var itemLetter = content.Letters.Letters.Values.Single(l => l.I("ReplyTemp") == 3).I("ID"); ReceiveFixture(itemLetter);
        var economy = new Economy(catalog, db, content, role);
        var cost = Of(("letter_id", itemLetter), ("option_id", 3001), ("commit_items", new[] { Of(("item_id", 21206002), ("count", 5)) }));
        var beforeCost = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_asset_audit"));
        check(Call("CS_LETTER_REPLY_REQ", cost).I("result") != 0 && !letters.Replied(itemLetter, 0) && beforeCost == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_asset_audit")), "Insufficient letter submission cannot record a reply or a partial item deduction");
        economy.Grant(21206002, 5, "fixture:letter-cost", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM"));
        check(Call("CS_LETTER_REPLY_REQ", cost).I("result") == 0 && economy.Stack(21206002) == 0 && letters.Replied(itemLetter, 3001), "Authored item reply atomically consumes the exact native item_id/count pair");
        var afterCost = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_asset_audit"));
        check(Call("CS_LETTER_REPLY_REQ", cost).I("result") == 0 && afterCost == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_asset_audit")), "Item reply retry cannot charge its cost twice");
        ReceiveFixture(31150002); var balance = economy.OwnedQuantity(770002);
        check(Call("CS_LETTER_GET_REWARD_REQ", Of(("letter_id", 31150002))).I("result") == 0 && economy.OwnedQuantity(770002) == balance + 300 && State(31150002).Flag("is_rewarded"), "Authored letter reward changes the real wallet and stores its claim receipt atomically");
        check(Call("CS_LETTER_GET_REWARD_REQ", Of(("letter_id", 31150002))).I("result") == 0 && economy.OwnedQuantity(770002) == balance + 300, "Letter reward retry cannot duplicate currency");
        var eventLetter = content.Letters.Letters.Values.Single(l => l.I("ReplyTemp") == 2).I("ID"); ReceiveFixture(eventLetter);
        before = JsonSerializer.Serialize(quests.Data(1, 111001));
        check(Call("CS_LETTER_REPLY_REQ", Of(("letter_id", eventLetter), ("option_id", 2003))).I("result") == 0 && before == JsonSerializer.Serialize(quests.Data(1, 111001)), "Authored namespaced quest reply trigger preserves an already-started child");
        var bad = State(31150009); bad["option_id"] = 6001;
        db.Execute("UPDATE qy_letter SET data=$p0 WHERE role=$p1 AND id=31150009", catalog.Encode("msg.LetterData", bad), role);
        var rejected = false;
        try { letters.Replied(31150009, 0); } catch (ProtocolException) { rejected = true; }
        check(rejected, "A stored reply option from the wrong template is rejected before satisfying quest progress");
    }
}
