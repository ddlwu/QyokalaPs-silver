using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private List<Envelope>? Exposure(string name, Message request)
    {
        if (name != "CS_EXPOSE_GET_MONSTER_LIST") return null;
        var region = request.I("subregion");
        var result = Invalid; Message[] groups = [];
        var root = MainWorldMap(map);
        if ((phase is "role" or "map_ready" or "entered") && content.Exposure.Regions.TryGetValue(region, out var ids) && content.Maps.TryGetValue(region, out var definition) && definition.I("WorldID") == MapWorld(root))
        {
            var unavailable = ids.Where(id => content.Exposure.UnavailableGroups.Contains(id)).ToArray();
            if (unavailable.Length == 0)
            {
                groups = ids.Select(id => Of(("npc_group_id", id), ("battle_list", content.Exposure.Groups[id]))).ToArray(); result = 0;
            }
            else
            {
                result = catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
                Diagnose("EXPOSURE_METADATA_UNAVAILABLE", Of(("subregion", region), ("npc_group_ids", unavailable), ("reason", "No complete unconditional authored battle pool; no empty success or replacement weights were invented")));
            }
        }
        Diagnose(result == 0 ? "EXPOSURE_LIST_REPLIED" : "EXPOSURE_LIST_REJECTED", Of(("subregion", region), ("main_world_map_id", root), ("npc_group_count", groups.Length), ("result", result)));
        return [R("SC_EXPOSE_GET_MONSTER_LIST", ("result", result), ("subregion", region), ("npcgroup_data", groups))];
    }
}
