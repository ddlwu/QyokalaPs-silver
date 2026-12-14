using Qyokala.Server.Protocol;
using System.Security.Cryptography;

namespace Qyokala.Server.Gameplay;

public sealed record GachaReward(long Item, int Weight, string Tier, bool Featured, (long Item, long Count)[] Duplicate);
public sealed record GachaRebate(long Draws, (long Item, long Count)[] Rewards);
public sealed record GachaPool(long Id, long Activity, long[] Currencies, int SingleCost, int TenCost, int SsrPity, int SrPity, int FeaturedPity,
    long Start, long End, int DailyLimit, int ResetOffsetMinutes, long MaximumDraws, GachaReward[] Rewards, GachaRebate[] Rebates, long SelfSelectDraws, long[] SelfSelectItems, string Evidence);
public sealed class GachaContent
{
    public Dictionary<long, GachaPool> Pools { get; }
    public string? RulesSha256 { get; }
    public GachaContent(Content content, IEnumerable<GachaPool>? supplied = null, string? rulesPath = null)
    {
        Message[]? configured = null;
        if (rulesPath != null)
        {
            if (supplied != null) throw new ArgumentException("Supply one gacha rule source.");
            var info = new FileInfo(rulesPath);
            if (info.Length is < 1 or > 1024 * 1024) throw new ProtocolException("Gacha rule file exceeds bound");
            var bytes = File.ReadAllBytes(info.FullName); var document = Message.Json(bytes);
            if (document.Text("client_sha256") != Catalog.ClientSha256 || document.Text("scope") != "operator-configured") throw new ProtocolException("Gacha rule identity/scope differs");
            configured = document.Rows("pools"); RulesSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
        GachaPool Parse(Message m)
        {
            foreach (var field in new[] { "id", "activity", "currencies", "single_cost", "ten_cost", "ssr_pity", "sr_pity", "featured_pity", "start", "end", "daily_limit", "reset_offset_minutes", "maximum_draws", "rewards", "rebates", "self_select_draws", "self_select_items", "evidence" })
                if (!m.ContainsKey(field)) throw new ProtocolException("Gacha rule must explicitly declare: " + field);
            (long Item, long Count)[] Items(string field, Message row) => row.Rows(field).Select(r => (r.I("item"), r.I("count"))).ToArray();
            int Number(string field) => checked((int)m.I(field));
            return new(m.I("id"), m.I("activity"), m.Numbers("currencies"), Number("single_cost"), Number("ten_cost"), Number("ssr_pity"), Number("sr_pity"), Number("featured_pity"),
                m.I("start"), m.I("end"), Number("daily_limit"), Number("reset_offset_minutes"), m.I("maximum_draws"),
                m.Rows("rewards").Select(r => new GachaReward(r.I("item"), checked((int)r.I("weight")), r.Text("tier"), r.Flag("featured"), Items("duplicate", r))).ToArray(),
                m.Rows("rebates").Select(r => new GachaRebate(r.I("draws"), Items("rewards", r))).ToArray(), m.I("self_select_draws"), m.Numbers("self_select_items"), m.Text("evidence"));
        }
        GachaPool[] pools;
        try { pools = (supplied ?? (configured ?? content.Systems.Tables.Rows("qyokala_gacha_rules")).Select(Parse)).ToArray(); }
        catch (Exception e) when (e is InvalidCastException or OverflowException or FormatException) { throw new ProtocolException("Gacha rule field has an invalid type or numeric range"); }
        if (pools.Length > 64 || pools.Select(p => p.Id).Distinct().Count() != pools.Length) throw new ProtocolException("Gacha pool count/identity exceeds bounds");
        var ui = content.Systems.Index("c_gachatable");
        foreach (var pool in pools)
        {
            if (!ui.ContainsKey(pool.Id) || pool.Evidence.Length is < 1 or > 1024 || pool.Currencies.Length is < 1 or > 8 || pool.Currencies.Distinct().Count() != pool.Currencies.Length || pool.Currencies.Any(id => !content.Items.ContainsKey(id)) ||
                pool.SingleCost is < 1 or > 1_000_000 || pool.TenCost is < 1 or > 1_000_000 || pool.SsrPity is < 0 or > 10_000 || pool.SrPity is < 0 or > 10_000 || pool.FeaturedPity is < 0 or > 100 ||
                pool.Start < 0 || pool.End < 0 || pool.End != 0 && pool.End <= pool.Start || pool.DailyLimit is < 0 or > 1_000_000 || pool.ResetOffsetMinutes is < -840 or > 840 || pool.MaximumDraws is < 0 or > uint.MaxValue)
                throw new ProtocolException("Gacha rule identity/cost/schedule is invalid");
            if (pool.Rewards.Length is < 1 or > 1000 || pool.Rewards.Select(r => r.Item).Distinct().Count() != pool.Rewards.Length || pool.Rewards.Any(r => r.Weight <= 0 || r.Tier is not ("r" or "sr" or "ssr") || r.Featured && r.Tier != "ssr" || !Economy.Supports(content, r.Item, out _) || r.Duplicate.Length > 64))
                throw new ProtocolException("Gacha reward rules are incomplete");
            var total = pool.Rewards.Sum(r => (long)r.Weight);
            if (total > int.MaxValue || pool.SsrPity > 0 && !pool.Rewards.Any(r => r.Tier == "ssr") || pool.SrPity > 0 && !pool.Rewards.Any(r => r.Tier is "sr" or "ssr") || pool.FeaturedPity > 0 && (pool.SsrPity == 0 || !pool.Rewards.Any(r => r.Tier == "ssr" && r.Featured)))
                throw new ProtocolException("Gacha weight or guarantee rules are invalid");
            foreach (var reward in pool.Rewards)
            {
                var declared = ui[pool.Id].Numbers(reward.Tier switch { "ssr" => "DetailSSRItems", "sr" => "DetailSRItems", _ => "DetailRItems" });
                if (!declared.Contains(reward.Item)) throw new ProtocolException("Gacha reward is not in this build's declared pool tier");
                ValidateItems(reward.Duplicate);
                if (content.Items[reward.Item].I("UseType") == content.Economy.UseEffects.I("AddCharacter") && reward.Duplicate.Length == 0) throw new ProtocolException("Gacha character duplicates need verified conversion rules");
            }
            if (pool.Rebates.Length > 128 || pool.Rebates.Select(r => r.Draws).Distinct().Count() != pool.Rebates.Length || pool.Rebates.Any(r => r.Draws <= 0) || pool.SelfSelectDraws < 0 || pool.SelfSelectItems.Length > 128 || pool.SelfSelectItems.Distinct().Count() != pool.SelfSelectItems.Length || pool.SelfSelectItems.Any(id => !pool.Rewards.Any(r => r.Item == id)) || pool.SelfSelectItems.Length > 0 && pool.SelfSelectDraws == 0)
                throw new ProtocolException("Gacha claim rules are invalid");
            foreach (var rebate in pool.Rebates) ValidateItems(rebate.Rewards);
        }
        Pools = pools.ToDictionary(p => p.Id);
        void ValidateItems((long Item, long Count)[] items)
        {
            if (items.Length > 128 || items.Any(i => i.Count is < 1 or > 1_000_000 || !Economy.Supports(content, i.Item, out _))) throw new ProtocolException("Gacha conversion/rebate reward is unsupported");
        }
    }
}

public sealed record GachaCounters(long Total = 0, int SsrMisses = 0, int SrMisses = 0, int FeaturedMisses = 0);
public static class GachaSampler
{
    // Weighting and guarantees are parameterized; no official rate is supplied here.
    public static (GachaReward Reward, GachaCounters Next) Roll(GachaPool pool, GachaCounters state, Func<int, int> sample)
    {
        if (state.Total is < 0 or >= uint.MaxValue || state.SsrMisses < 0 || state.SrMisses < 0 || state.FeaturedMisses < 0) throw new ProtocolException("Gacha counters are invalid");
        IEnumerable<GachaReward> candidates = pool.Rewards;
        if (pool.SsrPity > 0 && state.SsrMisses >= pool.SsrPity - 1) candidates = candidates.Where(r => r.Tier == "ssr");
        else if (pool.SrPity > 0 && state.SrMisses >= pool.SrPity - 1) candidates = candidates.Where(r => r.Tier is "sr" or "ssr");
        var rows = candidates.ToArray(); var total = checked((int)rows.Sum(r => (long)r.Weight));
        if (total <= 0) throw new ProtocolException("Gacha has no eligible weighted rewards");
        GachaReward Pick(GachaReward[] choices)
        {
            var bound = checked((int)choices.Sum(r => (long)r.Weight)); var number = sample(bound);
            if (number < 0 || number >= bound) throw new ProtocolException("Gacha sampler is outside its bound");
            foreach (var row in choices) { if (number < row.Weight) return row; number -= row.Weight; }
            throw new ProtocolException("Gacha weights did not cover the sample");
        }
        var chosen = Pick(rows);
        if (chosen.Tier == "ssr" && pool.FeaturedPity > 0 && state.FeaturedMisses >= pool.FeaturedPity) chosen = Pick(pool.Rewards.Where(r => r.Tier == "ssr" && r.Featured).ToArray());
        var next = new GachaCounters(checked(state.Total + 1), chosen.Tier == "ssr" ? 0 : checked(state.SsrMisses + 1), chosen.Tier is "ssr" or "sr" ? 0 : checked(state.SrMisses + 1), chosen.Tier == "ssr" ? chosen.Featured ? 0 : checked(state.FeaturedMisses + 1) : state.FeaturedMisses);
        return (chosen, next);
    }
}
