using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class State(ProfileStore db, Content content)
{
    public const long Bot = 1;
    public Message[] Items(long role) => db.Query("SELECT item,count FROM offline_inventory WHERE role=$p0 AND count>0 ORDER BY item", role).Select(r => Of(("item_id", r.I("item")), ("item_num", r.I("count")))).ToArray();
    public Message Give(long role, long id, long count)
    {
        if (!content.Items.TryGetValue(id, out var definition) || count is <= 0 or > 1_000_000) throw new ArgumentException("Unknown item ID or quantity outside the 1-1000000 range.");
        var limit = definition.I("HoldLimit"); if (limit is <= 0 or > uint.MaxValue) throw new ArgumentException("This item's inventory limit is unknown.");
        Message? result = null;
        db.Atomic(() =>
        {
            var current = db.Query("SELECT count FROM offline_inventory WHERE role=$p0 AND item=$p1", role, id).FirstOrDefault()?.I("count") ?? 0;
            if (current > limit || count > limit - current) throw new ArgumentException("Quantity exceeds the item's HoldLimit: " + limit);
            db.Execute("INSERT INTO offline_inventory VALUES($p0,$p1,$p2) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, id, current + count);
            result = Of(("item_id", id), ("item_num", current + count), ("is_new", current == 0));
        }); return result!;
    }
    public Message[] GiveAll(long role)
    {
        List<Message> changes = [];
        db.Atomic(() =>
        {
            var owned = Items(role).ToDictionary(r => r.I("item_id"), r => r.I("item_num"));
            foreach (var (id, definition) in content.Items.OrderBy(p => p.Key))
            {
                var limit = definition.I("HoldLimit"); if (limit is <= 0 or > uint.MaxValue) throw new ProtocolException("Item HoldLimit unavailable");
                var current = owned.GetValueOrDefault(id); var desired = Math.Max(current, Math.Min(999, limit));
                if (current == desired) continue;
                db.Execute("INSERT INTO offline_inventory VALUES($p0,$p1,$p2) ON CONFLICT(role,item) DO UPDATE SET count=excluded.count", role, id, desired);
                changes.Add(Of(("item_id", id), ("item_num", desired), ("is_new", current == 0)));
            }
        }); return changes.ToArray();
    }
    public void SeedBot(long role)
    {
        db.Atomic(() =>
        {
            if (db.Query("SELECT 1 FROM offline_chat_conversation WHERE role=$p0 AND peer=$p1", role, Bot).Length != 0) return;
            db.Execute("INSERT INTO offline_chat_conversation(role,peer) VALUES($p0,$p1)", role, Bot); AddMessage(role, Bot, role, "Qyokala Bot is ready. Type /help or /give all.");
        });
    }
    public Message AddMessage(long role, long sender, long receiver, string text, long kind = 1, long emoji = 0)
    {
        var sent = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        db.Execute("INSERT INTO offline_chat_message(role,sender,receiver,kind,content,emoji,sent) VALUES($p0,$p1,$p2,$p3,$p4,$p5,$p6)", role, sender, receiver, kind, text, emoji, sent);
        var seq = db.Query("SELECT last_insert_rowid() AS id")[0].I("id");
        return Of(("seq", seq), ("sender_role_id", sender), ("receiver_role_id", receiver), ("msg_type", kind), ("content", text), ("emoji_id", emoji), ("send_time", sent));
    }
    public Message Conversation(long role)
    {
        var read = db.Query("SELECT read_seq FROM offline_chat_conversation WHERE role=$p0 AND peer=$p1", role, Bot).FirstOrDefault()?.I("read_seq") ?? 0;
        var last = db.Query("SELECT COALESCE(MAX(seq),0) AS seq, COALESCE(MAX(sent),0) AS sent FROM offline_chat_message WHERE role=$p0", role)[0];
        return Of(("peer_role_id", Bot), ("last_recv_seq", last.I("seq")), ("last_read_seq", read), ("last_msg_time", last.I("sent")));
    }
    public (Message[] Rows, bool More) Messages(long role, long before, long count)
    {
        count = Math.Clamp(count == 0 ? 30 : count, 1, 100);
        var rows = db.Query("SELECT seq,sender AS sender_role_id,receiver AS receiver_role_id,kind AS msg_type,content,emoji AS emoji_id,sent AS send_time FROM offline_chat_message WHERE role=$p0 AND ($p1=0 OR seq<$p1) ORDER BY seq DESC LIMIT $p2", role, before, count + 1);
        return (rows.Take((int)count).Reverse().ToArray(), rows.Length > count);
    }
    public void Visible(long role, bool visible) => db.Execute("UPDATE offline_chat_conversation SET visible=$p0 WHERE role=$p1 AND peer=$p2", visible ? 1 : 0, role, Bot);
    public bool Visible(long role) => db.Query("SELECT visible FROM offline_chat_conversation WHERE role=$p0 AND peer=$p1", role, Bot).FirstOrDefault()?.I("visible") == 1;
    public long ClearUnread(long role)
    {
        var last = Conversation(role).I("last_recv_seq"); db.Execute("UPDATE offline_chat_conversation SET read_seq=$p0 WHERE role=$p1 AND peer=$p2", last, role, Bot); return last;
    }
}
