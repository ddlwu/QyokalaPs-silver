using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class WorldSkillContent
{
    public Dictionary<long, Message> Nodes { get; }
    public Dictionary<(long Node, long Level), Message> Levels { get; }
    public Dictionary<(long Node, long Level), (long Item, long Count)[]> Costs { get; } = [];
    public HashSet<long> Trees { get; }
    public WorldSkillContent(Content content)
    {
        Nodes = content.Menus.WorldSkillNodes;
        Trees = content.Menus.Enums.Child("WorldSkillTreeType").Values.Select(Convert.ToInt64).ToHashSet();
        var rows = content.Menus.Tables.Rows("p_worldskilltreenodeleveltable");
        if (Nodes.Count is < 1 or > 1024 || rows.Length is < 1 or > 8192 || Trees.Count is < 1 or > 16) throw new ProtocolException("World skill content exceeds bounds");
        Levels = rows.ToDictionary(r => (r.I("NodeID"), r.I("Level")));
        var conditions = content.Systems.Tables.Rows("p_unlockconditiontable").Select(r => r.I("ID")).ToHashSet();
        foreach (var node in Nodes.Values)
        {
            var prerequisites = node.Numbers("PrerequisiteIDs"); var levels = node.Numbers("PrerequisiteLevels");
            if (!Trees.Contains(node.I("TreeType")) || prerequisites.Length != levels.Length || prerequisites.Length > 128 || prerequisites.Distinct().Count() != prerequisites.Length ||
                node.I("PrerequisiteRelation") is not (0 or 1) || node.I("NodeUnlockCondition") != 0 && !conditions.Contains(node.I("NodeUnlockCondition")) ||
                prerequisites.Where((id, index) => !Nodes.TryGetValue(id, out var other) || other.I("TreeType") != node.I("TreeType") || !Levels.ContainsKey((id, levels[index]))).Any()) throw new ProtocolException("World skill prerequisites differ from authored definitions");
        }
        foreach (var row in rows)
        {
            var node = row.I("NodeID"); var level = row.I("Level");
            if (!Nodes.ContainsKey(node) || level is < 1 or > 255 || row.I("CostPoints") is < 0 or > 1_000_000 || level > 1 && !Levels.ContainsKey((node, level - 1))) throw new ProtocolException("World skill level graph or point cost differs");
            List<(long Item, long Count)> costs = [];
            foreach (var kind in new[] { "CostItems", "CostCoin" })
                foreach (var entry in row.List(kind).Cast<string>())
                    foreach (var value in entry.Split('#'))
                    {
                        var pair = EconomyContent.ParseItem(value.Replace(':', '='));
                        if (kind == "CostCoin")
                        {
                            if (!content.Economy.Money.TryGetValue(pair.Item, out var money)) throw new ProtocolException("World skill cost references an unknown native money type");
                            pair.Item = money.I("ItemID");
                        }
                        if (!content.Items.ContainsKey(pair.Item) || pair.Count > 1_000_000) throw new ProtocolException("World skill cost exceeds authored item bounds");
                        costs.Add(pair);
                    }
            if (costs.Count > 128) throw new ProtocolException("World skill item cost count exceeds bound");
            Costs[(node, level)] = costs.GroupBy(c => c.Item).Select(g => (g.Key, checked(g.Sum(c => c.Count)))).ToArray();
        }
        if (Nodes.Keys.Any(id => !Levels.ContainsKey((id, 1)))) throw new ProtocolException("World skill node has no initial level");
        HashSet<long> visiting = [], visited = [];
        void Visit(long id)
        {
            if (visiting.Contains(id)) throw new ProtocolException("World skill prerequisites contain a cycle");
            if (!visited.Add(id)) return;
            visiting.Add(id); foreach (var other in Nodes[id].Numbers("PrerequisiteIDs")) Visit(other); visiting.Remove(id);
        }
        foreach (var id in Nodes.Keys) Visit(id);
    }
}
