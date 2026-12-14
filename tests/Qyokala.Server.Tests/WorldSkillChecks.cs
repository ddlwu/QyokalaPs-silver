using System.Text.Json;
using Microsoft.Data.Sqlite;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class WorldSkillChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "world-skill-upgrades.sqlite3"); const long role = GameApplication.Role;
        Dictionary<long, long> finalLevels = []; Dictionary<long, long> finalPoints = [];
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 123, 32014); var economy = new Economy(catalog, db, content, role);
            List<Envelope> Call(string name, Message request) => app.Process(new(new() { [1] = 1, [2] = (ulong)catalog.Ids[name] }, catalog.Encode(catalog.Type(catalog.Ids[name]), request)))!;
            Message First(string name, Message request) => catalog.Decode(Call(name, request)[0]);
            Message Upgrade(long node, long tree) => First("CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ", Of(("node_id", node), ("tree_type", tree)));
            int Code(string name) => catalog.Code("ENM_TEXT_WORLD_SKILL_TREE_" + name);
            Message Tree(long type) => First("CS_WORLD_SKILL_TREE_DATA_REQ", new()).Rows("trees").Single(t => t.I("tree_type") == type);
            string Snapshot() => JsonSerializer.Serialize(db.Query("SELECT * FROM qy_world_skill_tree ORDER BY tree")) + JsonSerializer.Serialize(db.Query("SELECT * FROM qy_world_skill_node ORDER BY node")) + JsonSerializer.Serialize(economy.Bag()) + JsonSerializer.Serialize(economy.Wallet()) + JsonSerializer.Serialize(db.Query("SELECT * FROM qy_asset_audit ORDER BY sequence"));
            Call("CS_ACCOUNT_LOGIN", new());
            check(content.WorldSkills.Nodes.Count == 45 && content.WorldSkills.Levels.Count == 78 && Tree(1).I("skill_points") == 0 && Tree(2).I("skill_points") == 0, "World skill queries use all authored definitions and do not copy fake-network random levels or ten starter points");
            check(Upgrade(1, 1).I("result") == Code("NO_SKILL_POINTS") && economy.WorldSkillLevel(1) == 0, "An unfunded world-skill upgrade returns native no-points status without spending assets");
            var admin = Call("CS_CHAT_SEND_MSG", Of(("peer_role_id", State.Bot), ("msg_type", 1), ("content", "/worldskill points 1 1000")));
            check(admin.Any(r => r.Command == catalog.Ids["SC_WORLD_SKILL_TREE_DATA_RSP"]) && Tree(1).I("skill_points") == 1000, "Explicit local bot command persists the requested remaining point balance and refreshes native tree data");
            check(Upgrade(1, 1).I("result") == Code("NO_ITEMS") && Tree(1).I("skill_points") == 1000, "Missing authored item costs cannot consume world skill points");
            check(Upgrade(1, 2).I("result") == Code("NODE_NOT_FOUND") && Upgrade(uint.MaxValue, 1).I("result") == Code("NODE_NOT_FOUND"), "Cross-tree and unknown node requests receive the actual native identity error");
            check(Upgrade(2, 1).I("result") == Code("PREREQUISITE_NOT_MET"), "A dependent node cannot upgrade before the authored prerequisite level");
            var gm = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
            foreach (var cost in content.WorldSkills.Costs.Values.SelectMany(v => v).GroupBy(v => v.Item)) economy.Grant(cost.Key, cost.Sum(v => v.Count) + 100, "fixture:world-skill-costs", gm);
            var before = Snapshot();
            db.Execute("CREATE TRIGGER fail_world_skill_fixture BEFORE INSERT ON qy_world_skill_node BEGIN SELECT RAISE(ABORT,'fixture late node write failure'); END");
            var rejected = false; try { Upgrade(1, 1); } catch (SqliteException) { rejected = true; }
            db.Execute("DROP TRIGGER fail_world_skill_fixture");
            check(rejected && before == Snapshot(), "A database failure after paying costs rolls back skill points, items, native wallet, level and asset audit together");
            var first = Upgrade(1, 1);
            check(first.I("result") == 0 && first.Child("tree_info").I("tree_type") == 1 && first.Child("tree_info").I("skill_points") == 999 && first.Child("tree_info").Rows("nodes").Single(n => n.I("node_id") == 1).I("level") == 1, "Native upgrade response contains the complete changed tree, new node level and exact remaining points");
            check(economy.EventProgress(content.Systems.Enums.Child("GlobalEventSub").I("GES_WorldSkillNodeLevel"), ["1"]) == 1, "World-skill-level objectives observe actual persisted node progress");
            check(Upgrade(1001, 2).I("result") == 0 && Upgrade(1002, 2).I("result") == Code("UNLOCK_CONDITION_NOT_MET"), "Horse root uses its authored zero point cost while the next node still requires its separate unlock condition");
            economy.UnlockAllMenus(); economy.SetWorldSkillPoints(2, 1000);
            var expectedRemaining = content.WorldSkills.Levels.Count - 2; var upgraded = 0;
            void VerifyUpgrade(long id)
            {
                var tree = content.WorldSkills.Nodes[id].I("TreeType"); var next = economy.WorldSkillLevel(id) + 1;
                var level = content.WorldSkills.Levels[(id, next)]; var costs = content.WorldSkills.Costs[(id, next)];
                var held = costs.Select(c => economy.OwnedQuantity(c.Item)).ToArray(); var points = Tree(tree).I("skill_points");
                var response = Upgrade(id, tree);
                check(response.I("result") == 0 && economy.WorldSkillLevel(id) == next && response.Child("tree_info").I("skill_points") == points - level.I("CostPoints") && costs.Select((c, i) => economy.OwnedQuantity(c.Item) == held[i] - c.Count).All(v => v), $"Authored world-skill upgrade {id}:{next} spends its exact point, item and native money costs");
                upgraded++;
            }
            foreach (var id in new long[] { 1002, 1003, 1004, 1006 }) VerifyUpgrade(id);
            check(economy.WorldSkillLevel(1007) == 0, "The alternate horse prerequisite remains untrained before testing the authored OR relation");
            VerifyUpgrade(1008);
            for (var pass = 0; pass < content.WorldSkills.Nodes.Count && upgraded < expectedRemaining; pass++)
            {
                var changed = false;
                foreach (var node in content.WorldSkills.Nodes.Values.OrderBy(n => n.I("ID")))
                {
                    var id = node.I("ID"); var tree = node.I("TreeType"); var next = economy.WorldSkillLevel(id) + 1;
                    if (!content.WorldSkills.Levels.TryGetValue((id, next), out var level)) continue;
                    var dependencies = node.Numbers("PrerequisiteIDs"); var required = node.Numbers("PrerequisiteLevels");
                    if (dependencies.Length != 0 && !dependencies.Where((other, i) => economy.WorldSkillLevel(other) >= required[i]).Any()) continue;
                    VerifyUpgrade(id); changed = true;
                }
                if (!changed) break;
            }
            check(upgraded == expectedRemaining && content.WorldSkills.Nodes.Keys.All(id => economy.WorldSkillLevel(id) == content.WorldSkills.Levels.Keys.Where(k => k.Node == id).Max(k => k.Level)), "All 78 authored node-level transitions are reachable without skipping prerequisites or fabricating levels");
            before = Snapshot();
            check(content.WorldSkills.Nodes.Values.All(n => Upgrade(n.I("ID"), n.I("TreeType")).I("result") == Code("ALREADY_MAX_LEVEL")) && before == Snapshot(), "Maximum-level upgrades return the native cap error and preserve every asset and level");
            foreach (var tree in content.WorldSkills.Trees) finalPoints[tree] = Tree(tree).I("skill_points");
            foreach (var id in content.WorldSkills.Nodes.Keys) finalLevels[id] = economy.WorldSkillLevel(id);
            rejected = false; try { economy.SetWorldSkillPoints(1, Economy.WorldSkillPointLimit + 1); } catch (ArgumentException) { rejected = true; }
            check(rejected && before == Snapshot(), "Out-of-range local admin point balances cannot mutate the save");
            db.Execute("INSERT INTO qy_world_skill_node VALUES($p0,4294967295,1)", role);
            rejected = false; try { First("CS_WORLD_SKILL_TREE_DATA_REQ", new()); } catch (ProtocolException) { rejected = true; }
            check(rejected, "Unknown persisted world-skill identities are rejected before serving a native snapshot");
            db.Execute("DELETE FROM qy_world_skill_node WHERE node=4294967295");
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var economy = new Economy(catalog, db, content, role); var snapshot = catalog.Decode(economy.Handle("CS_WORLD_SKILL_TREE_DATA_REQ", new())!.Single());
            check(snapshot.Rows("trees").All(t => t.I("skill_points") == finalPoints[t.I("tree_type")] && t.Rows("nodes").All(n => n.I("level") == finalLevels[n.I("node_id")])), "Both native world-skill trees retain exact balances and all upgraded levels after reopening");
            check(db.Query("PRAGMA quick_check").Single().Text("quick_check") == "ok", "World-skill upgrade and rollback workflows retain SQLite integrity");
        }
    }
}
