using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    public const long WorldSkillPointLimit = 1_000_000; // Local admin balance bound; not an official earning limit.
    public long WorldSkillLevel(long id)
    {
        if (!content.WorldSkills.Nodes.ContainsKey(id)) throw new ArgumentException("Unknown world skill node.");
        var level = db.Query("SELECT level FROM qy_world_skill_node WHERE role=$p0 AND node=$p1", role, id).SingleOrDefault()?.I("level") ?? 0;
        if (level != 0 && !content.WorldSkills.Levels.ContainsKey((id, level))) throw new ProtocolException("Stored world skill level differs from the authored node");
        return level;
    }
    private long WorldSkillPoints(long tree)
    {
        var points = db.Query("SELECT points FROM qy_world_skill_tree WHERE role=$p0 AND tree=$p1", role, tree).SingleOrDefault()?.I("points") ?? 0;
        if (points is < 0 or > WorldSkillPointLimit) throw new ProtocolException("Stored world skill points exceed the local bound");
        return points;
    }
    private Message WorldSkillTree(long tree) => Of(("tree_type", tree), ("skill_points", WorldSkillPoints(tree)),
        ("nodes", content.WorldSkills.Nodes.Values.Where(n => n.I("TreeType") == tree).OrderBy(n => n.I("ID")).Select(n => Of(("node_id", n.I("ID")), ("level", WorldSkillLevel(n.I("ID"))))).ToArray()));
    private Envelope WorldSkillData()
    {
        if (db.Query("SELECT tree FROM qy_world_skill_tree WHERE role=$p0", role).Any(r => !content.WorldSkills.Trees.Contains(r.I("tree"))) ||
            db.Query("SELECT node FROM qy_world_skill_node WHERE role=$p0", role).Any(r => !content.WorldSkills.Nodes.ContainsKey(r.I("node")))) throw new ProtocolException("Stored world skill identity is unavailable");
        return R("SC_WORLD_SKILL_TREE_DATA_RSP", ("result", 0), ("trees", content.WorldSkills.Trees.Order().Select(WorldSkillTree).ToArray()));
    }
    public (string Text, List<Envelope> Notifications) SetWorldSkillPoints(long tree, long target)
    {
        if (!content.WorldSkills.Trees.Contains(tree) || target is < 0 or > WorldSkillPointLimit) throw new ArgumentException($"Use /worldskill points <tree_type> <remaining_balance 0..{WorldSkillPointLimit}>; tree types: {string.Join(',', content.WorldSkills.Trees.Order())}.");
        db.Execute("INSERT INTO qy_world_skill_tree VALUES($p0,$p1,$p2) ON CONFLICT(role,tree) DO UPDATE SET points=excluded.points", role, tree, target);
        return ($"Local admin: world skill tree {tree} has {target} remaining points. This is not official point earning; node prerequisites, unlocks and authored costs still apply.", [WorldSkillData()]);
    }
    private List<Envelope>? WorldSkillTrees(string name, Message request)
    {
        if (name == "CS_WORLD_SKILL_TREE_DATA_REQ") return [WorldSkillData()];
        if (name != "CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ") return null;
        var id = request.I("node_id"); var tree = request.I("tree_type");
        List<Envelope> Error(string code) => [R("SC_WORLD_SKILL_TREE_UPGRADE_NODE_RSP", ("result", catalog.Code("ENM_TEXT_WORLD_SKILL_TREE_" + code)))];
        if (!content.WorldSkills.Nodes.TryGetValue(id, out var node) || node.I("TreeType") != tree) return Error("NODE_NOT_FOUND");
        var next = WorldSkillLevel(id) + 1;
        if (!content.WorldSkills.Levels.TryGetValue((id, next), out var level)) return Error("ALREADY_MAX_LEVEL");
        var prerequisites = node.Numbers("PrerequisiteIDs"); var required = node.Numbers("PrerequisiteLevels");
        var satisfied = prerequisites.Select((other, index) => WorldSkillLevel(other) >= required[index]).ToArray();
        if (satisfied.Length != 0 && (node.I("PrerequisiteRelation") == 1 ? !satisfied.All(v => v) : !satisfied.Any(v => v))) return Error("PREREQUISITE_NOT_MET");
        if (node.I("NodeUnlockCondition") > 0 && !HasUnlock("condition", node.I("NodeUnlockCondition"))) return Error("UNLOCK_CONDITION_NOT_MET");
        var points = level.I("CostPoints"); var costs = content.WorldSkills.Costs[(id, next)];
        if (WorldSkillPoints(tree) < points) return Error("NO_SKILL_POINTS");
        if (costs.Any(c => OwnedQuantity(c.Item) < c.Count)) return Error("NO_ITEMS");
        List<Envelope> changes = [];
        try
        {
            db.Atomic(() =>
            {
                db.Execute("INSERT OR IGNORE INTO qy_world_skill_tree VALUES($p0,$p1,0)", role, tree);
                if (db.Execute("UPDATE qy_world_skill_tree SET points=points-$p0 WHERE role=$p1 AND tree=$p2 AND points>=$p0", points, role, tree) != 1) throw new ArgumentException("World skill point balance changed.");
                changes.AddRange(Exchange(costs, [], $"world-skill:{id}:{next}", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_WORLD_SKILL_TREE_UPGRADE")));
                db.Execute("INSERT INTO qy_world_skill_node VALUES($p0,$p1,$p2) ON CONFLICT(role,node) DO UPDATE SET level=excluded.level", role, id, next);
            });
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return Error("NO_ITEMS"); }
        return [R("SC_WORLD_SKILL_TREE_UPGRADE_NODE_RSP", ("result", 0), ("tree_info", WorldSkillTree(tree))), .. changes];
    }
}
