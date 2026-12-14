using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private List<Envelope>? PatrolMonsters(string name, Message request)
    {
        if (name is not ("CS_PATROL_MONSTER_REQ" or "CS_PATROL_MONSTER_POS_REQ")) return null;
        var rows = content.Systems.Tables.Rows("p_patrolmonsterclustertable");
        var response = name == "CS_PATROL_MONSTER_REQ" ? "SC_PATROL_MONSTER_RES" : "SC_PATROL_MONSTER_POS_RES";
        if (phase != "entered") return [R(response, ("result", Invalid))];
        if (name == "CS_PATROL_MONSTER_REQ")
        {
            Diagnose("PATROL_RULES_UNAVAILABLE", Of(("clusters", rows.Length), ("reason", "Patrol coordinates and refresh rules are absent from the installed row payloads")));
            return [R(response, ("result", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")))];
        }
        var blocks = request.Numbers("block_list");
        if (blocks.Length > 512 || blocks.Distinct().Count() != blocks.Length || blocks.Any(b => b < 0)) return [R(response, ("result", Invalid))];
        var requested = blocks.ToHashSet(); var matched = rows.Where(r => requested.Contains(r.I("BlockID"))).ToArray();
        var missing = matched.Where(r => !r.ContainsKey("Position") || !r.ContainsKey("Rotation")).ToArray();
        if (missing.Length != 0)
        {
            Diagnose("PATROL_POSITIONS_UNAVAILABLE", Of(("blocks", blocks), ("cluster_ids", missing.Select(r => r.I("ID")).ToArray()), ("reason", "Authored cluster IDs exist, but position/rotation fields are not shipped; no coordinates invented")));
            return [R(response, ("result", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")))];
        }
        Message FixedVector(Message row, string field, string type)
        {
            var values = row.Child(field).List("items");
            if (values.Length != 4 || (string)values[0] != type) throw new ProtocolException("Unsupported patrol transform encoding");
            var numbers = values.Skip(1).Select(v => decimal.Parse((string)v, CultureInfo.InvariantCulture) * 100).ToArray();
            if (numbers.Any(v => Math.Abs(v) > (decimal)WorldPosition.Limit * 100 || decimal.Truncate(v) != v)) throw new ProtocolException("Patrol transform exceeds exact fixed-point bounds");
            return Of(("x", (long)numbers[0]), ("y", (long)numbers[1]), ("z", (long)numbers[2]));
        }
        // cs_patrol_monster.proto declares fixed point x100; the client divides by 100.
        return [R(response, ("result", 0), ("monsters", matched.Select(r => Of(("id", r.I("ID")), ("pos", FixedVector(r, "Position", "FVector")), ("rot", FixedVector(r, "Rotation", "FRotator")))).ToArray()))];
    }
}
