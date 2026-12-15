using System.Text.Json;
using Qyokala.Server;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class EventMenuChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "event-menus.sqlite3"); const long role = GameApplication.Role;
        var now = DateTimeOffset.Parse("2026-12-14T16:59:59Z", System.Globalization.CultureInfo.InvariantCulture);
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 91, 32014); var economy = new Economy(catalog, db, content, role);
            var events = new CityActivities(catalog, db, content, economy, role, () => now);
            check(events.Handle("UNRELATED_REQUEST", Of(("activity_id", new long[] { 1001, 1019 }))) == null, "City activity dispatch checks command ownership before reading unrelated structured activity fields");
            Message First(string command, Message request) => catalog.Decode(events.Handle(command, request)![0]);
            var activities = First("CS_ACTIVITY_LIST_REQ", new()).Child("activity_list").Rows("activity_infos");
            check(activities.Length == 15 && activities.All(a => content.Events.Activities.ContainsKey(a.I("activity_id"))) && activities.Any(a => a.I("activity_id") == 1001) && activities.All(a => a.I("activity_id") != 1021), "City Events lists authored sign-in and permanent task activities, excluding unsupported timed resets");
            check(First("CS_ACTIVITY_UNLOCK_REQ", Of(("activity_id", 1001))).I("result") == 0 && First("CS_ACTIVITY_UNLOCK_REQ", Of(("activity_id", 1021))).I("result") != 0 && First("CS_ACTIVITY_UNLOCK_REQ", Of(("activity_id", 99999))).I("result") != 0, "Activity unlock validates the offered build-matched activity set");
            var assets = JsonSerializer.Serialize(economy.Bag()); var story = JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task"));
            var snapshot = First("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 1001))).Child("activity_data");
            check(snapshot.Rows("signin_datas").Length == 14 && snapshot.Rows("reward_confs").Length == 14 && snapshot.Rows("signin_datas").Count(d => d.Flag("is_signed_in")) == 1 && snapshot.Rows("signin_datas").All(d => !d.Flag("has_claimed")), "Sign-in query accrues the first attendance day without fabricating claimed rewards");
            check(JsonSerializer.Serialize(economy.Bag()) == assets && First("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 99999))).I("result") != 0, "Activity reads and invalid IDs do not grant assets");
            var before = economy.Stack(21100001); var claim = First("CS_SIGNIN_ACTIVITY_REWARD", Of(("activity_id", 1001)));
            check(claim.I("result") == 0 && claim.I("day") == 1 && economy.Stack(21100001) == before + 2 && claim.Rows("reward_items").Single().I("count") == 2, "Sign-in day one grants the exact authored two-ticket reward");
            assets = JsonSerializer.Serialize(economy.Bag());
            check(First("CS_SIGNIN_ACTIVITY_REWARD", Of(("activity_id", 1001))).Rows("reward_items").Length == 0 && JsonSerializer.Serialize(economy.Bag()) == assets, "Repeated sign-in reward requests are idempotent");
            now = now.AddSeconds(1);
            var dayTwo = First("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 1001))).Child("activity_data");
            check(dayTwo.Rows("signin_datas").Count(d => d.Flag("is_signed_in")) == 2, "Sign-in attendance resets at the explicit UTC+7 midnight instead of UTC midnight");
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM"); economy.Grant(11051008, 1, "fixture:signin-duplicate", gm);
            var awakening = content.Characters[content.Items[11051008].Numbers("Param").Single()].I("Awaken_Item_Id"); before = economy.OwnedQuantity(awakening);
            check(First("CS_SIGNIN_ACTIVITY_REWARD", Of(("activity_id", 1001))).I("result") == 0 && economy.OwnedQuantity(awakening) == before + 1, "Owned character sign-in reward uses the explicitly local one-awakening-item conversion");
            now = now.AddDays(3);
            check(First("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 1001))).Child("activity_data").Rows("signin_datas").Count(d => d.Flag("is_signed_in")) == 3, "Missing calendar dates do not fabricate attendance catch-up");
            now = now.AddDays(-1);
            check(First("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 1001))).Child("activity_data").Rows("signin_datas").Count(d => d.Flag("is_signed_in")) == 3, "Clock rollback cannot accrue another attendance day");
            check(JsonSerializer.Serialize(db.Query("SELECT * FROM offline_quest ORDER BY type,task")) == story, "City Events claims leave story progression unchanged");
            var abyss = new AbyssAgenda(catalog, content, () => DateTimeOffset.Parse("2026-12-15T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
            var agenda = catalog.Decode(abyss.Handle("CS_REQ_ABYSS_INFO", new())!.Single());
            var definitions = agenda.Child("abyss_data").Rows("abyss_list");
            check(agenda.I("result") == 0 && definitions.Length == 3 && definitions.Sum(a => a.Rows("layer_list").Length) == 24 && agenda.Rows("active_abyss_list").Select(a => a.I("abyss_id")).SequenceEqual(new long[] { 1000, 2000 }), "Agenda supplies native non-null Abyss state with all 24 authored layers and locally interpreted active windows");
            check(definitions.All(a => a.I("star_total") == 0 && a.I("star_awarded") == 0 && a.Rows("layer_list").All(l => !l.Flag("is_passed") && l.I("star") == 0 && l.Rows("room_list").Length == 0)), "Abyss preview never invents wins, room times, stars or reward claims");
            check(abyss.Handle("CS_REQ_ABYSS_ENTER", Of(("abyss_id", 1000), ("layer", 1), ("room", 1))) == null, "Unimplemented Abyss combat entry retains the explicit unavailable fallback");
            Envelope Call(string command, Message request) { var id = catalog.Ids[command]; return new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), request)); }
            app.Process(Call("CS_ACCOUNT_LOGIN", new()));
            check(catalog.Decode(app.Process(Call("CS_REQ_ABYSS_INFO", new()))![0]).I("result") == 0 && catalog.Decode(app.Process(Call("CS_ACTIVITY_LIST_REQ", new()))![0]).Child("activity_list").Rows("activity_infos").Length == 15, "Real application dispatch reaches Agenda and City Events handlers before empty startup contracts");
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, db, content, role); var events = new CityActivities(catalog, db, content, economy, role, () => now);
            var state = catalog.Decode(events.Handle("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 1001)))![0]).Child("activity_data");
            check(state.Rows("signin_datas").Count(d => d.Flag("has_claimed")) == 2 && state.Rows("signin_datas").Count(d => d.Flag("is_signed_in")) == 3, "Sign-in attendance and separate reward receipts survive database reopen");
            now = now.AddDays(10);
            for (var day = 4; day <= 7; day++) { events.Handle("CS_SIGNIN_ACTIVITY_DATA", Of(("activity_id", 1001))); if (day < 7) now = now.AddDays(1); }
            var tickets = economy.Stack(21100001);
            db.Execute("INSERT INTO offline_inventory VALUES($p0,21100001,$p1) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, content.Items[21100001].I("HoldLimit"));
            var before = JsonSerializer.Serialize(economy.Bag()); var claims = db.Query("SELECT * FROM qy_unlock WHERE kind='signin_1001'").Length;
            var failed = catalog.Decode(events.Handle("CS_SIGNIN_ACTIVITY_REWARD", Of(("activity_id", 1001)))![0]);
            check(failed.I("result") != 0 && before == JsonSerializer.Serialize(economy.Bag()) && db.Query("SELECT * FROM qy_unlock WHERE kind='signin_1001'").Length == claims && db.Query("SELECT * FROM qy_vehicle").Length == 0, "A later ticket-cap failure rolls back accumulated sign-in assets, vehicle ownership and receipts");
            db.Execute("UPDATE offline_inventory SET count=$p0 WHERE role=$p1 AND item=21100001", tickets, role);
            var claimed = catalog.Decode(events.Handle("CS_SIGNIN_ACTIVITY_REWARD", Of(("activity_id", 1001)))![0]);
            check(claimed.I("result") == 0 && claimed.I("day") == 7 && economy.OwnedQuantity(22300002) == 1 && db.Query("SELECT * FROM qy_vehicle").Length == 1, "Accumulated sign-in now grants the authored day-seven vehicle skin and records all seven receipts");
            check(catalog.Decode(events.Handle("CS_SIGNIN_ACTIVITY_REWARD", Of(("activity_id", 1001)))![0]).Rows("reward_items").Length == 0 && db.Query("SELECT * FROM qy_vehicle").Length == 1, "Retried day-seven sign-in cannot duplicate the mount instance");
        }
        var rulesPath = Path.Combine(data, "gacha-private-defaults.json"); var local = new Content(data, rulesPath);
        check(local.Gacha.Pools.Count == 7 && local.Gacha.Pools.Values.All(p => p.Currencies.SequenceEqual(new long[] { 21100002 }) && p.SingleCost == 1 && p.TenCost == 10 && p.SsrPity == 80 && p.SrPity == 10), "User-authorized local Revelation profile validates all seven client-declared banners with explicit costs and guarantees");
        foreach (var pool in local.Gacha.Pools.Values)
        {
            var total = pool.Rewards.Sum(r => (long)r.Weight);
            check(pool.Rewards.Where(r => r.Tier == "ssr").Sum(r => (long)r.Weight) * 100 == total && pool.Rewards.Where(r => r.Tier == "sr").Sum(r => (long)r.Weight) * 100 == total * 9 && pool.Rewards.Where(r => r.Tier == "r").Sum(r => (long)r.Weight) * 100 == total * 90, "Local banner " + pool.Id + " integer weights represent exact 1/9/90 base percentages");
        }
        var options = ServerOptions.Parse(["--data", data]);
        check(options.GachaRules == rulesPath && ServerOptions.Parse(["--data", data, "--no-gacha"]).GachaRules == null, "Normal startup selects the distributed labelled local profile and supports an explicit disable switch");
        using (var db = new ProfileStore(Path.Combine(temp, "local-revelation.sqlite3"), Path.Combine(data, "schema.sql")))
        {
            _ = new GameApplication(catalog, db, local, 92, 32014); var economy = new Economy(catalog, db, local, role);
            var gacha = new Gacha(catalog, db, local, economy, role, clock: () => now, random: _ => 0);
            var list = catalog.Decode(gacha.Handle("CS_Get_Pool_Info_Req", new())!.Single());
            check(list.Rows("pool_info").Length == 7 && list.Rows("pool_info").All(p => p.I("ret") == 0 && p.I("single_cost") == 1 && p.I("mult_cost") == 10), "Revelation returns seven usable native pool descriptions with the configured ticket costs");
            check(catalog.Decode(gacha.Handle("CS_Do_Gacha_Req", Of(("pool_id", 1001), ("is_mult", true), ("action_id", 200)))!.Last()).I("result") != 0 && db.Query("SELECT * FROM qy_gacha_draw").Length == 0, "Local Revelation cannot draw without enough tickets");
            economy.Grant(21100002, 200, "fixture:local-revelation", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM"));
            foreach (var pool in local.Gacha.Pools.Values.OrderBy(p => p.Id))
            {
                var request = Of(("pool_id", pool.Id), ("is_mult", true), ("action_id", pool.Id)); var before = economy.Stack(21100002);
                var result = gacha.Handle("CS_Do_Gacha_Req", request)!;
                var awards = catalog.Decode(result.Single(r => r.Command == catalog.Ids["SC_PRECIOUS_AWARD_SHOW_NTF"]));
                check(catalog.Decode(result.Last()).I("result") == 0 && awards.Rows("items").Length == 10 && economy.Stack(21100002) == before - 10, "Local banner " + pool.Id + " grants ten native award results and spends exactly ten tickets");
                var quantity = economy.Stack(21100002); var rows = db.Query("SELECT * FROM qy_gacha_draw").Length;
                check(catalog.Decode(gacha.Handle("CS_Do_Gacha_Req", request)!.Last()).I("result") == 0 && quantity - 10 == economy.Stack(21100002) && rows + 10 == db.Query("SELECT * FROM qy_gacha_draw").Length, "Local banner " + pool.Id + " accepts separate paid draws sharing a native analytics action ID");
            }
            check(economy.GachaRulesDescription().Contains("not official probabilities", StringComparison.Ordinal) && economy.GachaRulesDescription().Contains("SSR 1%", StringComparison.Ordinal), "Bot describes the actual configured local odds without claiming official rates");
        }
    }
}
