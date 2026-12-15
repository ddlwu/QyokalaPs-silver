using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    // Local policy: retain full-stack duplicate rewards in a durable reserve, without inventing conversion currencies.
    private bool CanReserveGachaItem(long item) => content.Items.TryGetValue(item, out var definition) && definition.I("UseType") == 0 && !definition.Flag("AutoUse") && !definition.Flag("ExpireTimeType") && definition.I("TimeLimitType") == 0 && Supports(item, out _);
    public Message[] GachaOverflow()
    {
        var rows = db.Query("SELECT item AS item_id,count FROM qy_gacha_overflow WHERE role=$p0 ORDER BY item LIMIT 4097", role);
        if (rows.Length > 4096 || rows.Any(r => !CanReserveGachaItem(r.I("item_id")) || r.I("count") is < 1 or > uint.MaxValue)) throw new ProtocolException("Stored gacha overflow is invalid");
        return rows;
    }
    public long GachaOverflowQuantity() => GachaOverflow().Sum(r => r.I("count"));
    public List<Envelope> GachaDuplicateRewards((long Item, long Count)[] rewards, string source, int reason)
    {
        List<Envelope> changes = [];
        db.Atomic(() =>
        {
            foreach (var reward in rewards)
            {
                Quantity(reward.Count);
                if (!CanReserveGachaItem(reward.Item)) { changes.AddRange(Grant(reward.Item, reward.Count, source, reason)); continue; }
                var limit = content.Items[reward.Item].I("HoldLimit"); var held = Stack(reward.Item);
                if (held < 0 || held > limit) throw new ProtocolException("Gacha duplicate stack exceeds its authored limit");
                var immediate = Math.Min(reward.Count, limit - held); var excess = reward.Count - immediate;
                if (immediate > 0) changes.AddRange(Grant(reward.Item, immediate, source, reason));
                if (excess == 0) continue;
                var prior = GachaOverflow().SingleOrDefault(r => r.I("item_id") == reward.Item)?.I("count") ?? 0;
                var next = checked(prior + excess); if (next > uint.MaxValue) throw new ArgumentException("Gacha overflow reserve reached its local quantity bound.");
                if (prior == 0 && GachaOverflow().Length >= 4096) throw new ArgumentException("Gacha overflow reserve reached its local item bound.");
                db.Execute("INSERT INTO qy_gacha_overflow VALUES($p0,$p1,$p2) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, reward.Item, next);
                Audit(source + ":overflow-reserve", reward.Item, excess, next);
            }
        });
        return Batch(changes);
    }
    public List<Envelope> DeliverGachaOverflow()
    {
        List<Envelope> changes = [];
        db.Atomic(() =>
        {
            foreach (var pending in GachaOverflow())
            {
                var item = pending.I("item_id"); var held = Stack(item); var limit = content.Items[item].I("HoldLimit");
                if (held < 0 || held > limit) throw new ProtocolException("Gacha overflow destination exceeds its authored stack limit");
                var amount = Math.Min(1_000_000, Math.Min(pending.I("count"), limit - held)); if (amount <= 0) continue;
                changes.AddRange(Grant(item, amount, "gacha-overflow:deliver", catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GACHA_REWARD")));
                var rest = pending.I("count") - amount;
                if (rest == 0) db.Execute("DELETE FROM qy_gacha_overflow WHERE role=$p0 AND item=$p1", role, item);
                else db.Execute("UPDATE qy_gacha_overflow SET count=$p0 WHERE role=$p1 AND item=$p2", rest, role, item);
                Audit("gacha-overflow:withdraw", item, -amount, rest);
            }
        });
        return Batch(changes);
    }
    public string GachaOverflowDescription()
    {
        var rows = GachaOverflow(); if (rows.Length == 0) return "Local gacha overflow reserve is empty.";
        var text = "Local gacha overflow reserve (not spendable until delivered): " + string.Join(", ", rows.Take(20).Select(r => $"{r.I("item_id")} x{r.I("count")}"));
        return text + (rows.Length > 20 ? $"; plus {rows.Length - 20} item types." : ".") + " Delivery runs when inventory room opens; /gacha claim retries it.";
    }
}
