using System.Globalization;
using System.Text;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private long StorePurchased(long id) => db.Query("SELECT count FROM qy_shop_purchase WHERE role=$p0 AND goods=$p1 AND period='store:permanent'", role, id).SingleOrDefault()?.I("count") ?? 0;
    private long StoreFunds(long item) => Definitions.CurrencyItems.TryGetValue(item, out var kind) ? Balance(kind) : Stack(item);
    private bool StoreRequirement(Message row)
    {
        var kind = row.I("Requirement_Type"); if (kind == 0) return true;
        var args = row.List("Requirement_Param").Cast<string>().ToArray(); var types = content.Menus.Enums.Child("StoreRequirementType");
        if (args.Length != 1 || !long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0) return false;
        if (kind == types.I("PlayerLv")) return LevelData().I("team_level") >= value;
        if (kind == types.I("CharacterOwned")) return Characters().Any(c => c.I("character_id") == value);
        return false;
    }
    private bool StoreSupported(Message row)
    {
        var limits = content.Menus.Enums.Child("StoreLimitType");
        return row.I("Currency_Type") == content.Menus.Enums.Child("StoreCurrencyType").I("GameCurrency") &&
            content.Items.ContainsKey(row.I("Currency_Param")) && row.I("Original_Price") >= 0 && row.I("Unavailable_Type") == 0 &&
            (row.I("Limit_Type") is 0 || row.I("Limit_Type") == limits.I("Unlimited") || row.I("Limit_Type") == limits.I("Forever")) &&
            new[] { "On_Shelf_Time", "Take_Down_Time", "Discount_Start_Time", "Discount_End_Time" }.All(f => row.Text(f) is "" or "0") &&
            row.I("Discount_Price") == 0 && row.List("Region_Exclude").Length == 0 && row.List("Channel_Exclude").Length == 0 && Supports(row.I("Item_Id"), out _);
    }
    private Message StoreGood(Message row)
    {
        var supported = StoreSupported(row); var eligible = supported && StoreRequirement(row);
        var limited = row.I("Limit_Type") == content.Menus.Enums.Child("StoreLimitType").I("Forever") && row.I("Limit_Count") > 0;
        var remaining = limited ? Math.Max(0, row.I("Limit_Count") - StorePurchased(row.I("ID"))) : 0;
        // Local request bound when no per-purchase limit is authored; no official reset schedule is inferred.
        var max = row.I("max_count_once") > 0 ? Math.Min(1000, row.I("max_count_once")) : 1000;
        if (limited) max = Math.Min(max, remaining);
        if (row.I("Original_Price") > 0) max = Math.Min(max, StoreFunds(row.I("Currency_Param")) / row.I("Original_Price"));
        if (!eligible) max = 0;
        var fiat = row.I("Currency_Type") == content.Menus.Enums.Child("StoreCurrencyType").I("FiatCurrency");
        return Of(("id", row.I("ID")), ("item_id", row.I("Item_Id")), ("item_num", row.I("Item_num")),
            ("currency_type", row.I("Currency_Type")), ("currency_param", row.I("Currency_Param")),
            ("original_price", fiat ? Array.Empty<byte>() : Encoding.ASCII.GetBytes(row.I("Original_Price").ToString(CultureInfo.InvariantCulture))),
            ("limit_count_once", max), ("limit_type", row.I("Limit_Type")), ("limit_param", row.I("Limit_Param")), ("limit_count", row.I("Limit_Count")),
            ("requirement_type", row.I("Requirement_Type")), ("requirement_param", row.List("Requirement_Param").Cast<string>().Select(Encoding.UTF8.GetBytes).ToArray()),
            ("remaining_count", remaining), ("requirement_met", eligible), ("system_disable", !supported));
    }
    private Message StoreList(long type) => Of(("result", 0), ("charge_type", type),
        ("goods", content.Menus.StoreGoods.Values.Where(r => r.I("Charge_Type") == type && !r.Flag("Is_Hide")).OrderBy(r => r.I("ID")).Select(StoreGood).ToArray()));
    private List<Envelope>? StoreMenus(string name, Message request)
    {
        if (name == "CS_MONEY_CHARGE_GOODS_LIST_REQ") return [R("SC_MONEY_CHARGE_GOODS_LIST_RSP", ("result", 0))]; // No real-money products are offered by this local server.
        if (name == "CS_WORLD_SKILL_TREE_DATA_REQ") return [R("SC_WORLD_SKILL_TREE_DATA_RSP", ("result", 0),
            ("trees", content.Menus.WorldSkillNodes.Values.GroupBy(n => n.I("TreeType")).OrderBy(g => g.Key).Select(g => Of(("tree_type", g.Key), ("skill_points", 0),
                ("nodes", g.OrderBy(n => n.I("ID")).Select(n => Of(("node_id", n.I("ID")), ("level", 0))).ToArray()))).ToArray()))];
        if (name == "CS_WORLD_SKILL_TREE_UPGRADE_NODE_REQ") return [R("SC_WORLD_SKILL_TREE_UPGRADE_NODE_RSP", ("result", Unsupported))];
        if (name is not ("CS_STORE_GOODS_LIST_REQ" or "CS_STORE_GOODS_BUY_REQ")) return null;
        var type = request.I("charge_type");
        if (name == "CS_STORE_GOODS_LIST_REQ") return content.Menus.ChargeTypes.Contains(type) ? [catalog.Reply("SC_STORE_GOODS_LIST_RSP", StoreList(type))] : [R("SC_STORE_GOODS_LIST_RSP", ("result", Invalid), ("charge_type", type))];
        var id = request.I("id"); var count = request.I("num");
        Envelope Reply(int code) => R("SC_STORE_GOODS_BUY_RSP", ("result", code), ("charge_type", type), ("id", id), ("num", count));
        if (count is < 1 or > 1000 || !content.Menus.StoreGoods.TryGetValue(id, out var row) || row.I("Charge_Type") != type || row.Flag("Is_Hide")) return [Reply(Invalid)];
        if (!StoreSupported(row)) return [Reply(Unsupported)];
        try
        {
            List<Envelope> changes = [];
            db.Atomic(() =>
            {
                if (!StoreRequirement(row) || count > StoreGood(row).I("limit_count_once")) throw new ArgumentException("Store purchase requirements, balance, or holding limit are not met.");
                var cost = checked(row.I("Original_Price") * count); var quantity = checked(row.I("Item_num") * count);
                changes.AddRange(Exchange(cost == 0 ? [] : [(row.I("Currency_Param"), cost)], [(row.I("Item_Id"), quantity)], "store:" + id, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_STORE_BUY")));
                db.Execute("INSERT INTO qy_shop_purchase VALUES($p0,$p1,'store:permanent',$p2) ON CONFLICT(role,goods,period) DO UPDATE SET count=count+excluded.count", role, id, count);
            });
            var state = StoreList(type); state.Remove("result");
            return [Reply(0), .. changes, catalog.Reply("SC_STORE_GOODS_LIST_NTF", state)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
}
