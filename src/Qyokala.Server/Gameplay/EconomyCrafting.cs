using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private void Spend(long item, long amount, string source, int reason, List<Envelope> changes)
    {
        Quantity(amount, uint.MaxValue);
        if (!content.Items.ContainsKey(item)) throw new ArgumentException("Unknown cost item.");
        if (Definitions.CurrencyItems.TryGetValue(item, out var type))
        {
            var before = Balance(type); if (before < amount) throw new ArgumentException("Insufficient currency.");
            SetBalance(type, before - amount); Audit(source, item, -amount, before - amount);
            changes.Add(R("SC_MONEY_UPDATE", ("result", 0), ("type", type), ("amount", before - amount))); return;
        }
        if (content.Items[item].I("UseType") == Effect("AddEquipment") || content.Items[item].I("UseType") == Effect("AddMotive")) throw new ArgumentException("Instance costs require instance identifiers.");
        var current = Stack(item); if (current < amount) throw new ArgumentException("Insufficient material.");
        db.Execute("UPDATE offline_inventory SET count=$p0 WHERE role=$p1 AND item=$p2", current - amount, role, item);
        Audit(source, item, -amount, current - amount);
        changes.Add(R("SC_ITEM_BAG_CHANGE_NTF", ("reason", reason), ("items", new[] { Of(("item_id", item), ("item_num", current - amount)) })));
    }
    private List<Envelope> Compose(Message request)
    {
        var id = request.I("recipe_id"); var times = request.I("compose_times"); var groups = request.Rows("consume_groups");
        Envelope Reply(int result) => R("SC_COMPOSE_EXECUTE", ("result", result), ("recipe_id", id), ("compose_times", times));
        if (!Definitions.Recipes.TryGetValue(id, out var recipe) || times is <= 0 or > 1000 || groups.Length > 64 ||
            !recipe.Flag("IsDefaultUnlock") && db.Query("SELECT 1 FROM qy_recipe WHERE role=$p0 AND recipe=$p1", role, id).Length == 0) return [Reply(Invalid)];
        var required = recipe.Numbers("ComposeCostID"); var costs = Definitions.Tables.Rows("p_itemcomposecosttable").ToDictionary(r => r.I("ID"));
        if (groups.Select(g => g.I("consume_id")).Distinct().Count() != groups.Length || !required.ToHashSet().SetEquals(groups.Select(g => g.I("consume_id")))) return [Reply(Invalid)];
        List<Envelope> changes = []; var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_COMPOSE");
        try
        {
            db.Atomic(() =>
            {
                foreach (var group in groups)
                {
                    var definition = costs[group.I("consume_id")]; var items = group.Rows("items");
                    if (items.Length is < 1 or > 128 || items.Select(r => r.I("item_id")).Distinct().Count() != items.Length || items.Any(r => r.I("count") <= 0 || !definition.Numbers("CostItemID").Contains(r.I("item_id"))) ||
                        items.Aggregate(0L, (sum, row) => checked(sum + row.I("count"))) != checked(definition.I("CostItemCount") * times)) throw new ArgumentException("Recipe material selection does not match the build.");
                    foreach (var row in items) Spend(row.I("item_id"), row.I("count"), "compose:" + id, reason, changes);
                }
                var money = checked(recipe.I("MoneyCostCount") * times);
                if (money > 0)
                {
                    var coins = Definitions.Money.Single(p => p.Value.I("MoneyType") == 1).Value.I("ItemID"); // MoneyType.Coins in the verified build enum.
                    Spend(coins, money, "compose:" + id, reason, changes);
                }
                changes.AddRange(Grant(recipe.I("ResultItemID"), times, "compose:" + id, reason));
            });
            return [R("SC_COMPOSE_EXECUTE", ("result", 0), ("recipe_id", id), ("compose_times", times), ("consume_groups", groups), ("produced_items", new[] { Of(("item_id", recipe.I("ResultItemID")), ("count", times)) })), .. Batch(changes)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
    public void ValidateGems(Message team)
    {
        var members = team.Rows("member_data"); var elements = members.GroupBy(m => content.Characters[m.I("character_id")].I("Element_Type")).ToDictionary(g => g.Key, g => g.Count());
        var costs = Definitions.Tables.Rows("p_gemglobalconfig").Single(r => r.Text("Key") == "GemCost").Text("Value").Split('|').Select(long.Parse).ToArray();
        HashSet<long> equipped = []; long totalCost = 0;
        foreach (var member in members)
        {
            var gems = member.Rows("gem_slots"); var count = 0;
            if (gems.Length > Definitions.MaximumGems || gems.Select(g => g.I("gem_slot_id")).Distinct().Count() != gems.Length) throw new ProtocolException("Gem slot count or duplicate slot is invalid");
            foreach (var gem in gems.OrderBy(g => g.I("gem_slot_id")))
            {
                if (gem.I("gem_slot_id") < 1 || gem.I("gem_slot_id") > Definitions.MaximumGems) throw new ProtocolException("Gem slot is outside this build's bounds");
                var id = gem.I("gem_itemid");
                if (id == 0) { gem["gem_state"] = catalog.Enum("EnmGemStatus", "EMPTY"); continue; }
                if (!Definitions.Gems.TryGetValue(id, out var definition) || Stack(id) <= 0 || !equipped.Add(id)) throw new ProtocolException("Gem is unknown, unowned, or used twice in a team");
                if (count >= costs.Length) throw new ProtocolException("Gem cost definition is incomplete");
                totalCost = checked(totalCost + costs[count++]);
                var types = definition.Numbers("ElementLimitType"); var quantities = definition.Numbers("ElementLimitNum");
                if (types.Length != quantities.Length) throw new ProtocolException("Gem element condition is invalid");
                var valid = types.Select((type, index) => elements.GetValueOrDefault(type) >= quantities[index]).All(x => x);
                gem["gem_state"] = catalog.Enum("EnmGemStatus", valid ? "VALID" : "INVALID");
            }
        }
        if (totalCost > Definitions.WorldLevels[LevelData().I("world_level_max")].I("max_gem_cost")) throw new ProtocolException("Team exceeds the current world's gem cost limit");
    }
}
