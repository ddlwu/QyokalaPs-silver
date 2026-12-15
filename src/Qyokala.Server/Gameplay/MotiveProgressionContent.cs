using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed record MotiveLevelPlan(long Level, long Exp, long Money, long Excess);

public sealed class MotiveProgressionContent
{
    public Dictionary<string, long> Constants { get; }
    public Dictionary<(long Rare, long Level), Message> Costs { get; }
    public Dictionary<long, long> Caps { get; }
    public Dictionary<long, long> ExpItems { get; }
    public Dictionary<(long Id, long Level, long Break, long Refine), Message[]> AttributeProfiles { get; }
    public Dictionary<(long Template, long Break), Message> BreakCosts { get; }
    public Dictionary<long, long> BreakCaps { get; }
    public Dictionary<long, long> BreakWorldLevels { get; }
    public Dictionary<long, long> RefineCaps { get; }
    private readonly Dictionary<long, long> motiveBreakCaps;
    public Dictionary<long, long> BaseRecycleExp { get; }
    public long SouvenirType { get; }
    public long CurrencyItem { get; }

    public MotiveProgressionContent(string directory, EconomyContent economy, Dictionary<long, Message> items, OwnedAttributeContent owned)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "motive_progression_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "motive_progression.json", manifest, "motive_progression_sha256", 16 * 1024 * 1024));
        if (!string.Equals(data.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Motive progression build differs");
        var tables = data.Child("tables");
        Constants = tables.Rows("p_motiveconstconfig").ToDictionary(r => r.Text("Key"), r => long.Parse(r.Text("Value"), NumberStyles.None, CultureInfo.InvariantCulture));
        if (Constants.Count != 16 || Constants["LevelMin"] != 1 || Constants["BreakLevelMin"] != 0 || Constants["RefineMin"] != 1 || Constants["CostCountMax"] is < 1 or > 128 || Constants["ExpRecycleRate"] is < 0 or > 10000)
            throw new ProtocolException("Motive progression constants differ");
        Costs = tables.Rows("p_motivelevelcosttable").ToDictionary(r => (r.I("Rare"), r.I("Level")));
        var levels = tables.Rows("p_motiveleveltemplatetable");
        if (levels.Length is < 1 or > 1024 || levels.Any(r => r.I("Level") is < 1 or > 1000 || r.I("BreakLevel") is < 0 or > 32) || levels.Select(r => (r.I("Level"), r.I("BreakLevel"))).Distinct().Count() != levels.Length || Costs.Count is < 1 or > 4096 || Costs.Values.Any(r => r.I("MaxExp") is < 0 or > uint.MaxValue || r.I("Money") is < 0 or > uint.MaxValue))
            throw new ProtocolException("Motive progression table bounds differ");
        Caps = levels.GroupBy(r => r.I("BreakLevel")).ToDictionary(g => g.Key, g => g.Max(r => r.I("Level")));
        BreakCosts = tables.Rows("p_motivebreaktemplatetable").ToDictionary(r => (r.I("TemplateID"), r.I("BreakLevel")));
        BreakCaps = BreakCosts.Keys.GroupBy(k => k.Template).ToDictionary(g => g.Key, g => g.Max(k => k.Break));
        BreakWorldLevels = tables.Rows("p_motivebreaklimittable").ToDictionary(r => r.I("BreakLevel"), r => r.I("NeedWorldLevel"));
        var refineRows = tables.Rows("p_motiverefinetemplatetable");
        var refineLevels = refineRows.GroupBy(r => r.I("TemplateID")).ToDictionary(g => g.Key, g => g.Select(r => r.I("RefineLevel")).Order().ToArray());
        if (BreakCosts.Count is < 1 or > 4096 || BreakCosts.Values.Any(r => r.Numbers("CostItemID").Length != r.Numbers("CostItemCount").Length || r.Numbers("CostItemID").Length > 64 || r.Numbers("CostItemID").Any(id => !items.ContainsKey(id)) || r.Numbers("CostItemCount").Any(n => n is < 1 or > uint.MaxValue) || r.I("CostCurrency") is < 0 or > uint.MaxValue) ||
            refineLevels.Any(p => p.Value.Length is < 1 or > 10 || !p.Value.SequenceEqual(Enumerable.Range(1, p.Value.Length).Select(n => (long)n)))) throw new ProtocolException("Motive break/refine tables are malformed");
        RefineCaps = economy.Motives.Values.ToDictionary(m => m.I("ID"), m => (long)refineLevels[m.I("RefineTemplateID")].Length);
        motiveBreakCaps = economy.Motives.Values.ToDictionary(m => m.I("ID"), m => BreakCaps[m.I("BreakTemplateID")]);
        ExpItems = Enumerable.Range(1, 4).Select(n => Constants["LevelUpItemID" + n]).ToDictionary(id => id, id => items[id].Numbers("Param").Single());
        if (ExpItems.Values.Any(v => v is < 1 or > uint.MaxValue) || ExpItems.Values.Distinct().Count() != ExpItems.Count || ExpItems.Keys.Any(id => items[id].Flag("ExpireTimeType") || items[id].I("TimeLimitType") != 0))
            throw new ProtocolException("Motive experience items are invalid");
        CurrencyItem = economy.Money[Constants["LevelUpCurrencyID"]].I("ItemID");
        var rarity = data.Child("enums").Child("ItemRare"); SouvenirType = data.Child("enums").Child("MotiveType").I("Souvenir");
        BaseRecycleExp = new() { [rarity.I("Gold")] = Constants["SSRExp"], [rarity.I("Purple")] = Constants["SRExp"], [rarity.I("Blue")] = Constants["RExp"] };
        if (SouvenirType <= 0 || BaseRecycleExp.Any(p => p.Key <= 0 || p.Value is < 1 or > uint.MaxValue)) throw new ProtocolException("Motive rarity/type metadata is invalid");
        AttributeProfiles = data.Rows("attribute_profiles").ToDictionary(r => (r.I("id"), r.I("level"), r.I("break_level"), r.I("refine")), r =>
        {
            var rows = r.Rows("attributes"); owned.ValidateProfile(rows);
            return rows;
        });
        var levelKeys = levels.Select(l => (l.I("Level"), l.I("BreakLevel"))).ToHashSet();
        if (AttributeProfiles.Count != RefineCaps.Values.Sum() * levels.Length || AttributeProfiles.Keys.Any(k => !RefineCaps.TryGetValue(k.Id, out var cap) || k.Refine < 1 || k.Refine > cap || !levelKeys.Contains((k.Level, k.Break))))
            throw new ProtocolException("Motive attribute profiles are incomplete");
        foreach (var id in economy.Motives.Keys)
        {
            if (!items.TryGetValue(id, out var item) || item.I("UseType") != economy.UseEffects.I("AddMotive") || !item.Numbers("Param").SequenceEqual([id]) || !SameProfile(AttributeProfiles[(id, 1, 0, 1)], owned.Motives[id]) || !BreakCaps.ContainsKey(economy.Motives[id].I("BreakTemplateID")))
                throw new ProtocolException("Motive item/base attribute references differ");
            foreach (var (br, cap) in Caps)
                for (var level = 1L; level < cap; level++)
                    if (!Costs.TryGetValue((economy.Motives[id].I("Rare"), level), out var cost) || cost.I("MaxExp") <= 0) throw new ProtocolException("Motive level costs are incomplete");
        }
    }
    private static bool SameProfile(Message[] left, Message[] right) => left.Length == right.Length && left.OrderBy(r => r.I("attrib_type")).Zip(right.OrderBy(r => r.I("attrib_type"))).All(p => new[] { "attrib_type", "total_base", "total_add", "total_multi" }.All(k => p.First.I(k) == p.Second.I(k)));
    public Message[]? Profile(long id, long level, long breakLevel, long refine) => AttributeProfiles.GetValueOrDefault((id, level, breakLevel, refine));
    public bool ValidState(long id, long rare, Message state) => motiveBreakCaps.TryGetValue(id, out var maximum) && state.I("break_level") <= maximum && Profile(id, state.I("level"), state.I("break_level"), state.I("refine")) != null && state.I("exp") >= 0 &&
        (state.I("level") == Caps[state.I("break_level")] ? state.I("exp") == 0 : Costs.TryGetValue((rare, state.I("level")), out var cost) && state.I("exp") < cost.I("MaxExp"));

    public MotiveLevelPlan Plan(long rare, long level, long exp, long breakLevel, long addedExp)
    {
        if (!Caps.TryGetValue(breakLevel, out var cap) || level < 1 || level >= cap || exp < 0 || addedExp <= 0 || !Costs.TryGetValue((rare, level), out var initial) || exp >= initial.I("MaxExp")) throw new ArgumentException("Motive experience state is invalid or already capped.");
        var remaining = checked(exp + addedExp); long money = 0;
        while (level < cap)
        {
            var cost = Costs[(rare, level)]; if (remaining < cost.I("MaxExp")) break;
            remaining -= cost.I("MaxExp"); money = checked(money + cost.I("Money")); level++;
        }
        return new(level, level == cap ? 0 : remaining, money, level == cap ? remaining : 0);
    }
    public long RecycleExperience(long rare, long level)
    {
        if (!BaseRecycleExp.TryGetValue(rare, out var basis) || level is < 1 or > 1000) throw new ArgumentException("Motive recycle rarity/level is unavailable.");
        long exp = 0;
        for (var n = 1L; n < level; n++) exp = checked(exp + Costs[(rare, n)].I("MaxExp"));
        return checked(basis + exp * Constants["ExpRecycleRate"] / 10000);
    }
    // This quantization follows the bundled client test adapter, not an observed official server refund.
    public (long Item, long Count)[] RecycleItems(long excess)
    {
        if (excess < 0) throw new ArgumentException("Negative Motive overflow experience.");
        var exp = checked(excess * Constants["ExpRecycleRate"]); var sorted = ExpItems.OrderBy(p => p.Value).ToArray();
        if (exp <= checked(sorted[0].Value * 10000)) return [];
        List<(long Item, long Count)> result = [];
        for (var n = sorted.Length - 1; n >= 0 && exp > 0; n--)
        {
            var unit = checked(sorted[n].Value * 10000); var count = n == 0 ? checked(exp + unit - 1) / unit : exp / unit;
            if (count == 0) continue;
            result.Add((sorted[n].Key, count)); exp = checked(exp - count * unit);
        }
        return result.ToArray();
    }
    // Decomposition denomination rounding is also a documented local client-test-adapter policy.
    public (long Item, long Count)[] DecomposeItems(long exp)
    {
        if (exp <= 0) throw new ArgumentException("Motive decomposition has no experience value.");
        List<(long Item, long Count)> result = []; var sorted = ExpItems.OrderBy(p => p.Value).ToArray();
        for (var n = sorted.Length - 1; n >= 0 && exp > 0; n--)
        {
            var unit = sorted[n].Value; var count = n == 0 ? checked(exp + unit - 1) / unit : exp / unit;
            if (count > 0) { result.Add((sorted[n].Key, count)); exp = checked(exp - count * unit); }
        }
        return result.ToArray();
    }
}
