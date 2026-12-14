using Qyokala.Server.Protocol;
using System.Globalization;
using System.Text;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private long? departedMap;
    private long? completedEntryMap;
    private static string PendingTravelKey => "pending_map_travel_" + Role;

    private long? PendingTravelDestination(long committedMap)
    {
        var raw = db.Setting(PendingTravelKey);
        if (raw.Length == 0) return null;
        if (raw.Length > 41 || raw.Any(value => value != ':' && value is not (>= (byte)'0' and <= (byte)'9')))
            throw new ProtocolException("Stored map-travel intent has an invalid encoding");
        var parts = Encoding.ASCII.GetString(raw).Split(':');
        if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var source) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var target) || source != committedMap || source == target ||
            !Quests.AuthorizesMapTravel(source, target)) throw new ProtocolException("Stored map-travel intent no longer matches its active story destination");
        departedMap = source;
        Diagnose("MAP_TRAVEL_RESUMED", Of(("source_map_id", source), ("destination_map_id", target)));
        return target;
    }

    private List<Envelope> MapTravel(string name, Message request)
    {
        var response = name.Replace("CS_", "SC_", StringComparison.Ordinal);
        var target = request.I("map_id");
        if (request.I("role_id") != Role) return [R(response, ("result", Invalid))];
        if (name == "CS_ENTER_MAP")
        {
            var roleEntry = phase == "role";
            if (phase is not ("role" or "entered" or "map_ready")) return RejectMapTravel(response, target, "Map entry is outside its session phase");
            if (target != map)
            {
                if (phase != "entered" || battles.Count != 0 || request.U("teleport_id") != 0 || request.U("savepoint_id") != 0 || !Quests.AuthorizesMapTravel(map, target))
                    return RejectMapTravel(response, target, "Destination is not an active supported story transition");
                departedMap = map;
                db.SetSetting(PendingTravelKey, Encoding.ASCII.GetBytes(map.ToString(CultureInfo.InvariantCulture) + ":" + target.ToString(CultureInfo.InvariantCulture)));
                map = target;
                Diagnose("MAP_TRAVEL_REQUESTED", Of(("source_map_id", departedMap.Value), ("destination_map_id", target)));
            }
            phase = "map_ready";
            var ready = R("SC_MAP_READY_NTF", ("map_id", map), ("born_pos_type", E("EnmBornPosType", "ENM_BORN_DEFAULT_POS")));
            var accepted = R(response, ("result", 0), ("role_id", Role), ("map_id", map), ("map_info", new Message()));
            return departedMap != null && !roleEntry ? [accepted, ready] : [ready, accepted];
        }
        var duplicate = phase == "entered" && completedEntryMap == target;
        if (target != map || phase != "map_ready" && !duplicate) return RejectMapTravel(response, target, "Map completion does not match the pending entry");
        List<Envelope> changedTeam = [];
        List<Envelope> arrivedQuests = [];
        if (!duplicate)
        {
            var changedMap = departedMap != null;
            db.Execute("UPDATE qy_player SET map=$p0 WHERE id=$p1", map, Role);
            if (departedMap != null)
            {
                db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", "quest_initial_map_" + Role);
                db.Execute("DELETE FROM local_feature_setting WHERE name=$p0", PendingTravelKey);
                if (activeTemporaryTeam != null)
                {
                    var retired = temporaryCharacters.Keys.ToArray();
                    activeTemporaryTeam = null; temporaryCharacters.Clear(); normalTeam = CurrentTeam();
                    changedTeam.Add(R("SC_CHARACTER_TEAMS", ("result", 0), ("teams", new[] { Team().Data }), ("cur_team", normalTeam.Copy())));
                    if (retired.Length != 0) changedTeam.Add(R("SC_TMP_CHARACTER_DEL_NTF", ("list", retired)));
                }
                issuedBattleData.Clear();
                Diagnose("MAP_TRAVEL_COMPLETED", Of(("source_map_id", departedMap.Value), ("destination_map_id", map)));
                departedMap = null;
                // The new world's task initialization reads this response immediately.
                // Its snapshot must already contain the arrival and successor quest.
                arrivedQuests = Quests.SettleMap(map);
            }
            completedEntryMap = map; settleMapArrival = !changedMap;
        }
        phase = "entered";
        arrivedQuests.AddRange(Quests.SettleRewards());
        var player = db.Query("SELECT name,second_name FROM qy_player WHERE id=$p0", Role)[0];
        var reply = R(response, ("result", 0), ("role_id", Role), ("map_id", map), ("born_pos_type", E("EnmBornPosType", "ENM_BORN_DEFAULT_POS")),
            ("role_info", Of(("base_info", Of(("role_id", Role), ("role_name", player.Bytes("name")), ("second_role_name", player.Bytes("second_name")),
                ("gender", E("EnmGender", "ENM_GENDER_MALE")), ("role_name_inited", true), ("level_data", economy.LevelData()), ("money", economy.Wallet()))), ("map_info", new Message()), ("global_conf", new Message()))),
            ("task_data", Quests.TaskData()));
        return [reply, .. changedTeam, .. arrivedQuests];
    }

    private List<Envelope> RejectMapTravel(string response, long target, string reason)
    {
        Diagnose("MAP_TRAVEL_REJECTED", Of(("destination_map_id", target), ("phase", phase), ("reason", reason)));
        return [R(response, ("result", Invalid))];
    }
}
