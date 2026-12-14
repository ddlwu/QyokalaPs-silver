using System.Globalization;
using System.Security.Cryptography;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class Gacha(Catalog catalog, ProfileStore db, Content content, Economy economy, long role,
    GachaContent? configured = null, Func<DateTimeOffset>? clock = null, Func<int, int>? random = null, Action<string, Message>? diagnostic = null)
{
    private GachaContent Rules => configured ?? content.Gacha;
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    private int Invalid => catalog.Code("ENM_TEXT_PARAM_NOT_VALID");
    private int Unavailable => catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private Message State(long pool) => db.Query("SELECT * FROM qy_gacha_state WHERE role=$p0 AND pool=$p1", role, pool).FirstOrDefault() ?? new();
    private static GachaCounters Counters(Message state) => new(state.I("total"), checked((int)state.I("ssr")), checked((int)state.I("sr")), checked((int)state.I("featured")));
    private string Day(GachaPool pool, DateTimeOffset? instant = null) => (instant ?? Now).ToOffset(TimeSpan.FromMinutes(pool.ResetOffsetMinutes)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
    private bool Open(GachaPool pool, DateTimeOffset? instant = null)
    {
        var seconds = (instant ?? Now).ToUnixTimeSeconds(); return seconds >= pool.Start && (pool.End == 0 || seconds < pool.End);
    }
    private Message PoolInfo(long id)
    {
        if (!Rules.Pools.TryGetValue(id, out var pool)) return Of(("ret", Unavailable), ("pool_id", id));
        var state = State(id);
        var featured = pool.FeaturedPity == 0 ? 0 : Math.Max(0, checked((pool.FeaturedPity - state.I("featured") + 1) * pool.SsrPity - state.I("ssr")));
        return Of(("ret", Open(pool) ? 0 : Unavailable), ("pool_id", id), ("activity_id", pool.Activity), ("currency_id", pool.Currencies), ("single_cost", pool.SingleCost), ("mult_cost", pool.TenCost),
            ("start_time", pool.Start), ("end_time", pool.End), ("daily_draw_limit", pool.DailyLimit), ("max_draw_count", pool.MaximumDraws), ("ssr_trigger_left_draw", pool.SsrPity == 0 ? 0 : Math.Max(0, pool.SsrPity - state.I("ssr"))),
            ("ssrup_trigger_left_draw", featured), ("accumulate_draw_count", state.I("total")), ("take_rebate_max_draws", state.I("rebate")), ("take_self_select_draws", pool.SelfSelectDraws), ("is_take_self_select_reward", state.Flag("self_claimed")), ("self_select_item_list", pool.SelfSelectItems));
    }
    private void EnsureState(GachaPool pool, string? day = null)
        => db.Execute("INSERT OR IGNORE INTO qy_gacha_state(role,pool,total,ssr,sr,featured,day,daily) VALUES($p0,$p1,0,0,0,0,$p2,0)", role, pool.Id, day ?? Day(pool));
    private Message Award(GachaReward reward, List<Envelope> changes, string source, string reason = "ENM_ITEM_CHANGE_GACHA_REWARD")
    {
        var definition = content.Items[reward.Item]; var use = definition.I("UseType"); var first = economy.OwnedQuantity(reward.Item) == 0;
        var unique = use == content.Economy.UseEffects.I("AddCharacter") || use == content.Economy.UseEffects.I("AddCharacterSkin") || content.Collectibles.CosmeticEffects.ContainsKey(use);
        var converted = !first && unique ? reward.Duplicate : [];
        if (!first && unique && converted.Length == 0) throw new ArgumentException("Verified duplicate conversion is unavailable.");
        changes.AddRange(converted.Length == 0 ? economy.Grant(reward.Item, 1, source, catalog.Enum("EnmItemReason", reason))
            : economy.Exchange([], converted, source, catalog.Enum("EnmItemReason", reason)));
        var extras = first && use == content.Economy.UseEffects.I("AddCharacter") ? content.Characters[definition.Numbers("Param").Single()].Numbers("UnlockGainItems") : [];
        var repeats = converted.Select(r => Of(("item_id", r.Item), ("count", r.Count))).ToArray();
        var additional = extras.Select(id => Of(("item_id", id), ("count", 1))).ToArray();
        return Of(("item_id", reward.Item), ("is_new", first), ("repeat_convert", repeats), ("extra_items", additional));
    }
    public Message History(int count = 100)
        => Of(("records", db.Query("SELECT sequence,pool,item,tier,is_new,created FROM qy_gacha_draw WHERE role=$p0 ORDER BY sequence DESC LIMIT $p1", role, Math.Clamp(count, 1, 500))));
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name == "CS_Get_Pool_Info_Req")
        {
            var requested = request.Numbers("pool_id"); var declared = content.Systems.Index("c_gachatable");
            if (requested.Length > 64 || requested.Distinct().Count() != requested.Length || requested.Any(id => !declared.ContainsKey(id))) return [R("SC_Get_Pool_Info_Ack", ("result", Invalid))];
            var ids = requested.Length == 0 ? declared.Keys.Order().ToArray() : requested;
            if (Rules.Pools.Count == 0) diagnostic?.Invoke("GACHA_RULES_UNAVAILABLE", Of(("pool_ids", ids), ("reason", "Installed server-side rates/drop groups are absent; no probabilities have been guessed")));
            var state = db.Query("SELECT COALESCE(SUM(total),0) AS total,COALESCE(SUM(mults),0) AS mults FROM qy_gacha_state WHERE role=$p0", role).Single();
            return [R("SC_Get_Pool_Info_Ack", ("result", 0), ("pool_info", ids.Select(PoolInfo).ToArray()), ("is_first_gacha", state.I("total") == 0), ("is_first_mult", state.I("mults") == 0))];
        }
        if (name == "CS_Do_Gacha_Req") return Draw(request);
        if (name is "CS_GACHA_REBATE_CLAIM_REQ" or "CS_GACHA_SELF_SELECT_CLAIM_REQ") return Claim(name, request);
        return null;
    }
    private List<Envelope> Draw(Message request)
    {
        var id = request.I("pool_id"); var count = request.Flag("is_mult") ? 10 : 1;
        var action = request.U("action_id").ToString(CultureInfo.InvariantCulture);
        if (!Rules.Pools.TryGetValue(id, out var pool)) return [R("SC_Gacha_Result", ("result", Unavailable))];
        var instant = Now; var today = Day(pool, instant);
        if (!Open(pool, instant)) return [R("SC_Gacha_Result", ("result", catalog.Code("ENM_TEXT_GACHA_TIME_ERR")))];
        if (action != "0")
        {
            var receipt = db.Query("SELECT pool,multi,precious,cost FROM qy_gacha_receipt WHERE role=$p0 AND action=$p1", role, action).FirstOrDefault();
            if (receipt != null)
            {
                if (receipt.I("pool") != id || receipt.Flag("multi") != request.Flag("is_mult")) return [R("SC_Gacha_Result", ("result", Invalid))];
                if (receipt.Bytes("precious").Length > Wire.MaxBytes || receipt.Bytes("cost").Length > Wire.MaxBytes) throw new ProtocolException("Stored gacha receipt exceeds bound");
                var costs = catalog.Decode("msg.SC_Do_Gacha_Result", receipt.Bytes("cost")).Rows("cost");
                return [new(new() { [1] = 1, [2] = (ulong)catalog.Ids["SC_PRECIOUS_AWARD_SHOW_NTF"] }, receipt.Bytes("precious")), R("SC_Gacha_Result", ("result", 0), ("cost", costs), ("pool_info", new[] { PoolInfo(id) }))];
            }
            if (db.Query("SELECT COUNT(*) AS n FROM qy_gacha_receipt WHERE role=$p0", role).Single().I("n") >= 100_000) return [R("SC_Gacha_Result", ("result", Unavailable))];
        }
        List<Envelope> changes = []; List<Message> awards = []; List<(long Item, long Count)> costsPaid = [];
        var source = "gacha:" + id; var cost = count == 10 ? pool.TenCost : pool.SingleCost;
        var failed = catalog.Code("ENM_TEXT_GACHA_DROP_ERR");
        try
        {
            db.Atomic(() =>
            {
                EnsureState(pool, today); var state = State(id); var daily = state.Text("day") == today ? state.I("daily") : 0;
                if (pool.DailyLimit > 0 && count > pool.DailyLimit - daily || pool.MaximumDraws > 0 && count > pool.MaximumDraws - state.I("total") || count > uint.MaxValue - state.I("total"))
                { failed = catalog.Code("ENM_TEXT_GACHA_DAILY_LIMIT"); throw new ArgumentException("Gacha draw limit reached."); }
                long remaining = cost; HashSet<string> currencies = [];
                foreach (var item in pool.Currencies)
                {
                    var unit = content.Economy.CurrencyItems.TryGetValue(item, out var money) ? "money:" + money : "item:" + item;
                    if (!currencies.Add(unit)) continue;
                    var amount = Math.Min(remaining, economy.OwnedQuantity(item)); if (amount > 0) costsPaid.Add((item, amount)); remaining -= amount;
                    if (remaining == 0) break;
                }
                if (remaining != 0) { failed = catalog.Code("ENM_TEXT_GACHA_COST_ERR"); throw new ArgumentException("Gacha currency is insufficient."); }
                changes.AddRange(economy.Exchange(costsPaid.ToArray(), [], source, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_COST")));
                var counters = Counters(state);
                for (var n = 0; n < count; n++)
                {
                    var roll = GachaSampler.Roll(pool, counters, random ?? RandomNumberGenerator.GetInt32); counters = roll.Next;
                    var award = Award(roll.Reward, changes, source); awards.Add(award);
                    db.Execute("INSERT INTO qy_gacha_draw(role,pool,item,tier,is_new,created) VALUES($p0,$p1,$p2,$p3,$p4,$p5)", role, id, roll.Reward.Item, roll.Reward.Tier, award.Flag("is_new") ? 1 : 0, instant.ToUnixTimeSeconds());
                }
                db.Execute("UPDATE qy_gacha_state SET total=$p0,ssr=$p1,sr=$p2,featured=$p3,day=$p4,daily=$p5,mults=mults+$p6 WHERE role=$p7 AND pool=$p8", counters.Total, counters.SsrMisses, counters.SrMisses, counters.FeaturedMisses, today, daily + count, count == 10 ? 1 : 0, role, id);
                var precious = R("SC_PRECIOUS_AWARD_SHOW_NTF", ("source", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_REWARD")), ("items", awards.ToArray()));
                var paid = R("SC_Gacha_Result", ("result", 0), ("cost", costsPaid.Select(c => Of(("item_id", c.Item), ("count", c.Count))).ToArray()), ("pool_info", new[] { PoolInfo(id) }));
                if (action != "0") db.Execute("INSERT INTO qy_gacha_receipt VALUES($p0,$p1,$p2,$p3,$p4,$p5)", role, action, id, count == 10 ? 1 : 0, precious.Body, paid.Body);
                changes.Add(precious); changes.Add(paid);
                if (changes.Any(c => c.Body.Length > Wire.MaxBytes)) throw new ProtocolException("Gacha notification exceeds the transport bound");
            });
            diagnostic?.Invoke("GACHA_DRAW_COMPLETED", Of(("pool_id", id), ("draws", count), ("total", State(id).I("total")), ("evidence", pool.Evidence)));
            return changes;
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [R("SC_Gacha_Result", ("result", failed))]; }
    }
    private List<Envelope> Claim(string name, Message request)
    {
        var id = request.I("pool_id"); var self = name == "CS_GACHA_SELF_SELECT_CLAIM_REQ";
        var response = self ? "SC_GACHA_SELF_SELECT_CLAIM_RSP" : "SC_GACHA_REBATE_CLAIM_RSP";
        if (!Rules.Pools.TryGetValue(id, out var pool)) return [R(response, ("result", Unavailable))];
        List<Envelope> changes = [];
        try
        {
            db.Atomic(() =>
            {
                EnsureState(pool); var state = State(id);
                if (self)
                {
                    var item = request.I("selected_item_id");
                    if (pool.SelfSelectDraws <= 0 || state.I("total") < pool.SelfSelectDraws || !pool.SelfSelectItems.Contains(item)) throw new ArgumentException("Self-selection not available.");
                    if (state.Flag("self_claimed")) return;
                    Award(pool.Rewards.Single(r => r.Item == item), changes, "gacha:self-select:" + id, "ENM_ITEM_CHANGE_GACHA_SELF_SELECT_REWARD");
                    db.Execute("UPDATE qy_gacha_state SET self_claimed=1 WHERE role=$p0 AND pool=$p1", role, id);
                }
                else
                {
                    var maximum = request.I("count_trigger");
                    if (!pool.Rebates.Any(r => r.Draws == maximum) || maximum > state.I("total")) throw new ArgumentException("Rebate threshold not reached.");
                    foreach (var rebate in pool.Rebates.Where(r => r.Draws > state.I("rebate") && r.Draws <= maximum).OrderBy(r => r.Draws))
                        changes.AddRange(economy.Exchange([], rebate.Rewards, "gacha:rebate:" + id + ":" + rebate.Draws, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_REBATE_REWARD")));
                    db.Execute("UPDATE qy_gacha_state SET rebate=MAX(rebate,$p0) WHERE role=$p1 AND pool=$p2", maximum, role, id);
                }
            });
            return [R(response, ("result", 0)), .. changes];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [R(response, ("result", Invalid))]; }
    }
}
