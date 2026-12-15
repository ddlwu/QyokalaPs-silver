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
            !content.Travel.LoadableMaps.Contains(target) ||
            !(Quests.AuthorizesMapTravel(source, target) || IsParallelReturn(source, target) || CanResumeParallel(source, target) || MapUnlocked(target) || MapWorld(source) == MapWorld(target) && ValidStoredPoint(target))) throw new ProtocolException("Stored map-travel intent no longer matches an authorized destination");
        departedMap = source;
        Diagnose("MAP_TRAVEL_RESUMED", Of(("source_map_id", source), ("destination_map_id", target)));
        return target;
    }
    private bool ValidStoredPoint(long target)
    {
        var point = StoredEntryPoint(target); return point.Teleport > 0 || point.Savepoint > 0;
    }

    private List<Envelope> MapTravel(string name, Message request)
    {
        var response = name.Replace("CS_", "SC_", StringComparison.Ordinal);
        var target = request.I("map_id");
        if (request.I("role_id") != Role) return [R(response, ("result", Invalid))];
        if (name == "CS_ENTER_MAP")
        {
            var mode = request.I("map_type"); var returnMode = request.I("next_return_pos");
            if (!content.Maps.TryGetValue(target, out var targetMap) || mode != 0 && mode != targetMap.I("WorldType") || !ValidReturnMode(returnMode)) return RejectMapTravel(response, target, "Map or return-position type is incompatible with the destination");
            var roleEntry = phase == "role";
            if (phase is not ("role" or "entered" or "map_ready")) return RejectMapTravel(response, target, "Map entry is outside its session phase");
            var teleport = request.I("teleport_id"); var savepoint = request.I("savepoint_id");
            var explicitPoint = teleport != 0 || savepoint != 0;
            if (!content.Travel.LoadableMaps.Contains(target) || explicitPoint && !ValidPointEntry(target, teleport, savepoint))
                return RejectMapTravel(response, target, "Point is locked, unknown, incompatible with the map, or its physical level is unavailable");
            if (phase == "map_ready" && (target != map || explicitPoint && (teleport != entryTeleport || savepoint != entrySavepoint)))
                return RejectMapTravel(response, target, "Map-entry retry cannot replace its pending destination or point");
            if (phase == "entered" && battles.Count != 0) return RejectMapTravel(response, target, "Map entry is unavailable during a registered battle");
            if (target != map)
            {
                if (phase != "entered" || !explicitPoint && !Quests.AuthorizesMapTravel(map, target) && !IsParallelReturn(map, target) && !CanResumeParallel(map, target) && !MapUnlocked(target))
                    return RejectMapTravel(response, target, "Destination needs an authored story transition, unlocked native point, or local admin map unlock");
                if (explicitPoint && MapWorld(target) != MapWorld(map) && !MapUnlocked(target) && !Quests.AuthorizesMapTravel(map, target))
                    return RejectMapTravel(response, target, "A cross-world point still requires story access or a local admin map unlock");
                departedMap = map;
                PrepareParallelReturn(map, target, explicitPoint);
                RememberParallelEntry(map, target, request);
                if (!explicitPoint) PreserveStoryPosition(map, target);
                db.SetSetting(PendingTravelKey, Encoding.ASCII.GetBytes(map.ToString(CultureInfo.InvariantCulture) + ":" + target.ToString(CultureInfo.InvariantCulture)));
                map = target;
                Diagnose("MAP_TRAVEL_REQUESTED", Of(("source_map_id", departedMap.Value), ("destination_map_id", target)));
            }
            if (phase == "entered" || explicitPoint) SelectEntryPoint(map, teleport, savepoint);
            if (!explicitPoint) Quests.ActivateSpawn(map);
            else Quests.DiscardSpawn(map);
            phase = "map_ready";
            var ready = R("SC_MAP_READY_NTF", ("map_id", map), ("born_pos_type", E("EnmBornPosType", "ENM_BORN_DEFAULT_POS")));
            var accepted = R(response, ("result", 0), ("role_id", Role), ("map_id", map), ("map_info", worldClock.MapInfo()));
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
            if (entrySavepoint > 0) db.Execute("INSERT INTO qy_savepoint_current VALUES($p0,$p1,$p2) ON CONFLICT(role,world) DO UPDATE SET id=excluded.id", Role, MapWorld(map), entrySavepoint);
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
        CompleteParallelReturn(map, false);
        arrivedQuests.AddRange(Quests.SettleRewards());
        var player = db.Query("SELECT name,second_name FROM qy_player WHERE id=$p0", Role)[0];
        var reply = R(response, ("result", 0), ("role_id", Role), ("map_id", map), ("born_pos_type", E("EnmBornPosType", "ENM_BORN_DEFAULT_POS")),
            ("role_info", Of(("base_info", Of(("role_id", Role), ("role_name", player.Bytes("name")), ("second_role_name", player.Bytes("second_name")),
                ("gender", E("EnmGender", "ENM_GENDER_MALE")), ("role_name_inited", true), ("level_data", economy.LevelData()), ("money", economy.Wallet()), ("player_attr", economy.PlayerAttributes()))), ("map_info", worldClock.MapInfo()), ("global_conf", economy.EnergyConfig()))),
            ("task_data", Quests.TaskData()));
        return [reply, .. changedTeam, .. arrivedQuests];
    }

    private List<Envelope> RejectMapTravel(string response, long target, string reason)
    {
        Diagnose("MAP_TRAVEL_REJECTED", Of(("destination_map_id", target), ("phase", phase), ("reason", reason)));
        return [R(response, ("result", Invalid))];
    }
}
