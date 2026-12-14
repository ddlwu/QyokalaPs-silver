using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private Message[] ShopRows(long shop) => content.Systems.Shops.TryGetValue(shop, out var definition)
        ? content.Systems.Goods.Values.Where(g => definition.Numbers("GoodsGroupArray").Contains(g.I("Group"))).OrderBy(g => g.I("ID")).ToArray() : [];
    private bool ShopReady(long shop) => content.Systems.Shops.TryGetValue(shop, out var definition) && definition.I("UnlockCondition") == 0 && !definition.Flag("NeedDecSatiety") && definition.I("ElapsedTime") == 0;
    private bool GoodReady(Message row)
    {
        // Timed/refresh shops require their server schedule, which is absent from the
        // matching P_ShopRefreshTable. No reset clock or time interpretation is guessed.
        if (row.I("LimitType") != 0 || row.I("TimeType") != 0 || row.Text("StartTime").Length != 0 || row.Text("EndTime").Length != 0 || row.I("ItemNum") <= 0 || row.I("CostNum") < 0 || !content.Items.ContainsKey(row.I("CostID")) || !Supports(row.I("ItemID"), out _)) return false;
        var condition = content.Systems.Tables.Rows("p_shopgoodspreconditiontable").FirstOrDefault(c => c.I("ID") == row.I("ID"));
        if (condition == null) return true;
        var types = content.Systems.Enums.Child("ShopPrecondType");
        // Other preconditions remain visible as locked and cannot consume currency.
        for (var n = 1; n <= 3; n++)
        {
            var kind = condition.I("PrecondType" + n); if (kind == 0) continue;
            var args = condition.Numbers("Params" + n);
            if (kind != types.I("PlayerLevel") || args.Length != 1 || LevelData().I("team_level") < args[0]) return false;
        }
        return true;
    }
    private Message ShopData(long shop) => Of(("shop_id", shop), ("goods", ShopRows(shop).Select(row => Of(("id", row.I("ID")), ("money_id", row.I("CostID")), ("money_num", row.I("CostNum")), ("precond_met", ShopReady(shop) && GoodReady(row)))).ToArray()), ("next_refresh_time", 0));
    private List<Envelope>? Shops(string name, Message request)
    {
        if (name == "CS_SHOP_GOODS")
        {
            var id = request.I("shop_id"); var data = ShopData(id); data["result"] = content.Systems.Shops.ContainsKey(id) ? 0 : Invalid;
            return [catalog.Reply("SC_SHOP_GOODS", data)];
        }
        if (name == "CS_MULTI_SHOP_GOODS")
        {
            var ids = request.Numbers("shop_ids");
            if (ids.Length > 64 || ids.Distinct().Count() != ids.Length || ids.Any(id => !content.Systems.Shops.ContainsKey(id))) return [R("SC_MULTI_SHOP_GOODS", ("result", Invalid))];
            return [R("SC_MULTI_SHOP_GOODS", ("result", 0), ("shop_infos", ids.Select(ShopData).ToArray()))];
        }
        if (name != "CS_SHOP_BUY") return null;
        var shop = request.I("shop_id"); var goods = request.Rows("goods");
        Envelope Reply(int result) => R("SC_SHOP_BUY", ("result", result), ("shop_id", shop), ("goods", result == 0 ? goods : []));
        if (!ShopReady(shop) || goods.Length is < 1 or > 64 || goods.Select(g => g.I("id")).Distinct().Count() != goods.Length || goods.Any(g => g.I("num") is < 1 or > 1000)) return [Reply(Invalid)];
        var available = ShopRows(shop).ToDictionary(r => r.I("ID"));
        if (goods.Any(g => !available.TryGetValue(g.I("id"), out var row) || !GoodReady(row))) return [Reply(Unsupported)];
        List<Envelope> changes = [];
        try
        {
            db.Atomic(() =>
            {
                foreach (var requested in goods)
                {
                    var row = available[requested.I("id")]; var count = requested.I("num"); var source = $"shop:{shop}:{row.I("ID")}";
                    var cost = checked(row.I("CostNum") * count); var quantity = checked(row.I("ItemNum") * count);
                    changes.AddRange(Exchange(cost == 0 ? [] : [(row.I("CostID"), cost)], [(row.I("ItemID"), quantity)], source, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_SHOP_BUY")));
                    db.Execute("INSERT INTO qy_shop_purchase VALUES($p0,$p1,'permanent',$p2) ON CONFLICT(role,goods,period) DO UPDATE SET count=count+excluded.count", role, row.I("ID"), count);
                }
            });
            return [Reply(0), .. Batch(changes)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
}
