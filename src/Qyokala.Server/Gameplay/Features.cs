using System.Text;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class GameApplication
{
    private long FriendSetting(long kind)
    {
        var defaults = content.Contracts.Child("friend_setting_defaults"); var b = db.Setting("friend_setting_" + kind, [(byte)defaults.I(kind.ToString())]);
        if (b.Length != 1 || b[0] > (kind == 6 ? 2 : 1)) throw new ProtocolException("Persisted friend setting is invalid"); return b[0];
    }
    private List<Envelope>? Features(string name, Message request)
    {
        if (!content.Contracts.Child("pairs").TryGetValue(name, out var value)) return null;
        var response = (string)value; var type = catalog.Type(catalog.Ids[response]); var f = new Message();
        foreach (var k in new[] { "result", "ret" }) if (catalog.Has(type, k)) f[k] = 0;
        switch (response)
        {
            case "SC_SET_LANGUAGE_RSP": db.SetSetting("language", request.Bytes("language")); f["language"] = db.Setting("language"); break;
            case "SC_CHARACTER_GUIDE_BOOK_RSP": f["character_id"] = content.Male; f["material_switch_state"] = false; break;
            case "SC_VEHICLE_DATA_RSP": f["equipped"] = new Message(); f["vehicle_data"] = new Message(); break;
            case "SC_VEHICLE_HORSE_PARAM_RSP": f["butler"] = new Message(); break;
            case "SC_BIG_MONTH_CARD_PERIOD_RSP": f["period"] = new Message(); break;
            case "SC_LOCK_PICKING_DATA_RSP": case "SC_BLINDBOX_ACTIVITY_DATA_RSP": f["info"] = new Message(); break;
            case "SC_PROFILE_FULL_DATA_RSP": var p = social.Profile.Copy(); p["uid"] = Role; p["character_unlock_count"] = db.Query("SELECT instance FROM qy_character WHERE role=$p0", Role).Length; p["platform_data"] = new Message(); f["profile_data"] = p; break;
            case "SC_MOTIVE_QUERY": f["page_cur"] = Math.Max(1, request.I("page")); f["page_max"] = Math.Max(1, request.I("page")); break;
            case "SC_ACHIEVEMENT_QUERY": f["data"] = new Message(); break;
            case "SC_WANTED_GEM_CHAIN_RSP": f["gem_chain"] = new Message(); break;
            case "SC_SHOP_GOODS": f["shop_id"] = request.I("shop_id"); break;
            case "SC_FRIEND_SETTING_LIST_RSP": f["setting_list"] = content.Contracts.Child("friend_setting_defaults").Keys.Select(long.Parse).Select(k => Of(("setting_type", k), ("value", FriendSetting(k)))).Cast<object>().ToArray(); break;
            case "SC_FRIEND_UPDATE_SETTING_RSP":
                var kind = request.I("setting_type"); var v = request.I("value");
                if (!content.Contracts.Child("friend_setting_defaults").ContainsKey(kind.ToString())) f["result"] = catalog.Code("ENM_TEXT_FRIEND_SETTING_TYPE_INVALID");
                else
                {
                    if (v < 0 || v > (kind == 6 ? 2 : 1)) f["result"] = Invalid; else db.SetSetting("friend_setting_" + kind, [(byte)v]);
                    f["setting_data"] = Of(("setting_type", kind), ("value", FriendSetting(kind)));
                }
                break;
        }
        return [catalog.Reply(response, f)];
    }
    private List<Envelope>? TeamTransition(string name, Message request)
    {
        if (name is not ("CS_SET_TMP_TEAM_REQ" or "CS_CHARACTER_CUR_TEAM_REQ" or "CS_CHARACTER_TMP_TEAM_QUERY")) return null;
        var error = catalog.Code("ENM_TEXT_CHARACTER_TEAM_CANNOT_SWITCH_NOW"); var none = E("EnmTmpTeamType", "ENM_TMP_TEAM_TYPE_NONE");
        if (name == "CS_CHARACTER_TMP_TEAM_QUERY") return [R("SC_CHARACTER_TMP_TEAM_QUERY", ("result", error), ("team_type", request.I("team_type")))];
        var response = name == "CS_CHARACTER_CUR_TEAM_REQ" ? "SC_CHARACTER_CUR_TEAM_RSP" : "SC_SET_TMP_TEAM_RSP";
        if (name == "CS_SET_TMP_TEAM_REQ" && (request.I("team_type") != none || request.Child("team_src").I("src") != 0 || request.Child("team_src").I("src_ext") != 0)) return [R(response, ("result", error), ("team_type", request.I("team_type")), ("team_src", request.Child("team_src")))];
        if (normalTeam == null) return [R(response, ("result", error))];
        var fields = Of(("result", 0), ("cur_team", normalTeam.Copy())); if (name == "CS_SET_TMP_TEAM_REQ") { fields["team_type"] = none; fields["team_src"] = new Message(); }
        return [catalog.Reply(response, fields)];
    }
    private List<Envelope>? Battle(string name, Message request)
    {
        if (name == "CS_GET_BATTLE_DATA_REQ")
        {
            var p = request.Child("play_data"); var valid = request.I("battle_key") > 0 && request.ContainsKey("play_data") && p.List("attr_ids").Length is > 0 and <= 20 && p.List("monsters").Length <= 1024;
            return [R("SC_GET_BATTLE_DATA_RSP", ("battle_key", request.I("battle_key")), ("result", valid ? catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER") : Invalid), ("play_data", Of(("type", p.I("type")), ("id", p.I("id")))))];
        }
        if (name == "CS_CLEAR_BATTLE_DATA_REQ")
        {
            var keys = request.Numbers("battle_keys"); return [R("SC_CLEAR_BATTLE_DATA_RSP", ("result", keys.Length <= 128 && keys.All(k => k > 0) ? 0 : Invalid), ("remaining_count", 0))];
        }
        return name == "CS_ALL_BATTLE_DATA_REQ" ? [R("SC_ALL_BATTLE_DATA_RSP", ("result", 0))] : null;
    }
}
