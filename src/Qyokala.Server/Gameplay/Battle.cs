using System.Security.Cryptography;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    // These are local session allocations, not content IDs or client offsets.
    private sealed record BattleIdentity(long Type, long Field, long Instance, long MonsterSource, ulong Play);
    private sealed record BattleRegistration(BattleIdentity Identity, ulong Uid, int Seed);
    private sealed record BattleDataIssue(long PlayType, long PlayId, HashSet<long> Attributes);
    private readonly Dictionary<BattleIdentity, BattleRegistration> battles = [];
    private readonly Dictionary<long, BattleDataIssue> issuedBattleData = [];
    private ulong nextBattleUid = 1;

    private List<Envelope>? Battle(string name, Message request)
    {
        if (name == "CS_ENTER_BATTLE")
        {
            var identity = new BattleIdentity(request.I("battle_type"), request.I("battle_field_id"), request.I("battle_inst_id"), request.I("monster_from_type"), request.U("battle_play_id"));
            var valid = phase == "entered" && identity.Type > E("EBattleType", "ENM_BATTLE_TYPE_INVALID") && identity.Type < E("EBattleType", "ENM_BATTLE_TYPE_MAX") &&
                content.BattleFields.ContainsKey(identity.Field) && identity.MonsterSource >= E("EnmMonsterFromType", "EMONSTER_FROM_INVALID") && identity.MonsterSource <= E("EnmMonsterFromType", "EMONSTER_FROM_TASK");
            if (!valid) return [R("SC_ENTER_BATTLE", ("ret", Invalid), ("battle_type", identity.Type), ("battle_field_id", identity.Field))];
            if (request.I("blackboard_group") != 0 || (!battles.ContainsKey(identity) && battles.Count >= 16))
            {
                Diagnose("BATTLE_REGISTRATION_REJECTED", Of(("battle_field_id", identity.Field), ("blackboard_group", request.I("blackboard_group")), ("reason", "Blackboard content unavailable or session encounter limit reached")));
                return [R("SC_ENTER_BATTLE", ("ret", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")), ("battle_type", identity.Type), ("battle_field_id", identity.Field))];
            }
            if (!battles.TryGetValue(identity, out var battle))
            {
                battle = new(identity, nextBattleUid++, RandomNumberGenerator.GetInt32(1, int.MaxValue)); battles.Add(identity, battle);
                Diagnose("BATTLE_REGISTERED", Of(("battle_uid", battle.Uid), ("battle_type", identity.Type), ("battle_field_id", identity.Field), ("battle_play_id", identity.Play), ("issued_attribute_groups", issuedBattleData.Count)));
            }
            return [R("SC_ENTER_BATTLE", ("ret", 0), ("battle_uid", battle.Uid), ("battle_type", identity.Type), ("battle_field_id", identity.Field), ("random_seed", battle.Seed), ("blackboard_group", 0))];
        }
        if (name == "CS_LEAVE_BATTLE")
        {
            var battle = battles.Values.FirstOrDefault(b => b.Uid == request.U("battle_uid"));
            var result = request.I("battle_result");
            var valid = phase == "entered" && battle != null && battle.Identity.Type == request.I("battle_type") && battle.Identity.Field == request.I("battle_field_id") &&
                battle.Identity.Play == request.U("battle_play_id") && battle.Identity.Instance == request.I("battle_inst_id") && battle.Identity.MonsterSource == request.I("monster_from_type") &&
                result > E("EBattleResultType", "ENM_BATTLE_RESULT_TYPE_INVALID") && result <= int.MaxValue && catalog.Enums["msg.EBattleResultType"].Values.Contains((int)result);
            if (valid) { battles.Remove(battle!.Identity); Diagnose("BATTLE_LEFT", Of(("battle_uid", battle.Uid), ("battle_result", result), ("rewards_issued", false), ("quest_advanced", false))); }
            return [R("SC_LEAVE_BATTLE", ("ret", valid ? 0 : Invalid), ("battle_uid", request.U("battle_uid")), ("battle_type", request.I("battle_type")), ("battle_field_id", request.I("battle_field_id")), ("battle_result", result))];
        }
        if (name == "CS_GET_BATTLE_DATA_REQ")
        {
            var play = request.Child("play_data"); var ids = play.Numbers("attr_ids"); var monsters = play.Numbers("monsters");
            var key = request.I("battle_key");
            var valid = phase == "entered" && key > 0 && request.ContainsKey("play_data") && ids.Length is > 0 and <= 20 && ids.All(id => id > 0) && ids.Distinct().Count() == ids.Length &&
                monsters.Length <= 1024 && monsters.All(id => id > 0) && monsters.Distinct().Count() == monsters.Length;
            if (issuedBattleData.TryGetValue(key, out var issued) && (issued.PlayType != play.I("type") || issued.PlayId != play.I("id"))) valid = false;
            if (!valid) return [R("SC_GET_BATTLE_DATA_RSP", ("battle_key", key), ("result", Invalid), ("play_data", Of(("type", play.I("type")), ("id", play.I("id")))))];
            var missing = ids.Where(id => !content.BattleAttributes.ContainsKey(id)).ToArray();
            if (missing.Length != 0 || issued == null && issuedBattleData.Count >= 128)
            {
                Diagnose("BATTLE_DATA_UNAVAILABLE", Of(("battle_key", key), ("play_type", play.I("type")), ("play_id", play.I("id")), ("attribute_ids", ids), ("missing_attribute_ids", missing), ("monster_ids", monsters),
                    ("reason", missing.Length != 0 ? "Requested official attribute rows have not been recovered for this build" : "Session battle-data group limit reached")));
                return [R("SC_GET_BATTLE_DATA_RSP", ("battle_key", key), ("result", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")), ("play_data", Of(("type", play.I("type")), ("id", play.I("id")))))];
            }
            var rows = ids.Select(id => Of(("result", 0), ("attr_id", id), ("data", BattleDataCodec.Encrypt((ulong)Role, WorldId, checked((uint)id), BattleDataCodec.EncodeRow(content.BattleAttributes[id]))))).ToArray();
            issued ??= new(play.I("type"), play.I("id"), []); issued.Attributes.UnionWith(ids); issuedBattleData[key] = issued;
            Diagnose("BATTLE_DATA_ISSUED", Of(("battle_key", key), ("play_type", play.I("type")), ("play_id", play.I("id")), ("attribute_ids", ids), ("monster_ids", monsters), ("world_id", WorldId), ("payload_bytes", rows.Sum(row => row.Bytes("data").Length))));
            var playIdentity = Of(("type", play.I("type")), ("id", play.I("id")));
            var fields = Of(("battle_key", key), ("result", 0), ("play_data", playIdentity), ("data", rows));
            return [catalog.Reply("SC_GET_BATTLE_DATA_RSP", fields)];
        }
        if (name == "CS_CLEAR_BATTLE_DATA_REQ")
        {
            var keys = request.Numbers("battle_keys");
            var valid = keys.Length <= 128 && keys.All(k => k > 0) && keys.Distinct().Count() == keys.Length;
            if (valid) { if (request.Flag("clear_all")) issuedBattleData.Clear(); else foreach (var key in keys) issuedBattleData.Remove(key); }
            return [R("SC_CLEAR_BATTLE_DATA_RSP", ("result", valid ? 0 : Invalid), ("remaining_count", issuedBattleData.Count))];
        }
        return name == "CS_ALL_BATTLE_DATA_REQ" ? [R("SC_ALL_BATTLE_DATA_RSP", ("result", 0), ("entries", issuedBattleData.OrderBy(pair => pair.Key).Select(pair => Of(("battle_key", pair.Key), ("attribute_ids", pair.Value.Attributes.Order().ToArray()))).ToArray()))] : null;
    }
}
