using System.Text.Json;
using Microsoft.Data.Sqlite;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class GachaOverflowChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role;
        var defaults = new GachaContent(content, rulesPath: Path.Combine(data, "gacha-private-defaults.json"));
        var original = defaults.Pools[2002]; var reward = original.Rewards.First(r => content.Items[r.Item].I("UseType") == content.Economy.UseEffects.I("AddCharacter"));
        var forced = original with { Rewards = [reward], SsrPity = 1, SrPity = 0, FeaturedPity = 0 };
        var rules = new GachaContent(content, [forced]); var duplicateItem = reward.Duplicate.Single().Item;
        var limit = content.Items[duplicateItem].I("HoldLimit"); var ticket = forced.Currencies.Single(); var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        var path = Path.Combine(temp, "gacha-full-duplicate.sqlite3");
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 161, 32014); var economy = new Economy(catalog, db, content, role);
            db.Execute("DELETE FROM offline_quest"); economy.Initialize();
            economy.Grant(ticket, 50, "test:gacha-tickets", gm); economy.Grant(reward.Item, 1, "test:already-owned", gm);
            economy.Grant(duplicateItem, limit - economy.Stack(duplicateItem), "test:full-awakening-stack", gm);
            List<Message> diagnostics = [];
            var gacha = new Gacha(catalog, db, content, economy, role, rules, random: _ => 0, diagnostic: (kind, fields) => { fields["kind"] = kind; diagnostics.Add(fields); });
            List<Envelope> Draw(ulong action) => gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", 2002), ("is_mult", true), ("action_id", action)))!;
            Message Result(List<Envelope> messages) => catalog.Decode(messages.Single(m => m.Command == catalog.Ids["SC_Gacha_Result"]));
            string Snapshot() => JsonSerializer.Serialize(new { bag = economy.Bag(), reserve = economy.GachaOverflow(), state = db.Query("SELECT * FROM qy_gacha_state"), history = gacha.History(), receipt = db.Query("SELECT * FROM qy_gacha_receipt"), audit = db.Query("SELECT * FROM qy_asset_audit ORDER BY rowid") });
            var result = Draw(1797325601000);
            check(Result(result).I("result") == 0 && economy.Stack(ticket) == 40 && economy.Stack(duplicateItem) == limit && economy.GachaOverflow().Single().I("count") == 10, "Observed banner 2002 at 999/999 awakening capacity completes ten draws and preserves every excess conversion in a durable reserve");
            check(gacha.History().Rows("records").Length == 10 && catalog.Decode(result.Single(r => r.Command == catalog.Ids["SC_PRECIOUS_AWARD_SHOW_NTF"])).Rows("items").All(r => r.Rows("repeat_convert").Single().I("item_id") == duplicateItem), "Native ceremony and history retain actual duplicate reward identities without inventing another currency");
            var next = Draw(1797325601000);
            check(Result(next).I("result") == 0 && economy.Stack(ticket) == 30 && economy.GachaOverflowQuantity() == 20 && gacha.History().Rows("records").Length == 20, "Separate ten-pulls sharing the observed analytics ID each pay and reserve their own ten rewards");
            check(diagnostics.Last().Rows("overflow_reserve").Single().I("count") == 20 && economy.GachaOverflowDescription().Contains("not spendable until delivered", StringComparison.Ordinal), "Diagnostics and the bot description distinguish reserved rewards from spendable inventory");
            check(economy.DeliverGachaOverflow().Count == 0 && economy.GachaOverflowQuantity() == 20, "A full stack cannot silently absorb or discard pending rewards");
            economy.Exchange([(duplicateItem, 3)], [], "test:awakening-use", gm);
            List<Envelope> Call(string name, Message request) { var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)))!; }
            Call("CS_ACCOUNT_LOGIN", new()); var login = catalog.Decode(Call("CS_ROLE_LOGIN", Of(("role_id", role)))[0]); var map = login.I("map_id");
            Call("CS_ENTER_MAP", Of(("role_id", role), ("map_id", map))); Call("CS_FIN_ENTER_MAP", Of(("role_id", role), ("map_id", map)));
            check(economy.Stack(duplicateItem) == limit && economy.GachaOverflowQuantity() == 17, "The authenticated application automatically delivers only the room actually freed by material use");
            var reserveBefore = economy.GachaOverflowQuantity(); Call("CS_ITEM_BAG_GET_LIST", new());
            check(economy.GachaOverflowQuantity() == reserveBefore && economy.Stack(duplicateItem) == limit, "Repeated inventory queries cannot repeat overflow delivery");
            var chat = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/gacha overflow")));
            check(chat.Any(r => r.Command == catalog.Ids["SC_CHAT_MSG_NTF"] && catalog.Decode(r).Child("msg").Text("content").Contains("x17", StringComparison.Ordinal)), "The native bot command exposes the exact saved overflow balance");
            var beforeFailure = Snapshot();
            db.Execute("CREATE TEMP TRIGGER fail_overflow_ten BEFORE INSERT ON qy_gacha_draw WHEN (SELECT COUNT(*) FROM qy_gacha_draw)>20 BEGIN SELECT RAISE(ABORT,'test failure'); END");
            var failed = false; try { Draw(1797325601001); } catch (SqliteException) { failed = true; }
            db.Execute("DROP TRIGGER fail_overflow_ten");
            check(failed && Snapshot() == beforeFailure, "A later ten-pull write failure restores cost, overflow reservations, history, pity, receipts and audits together");
            db.Execute("UPDATE qy_gacha_overflow SET count=$p0 WHERE role=$p1 AND item=$p2", (long)uint.MaxValue, role, duplicateItem);
            beforeFailure = Snapshot(); var bounded = Draw(1797325601002);
            check(Result(bounded).I("result") == catalog.Code("ENM_TEXT_GACHA_DROP_ERR") && Snapshot() == beforeFailure && diagnostics.Last().Text("stage") == "reward" && diagnostics.Last().I("reward_item") == reward.Item && diagnostics.Last().Text("reason").Contains("quantity bound", StringComparison.Ordinal), "Reserve capacity failure is explicit, diagnosed with the failing reward and fully rolled back");
            db.Execute("UPDATE qy_gacha_overflow SET count=17 WHERE role=$p0 AND item=$p1", role, duplicateItem);
            economy.Exchange([(duplicateItem, 20)], [], "test:overflow-room", gm);
            var delivered = economy.DeliverGachaOverflow();
            check(economy.Stack(duplicateItem) == limit - 3 && economy.GachaOverflow().Length == 0 && delivered.Any(r => r.Command == catalog.Ids["SC_ITEM_BAG_CHANGE_NTF"]), "Enough room withdraws and delivers the exact remaining reserve with a native absolute inventory update");
            check(economy.DeliverGachaOverflow().Count == 0 && economy.Stack(duplicateItem) == limit - 3, "An empty reserve is idempotent after delivery");
            // Leave a genuine full-stack award pending for the reopen test.
            economy.Grant(duplicateItem, 3, "test:refill", gm); Draw(1797325601003);
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, db, content, role); economy.Initialize();
            check(economy.Stack(duplicateItem) == limit && economy.GachaOverflowQuantity() == 10 && economy.GachaOverflowDescription().Contains("x10", StringComparison.Ordinal), "Full-stack gacha reserves survive reopening and remain distinct from the 999-item inventory cap");
        }
        using (var db = new ProfileStore(Path.Combine(temp, "gacha-analytics-id.sqlite3"), Path.Combine(data, "schema.sql")))
        {
            _ = new GameApplication(catalog, db, content, 162, 32014); var economy = new Economy(catalog, db, content, role);
            economy.Grant(ticket, 50, "test:analytics-tickets", gm);
            var analyticsId = 1797325601000L;
            db.Execute("INSERT INTO qy_gacha_receipt VALUES($p0,$p1,1002,1,$p2,$p3)", role, analyticsId.ToString(System.Globalization.CultureInfo.InvariantCulture), new byte[] { 8, 1 }, new byte[] { 8, 1 });
            var legacy = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_gacha_receipt"));
            var gacha = new Gacha(catalog, db, content, economy, role, defaults, random: _ => 0);
            foreach (var (pool, multi, count) in new[] { (2002L, true, 10), (1002L, false, 1), (1002L, true, 10), (3002L, true, 10) })
            {
                var ticketsBefore = economy.Stack(ticket); var historyBefore = gacha.History().Rows("records").Length;
                var replies = gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", pool), ("is_mult", multi), ("action_id", analyticsId)))!;
                check(catalog.Decode(replies.Single(r => r.Command == catalog.Ids["SC_Gacha_Result"])).I("result") == 0 && economy.Stack(ticket) == ticketsBefore - count && gacha.History().Rows("records").Length == historyBefore + count, "Observed constant analytics action ID supports each new banner/size request despite a colliding legacy receipt: " + pool + "/" + count);
            }
            check(JsonSerializer.Serialize(db.Query("SELECT * FROM qy_gacha_receipt")) == legacy, "Unused legacy receipt bytes are preserved for inspection instead of rewriting past rewards");
        }
    }
}
