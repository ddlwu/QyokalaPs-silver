using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using System.Text.Json;
using static Qyokala.Server.Protocol.Message;

internal static class GachaChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        // All weights, guarantees, limits and conversion amounts below are synthetic.
        // They test the engine and are NEVER loaded as official/live pool rules.
        var rewards = new[] { new GachaReward(11051505, 1, "ssr", false, [(1, 5)]), new GachaReward(11051502, 1, "ssr", true, [(1, 5)]), new GachaReward(12031001, 100, "r", false, []), new GachaReward(11041003, 10, "sr", false, [(1, 2)]) };
        var pool = new GachaPool(1001, 0, [1], 1, 10, 3, 2, 1, 0, 0, 12, 0, 40, rewards, [new(2, [(1, 10)])], 2, [11051505], "Synthetic test configuration; not official probabilities");
        _ = new GachaContent(content, [pool]);
        check(content.Gacha.Pools.Count == 0, "No synthetic gacha rule is configured in distributed game content");
        check(GachaSampler.Roll(pool, new(), _ => 0).Reward.Item == 11051505 && GachaSampler.Roll(pool, new(), _ => 1).Reward.Item == 11051502 && GachaSampler.Roll(pool, new(), _ => 2).Reward.Item == 12031001 && GachaSampler.Roll(pool, new(), _ => 111).Reward.Item == 11041003, "Weighted sampling covers the exact synthetic interval boundaries");
        var common = GachaSampler.Roll(pool, new(), _ => 2);
        check(common.Next.Total == 1 && common.Next.SsrMisses == 1 && common.Next.SrMisses == 1, "Common draw advances both guarantee counters");
        check(GachaSampler.Roll(pool, new(2, 2, 0, 0), _ => 0).Reward.Tier == "ssr", "SSR hard guarantee restricts sampling to SSR candidates");
        check(GachaSampler.Roll(pool, new(1, 1, 1, 0), _ => 2).Reward.Tier == "sr", "SR hard guarantee uses the SR-or-better weighted subset");
        var featured = GachaSampler.Roll(pool, new(3, 2, 0, 1), _ => 0);
        check(featured.Reward.Featured && featured.Next.FeaturedMisses == 0, "Featured guarantee applies after the configured SSR misses");
        void Invalid(GachaPool invalid, string message)
        {
            var rejected = false; try { _ = new GachaContent(content, [invalid]); } catch (ProtocolException) { rejected = true; }
            check(rejected, message);
        }
        Invalid(pool with { Id = 999999 }, "A gacha pool absent from client UI metadata is rejected");
        Invalid(pool with { SingleCost = 0 }, "Unset or invalid pool costs do not create a free banner");
        Invalid(pool with { ResetOffsetMinutes = 900 }, "Invalid reset timezone is rejected");
        Invalid(pool with { Rewards = [rewards[0] with { Duplicate = [] }] }, "Character pools need explicit duplicate conversion rules");
        Invalid(pool with { Rewards = [rewards[2] with { Tier = "ssr" }] }, "Rewards cannot be relabeled into a different client-declared tier");
        Invalid(pool with { Rewards = [rewards[0] with { Weight = -1 }] }, "Negative weights are rejected");
        var configPath = Path.Combine(temp, "gacha-rules.local.json");
        var rule = Of(("id", 1001), ("activity", 0), ("currencies", new long[] { 1 }), ("single_cost", 1), ("ten_cost", 10), ("ssr_pity", 0), ("sr_pity", 0), ("featured_pity", 0),
            ("start", 0), ("end", 0), ("daily_limit", 0), ("reset_offset_minutes", 0), ("maximum_draws", 0), ("rewards", new[] { Of(("item", 12031001), ("weight", 1), ("tier", "r"), ("featured", false), ("duplicate", Array.Empty<Message>())) }),
            ("rebates", Array.Empty<Message>()), ("self_select_draws", 0), ("self_select_items", Array.Empty<long>()), ("evidence", "Synthetic file-parser fixture; never an official rate"));
        var config = Of(("client_sha256", Catalog.ClientSha256), ("scope", "operator-configured"), ("pools", new[] { rule }));
        File.WriteAllText(configPath, JsonSerializer.Serialize(config));
        var fileRules = new GachaContent(content, rulesPath: configPath);
        check(fileRules.Pools.Count == 1 && fileRules.Pools[1001].Rewards.Single().Item == 12031001 && fileRules.RulesSha256?.Length == 64, "Explicit local rule file validates build identity and records its SHA-256");
        rule.Remove("reset_offset_minutes"); File.WriteAllText(configPath, JsonSerializer.Serialize(config));
        var missing = false; try { _ = new GachaContent(content, rulesPath: configPath); } catch (ProtocolException) { missing = true; }
        check(missing, "Missing rule fields remain unset rather than silently selecting a reset timezone");
        config["client_sha256"] = new string('0', 64); File.WriteAllText(configPath, JsonSerializer.Serialize(config));
        var wrongBuild = false; try { _ = new GachaContent(content, rulesPath: configPath); } catch (ProtocolException) { wrongBuild = true; }
        check(wrongBuild, "Local gacha rules for another build are rejected before serving requests");

        var forced = pool with { Rewards = [rewards[0]], SsrPity = 1, SrPity = 0, FeaturedPity = 0 };
        var rules = new GachaContent(content, [forced]); var schema = Path.Combine(data, "schema.sql"); var path = Path.Combine(temp, "gacha.sqlite3");
        var now = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
        const long role = GameApplication.Role; var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        using (var db = new ProfileStore(path, schema))
        {
            _ = new GameApplication(catalog, db, content, 81, 30014); var economy = new Economy(catalog, db, content, role);
            var gacha = new Gacha(catalog, db, content, economy, role, rules, () => now, _ => 0);
            List<Envelope> Draw(ulong action, bool multi = false) => gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", 1001), ("is_mult", multi), ("action_id", action)))!;
            Message Result(List<Envelope> messages) => catalog.Decode(messages.Last(m => m.Command == catalog.Ids["SC_Gacha_Result"]));
            Message Query() => catalog.Decode(gacha.Handle("CS_Get_Pool_Info_Req", new())![0]);
            check(Result(Draw(1)).I("result") == catalog.Code("ENM_TEXT_GACHA_COST_ERR") && db.Query("SELECT * FROM qy_gacha_state").Length == 0, "Unaffordable pull does not create counters or consume assets");
            economy.Grant(1, 100, "fixture:gacha", gm);
            check(Query().Flag("is_first_gacha") && Query().Flag("is_first_mult"), "New profile exposes both first-draw flags");
            var first = Draw(42); var precious = catalog.Decode(first.Single(m => m.Command == catalog.Ids["SC_PRECIOUS_AWARD_SHOW_NTF"]));
            check(Result(first).I("result") == 0 && economy.Balance(1) == 99 && economy.Characters().Any(c => c.I("character_id") == 1505) && precious.Rows("items").Single().Flag("is_new"), "Single pull pays once, grants the native character, and emits the ceremony item");
            check(Result(first).Rows("cost").Single().I("count") == 1 && gacha.History().Rows("records").Length == 1 && !Query().Flag("is_first_gacha"), "Successful pull records exact cost and persistent history");
            var repeat = Draw(42);
            check(Result(repeat).I("result") == 0 && economy.Balance(1) == 99 && gacha.History().Rows("records").Length == 1 && repeat.Count == 2, "Same action replays its acknowledgement without spending or granting again");
            check(Result(Draw(42, true)).I("result") != 0 && economy.Balance(1) == 99, "An action ID cannot be reused for a different pull size");
            var early = gacha.Handle("CS_GACHA_SELF_SELECT_CLAIM_REQ", Of(("pool_id", 1001), ("selected_item_id", 11051505)))!;
            check(catalog.Decode(early[0]).I("result") != 0, "Self-selection cannot be claimed before its configured threshold");
            var second = Draw(43); var duplicate = catalog.Decode(second.Single(m => m.Command == catalog.Ids["SC_PRECIOUS_AWARD_SHOW_NTF"])).Rows("items").Single();
            check(Result(second).I("result") == 0 && economy.Balance(1) == 103 && economy.Characters().Count(c => c.I("character_id") == 1505) == 1 && duplicate.Rows("repeat_convert").Single().I("count") == 5, "Duplicate character uses the configured conversion and never creates another character instance");
            var rebate = gacha.Handle("CS_GACHA_REBATE_CLAIM_REQ", Of(("pool_id", 1001), ("count_trigger", 2)))!;
            var balance = economy.Balance(1);
            check(catalog.Decode(rebate[0]).I("result") == 0 && balance == 113, "Earned rebate grants its configured reward");
            gacha.Handle("CS_GACHA_REBATE_CLAIM_REQ", Of(("pool_id", 1001), ("count_trigger", 2)));
            check(economy.Balance(1) == balance, "Repeated rebate does not duplicate rewards");
            var self = gacha.Handle("CS_GACHA_SELF_SELECT_CLAIM_REQ", Of(("pool_id", 1001), ("selected_item_id", 11051505)))!;
            balance = economy.Balance(1);
            check(catalog.Decode(self[0]).I("result") == 0 && balance == 118, "Self-selection applies duplicate conversion to an already owned selection");
            gacha.Handle("CS_GACHA_SELF_SELECT_CLAIM_REQ", Of(("pool_id", 1001), ("selected_item_id", 11051505)));
            check(economy.Balance(1) == balance, "Self-selection claim is idempotent");
            var ten = Draw(44, true);
            check(Result(ten).I("result") == 0 && gacha.History().Rows("records").Length == 12 && !Query().Flag("is_first_mult") && catalog.Decode(ten.Single(m => m.Command == catalog.Ids["SC_PRECIOUS_AWARD_SHOW_NTF"])).Rows("items").Length == 10, "Ten-pull returns ten native ceremony items and durable first-multi state");
            foreach (var envelope in ten) check(envelope.Body.Length <= Wire.MaxBytes && catalog.Decode(envelope) != null, "Gacha result round-trips the actual protobuf descriptor and size bound");
            balance = economy.Balance(1);
            check(Result(Draw(45)).I("result") == catalog.Code("ENM_TEXT_GACHA_DAILY_LIMIT") && economy.Balance(1) == balance, "Daily limit rejects another pull without a cost");
            now = now.AddDays(1);
            check(Result(Draw(46)).I("result") == 0 && gacha.History().Rows("records").Length == 13, "Configured day boundary resets daily quota while preserving total/pity history");
            balance = economy.Balance(1);
            check(Result(Draw(42)).Rows("pool_info").Single().I("accumulate_draw_count") == 13 && economy.Balance(1) == balance, "Old action acknowledgement uses current pool counters without replaying stale wallet updates");
        }
        using (var db = new ProfileStore(path, schema))
        {
            var economy = new Economy(catalog, db, content, role); var gacha = new Gacha(catalog, db, content, economy, role, rules, () => now, _ => 0);
            check(gacha.History().Rows("records").Length == 13 && db.Query("SELECT total,self_claimed,rebate,mults FROM qy_gacha_state").Single().I("total") == 13, "Gacha counters, history and claim receipts survive database reopen");
        }
        using (var db = new ProfileStore(Path.Combine(temp, "gacha-rollback.sqlite3"), schema))
        {
            _ = new GameApplication(catalog, db, content, 82, 30014); var economy = new Economy(catalog, db, content, role);
            var gacha = new Gacha(catalog, db, content, economy, role, rules, () => now, _ => 0);
            economy.Grant(1, 100, "fixture:gacha-rollback", gm);
            var audit = db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit").Single().I("n");
            db.Execute("CREATE TEMP TRIGGER reject_second_gacha BEFORE INSERT ON qy_gacha_draw WHEN (SELECT COUNT(*) FROM qy_gacha_draw)>0 BEGIN SELECT RAISE(ABORT,'Synthetic second-roll failure'); END");
            var failed = false;
            try { gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", 1001), ("is_mult", true), ("action_id", 5))); } catch (Microsoft.Data.Sqlite.SqliteException) { failed = true; }
            check(failed && economy.Balance(1) == 100 && economy.Characters().Length == 1 && gacha.History().Rows("records").Length == 0 && db.Query("SELECT * FROM qy_gacha_receipt").Length == 0 && db.Query("SELECT COUNT(*) AS n FROM qy_asset_audit").Single().I("n") == audit, "Mid-ten-pull failure rolls back currency, new character, conversion, audit, counters and receipts together");
            db.Execute("DROP TRIGGER reject_second_gacha");
            check(catalog.Decode(gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", 1001), ("is_mult", true), ("action_id", 5)))!.Last()).I("result") == 0 && gacha.History().Rows("records").Length == 10, "A rolled-back ten-pull can be retried with the same action ID");
        }
        using (var db = new ProfileStore(Path.Combine(temp, "gacha-currency-alias.sqlite3"), schema))
        {
            _ = new GameApplication(catalog, db, content, 83, 30014); var economy = new Economy(catalog, db, content, role);
            var aliases = forced with { Currencies = [770013, 21100007, 1], SingleCost = 20, TenCost = 200 };
            var gacha = new Gacha(catalog, db, content, economy, role, new GachaContent(content, [aliases]), () => now, _ => 0);
            economy.Grant(770013, 10, "fixture:gacha-alias", gm); economy.Grant(1, 50, "fixture:gacha-alias", gm);
            var result = catalog.Decode(gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", 1001), ("action_id", 1)))!.Last());
            check(result.I("result") == 0 && result.Rows("cost").Length == 2 && result.Rows("cost")[0].I("item_id") == 770013 && result.Rows("cost")[0].I("count") == 10 && result.Rows("cost")[1].I("item_id") == 1 && result.Rows("cost")[1].I("count") == 10, "Gacha payment follows item priority while skipping a second alias of the same wallet");
            check(economy.Balance(13) == 0 && economy.Balance(1) == 40, "Multi-currency gacha deductions persist exact absolute balances");
        }
    }
}
