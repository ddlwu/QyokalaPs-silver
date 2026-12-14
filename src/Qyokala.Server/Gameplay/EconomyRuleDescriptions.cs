using System.Globalization;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    public string GachaRulesDescription()
    {
        if (content.Gacha.Pools.Count == 0) return "Revelation is disabled. No operator rule profile is active.";
        var lines = content.Gacha.Pools.Values.OrderBy(p => p.Id).Select(p =>
        {
            var total = p.Rewards.Sum(r => (long)r.Weight);
            string Rate(string tier) => (100m * p.Rewards.Where(r => r.Tier == tier).Sum(r => (long)r.Weight) / total).ToString("0.##", CultureInfo.InvariantCulture);
            return $"{p.Id}: SSR {Rate("ssr")}%, SR {Rate("sr")}%, R {Rate("r")}%; pity {p.SsrPity}/{p.SrPity}; cost {p.SingleCost}/{p.TenCost}.";
        });
        return "PRIVATE-SERVER LOCAL RULES, not official probabilities. Base weights below exclude guarantees. Costs are in each banner's displayed item currency.\n" + string.Join('\n', lines);
    }
}
