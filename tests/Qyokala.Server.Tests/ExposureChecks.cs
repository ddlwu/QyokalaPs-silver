using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class ExposureChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role, city = 100001001001, mind = 212001001001;
        using var db = new ProfileStore(Path.Combine(temp, "exposure-native-queries.sqlite3"), Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 141, 32014);
        db.Execute("DELETE FROM offline_quest"); db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", city, role);
        List<Envelope> Call(string name, Message value)
        {
            var id = catalog.Ids[name]; return app.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), value)))!;
        }
        Message Query(long region) => catalog.Decode(Call("CS_EXPOSE_GET_MONSTER_LIST", Of(("subregion", region)))[0]);
        Message Enter(long map) => Of(("role_id", role), ("map_id", map));
        Call("CS_ACCOUNT_LOGIN", new());
        check(Query(city).I("result") != 0, "Exposure data is unavailable before authenticated role initialization");
        Call("CS_ROLE_LOGIN", Of(("role_id", role)));
        var before = Query(city);
        check(before.I("result") == 0 && before.I("subregion") == city && before.Rows("npcgroup_data").Length == 14, "Native city initialization returns its fourteen authored NPC groups and echoes the exact request region");
        check(before.Rows("npcgroup_data").All(g => g.Rows("battle_list").Length > 0 && g.Rows("battle_list").Sum(b => b.I("weight")) > 0), "Successful exposure initialization contains real weighted battle pools rather than an empty success stub");
        Call("CS_ENTER_MAP", Enter(city));
        check(Query(city).I("result") == 0, "Client pre-arrival exposure query is admitted during map-ready loading");
        Call("CS_FIN_ENTER_MAP", Enter(city));
        var regions = content.Exposure.Regions.Keys.Where(id => content.Maps.TryGetValue(id, out var m) && m.I("WorldID") == 100).ToArray();
        check(regions.Length == 12, "Recovered exposure catalog contains the twelve authored city subregions");
        foreach (var region in regions)
        {
            var reply = Query(region); var groups = reply.Rows("npcgroup_data");
            if (content.Exposure.Regions[region].Any(content.Exposure.UnavailableGroups.Contains))
            {
                check(reply.I("result") != 0 && reply.I("subregion") == region && groups.Length == 0, "Region containing an unrecovered battle pool remains explicitly gated: " + region);
                continue;
            }
            check(reply.I("result") == 0 && reply.I("subregion") == region && groups.Select(g => g.I("npc_group_id")).SequenceEqual(content.Exposure.Regions[region]), "Native region response retains its complete authored group order: " + region);
            check(groups.All(g => g.Rows("battle_list").Select(b => (b.I("battle_id"), b.I("weight"))).SequenceEqual(content.Exposure.Groups[g.I("npc_group_id")].Select(b => (b.I("battle_id"), b.I("weight"))))), "Native serialization preserves exact battle identities and integer weights: " + region);
        }
        check(Query(0).I("result") != 0 && Query(999999999999).I("result") != 0, "Unknown and empty region queries cannot fabricate encounter data");
        check(Query(211001001001).I("result") != 0 && Query(303001001001).I("result") != 0, "Exposure queries cannot cross to another world even when the physical level is shared");
        app.Quests.Begin(1, 11002); db.Execute("UPDATE offline_quest SET step=11002008,activated=1 WHERE type=1 AND task=11002");
        Call("CS_ENTER_MAP", Enter(mind));
        check(Query(city).I("result") == 0, "Recorded Mind Palace initialization can query its authoritative parent city's exposure data during loading");
        Call("CS_FIN_ENTER_MAP", Enter(mind));
        check(Query(100001001002).I("result") == 0, "An admitted parallel world retains native parent-world exposure query access");
        check(content.Exposure.UnavailableGroups.Contains(30310001), "The unmatched authored legacy group remains visibly unavailable rather than receiving invented battles");
        using var otherDb = new ProfileStore(Path.Combine(temp, "exposure-incomplete-region.sqlite3"), Path.Combine(data, "schema.sql"));
        var other = new GameApplication(catalog, otherDb, content, 142, 32014);
        otherDb.Execute("UPDATE qy_player SET map=100001004001 WHERE id=$p0", role);
        List<Envelope> Other(string name, Message value) { var id = catalog.Ids[name]; return other.Process(new(new() { [1] = 1, [2] = (ulong)id }, catalog.Encode(catalog.Type(id), value)))!; }
        Other("CS_ACCOUNT_LOGIN", new()); Other("CS_ROLE_LOGIN", Of(("role_id", role)));
        var missing = catalog.Decode(Other("CS_EXPOSE_GET_MONSTER_LIST", Of(("subregion", 100001004001L)))[0]);
        check(missing.I("result") != 0 && missing.I("subregion") == 100001004001 && missing.Rows("npcgroup_data").Length == 0, "Incomplete legacy pool replies retain the region identity for client pending-state cleanup and an explicit failure");
    }
}
