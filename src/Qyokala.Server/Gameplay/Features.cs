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
}
