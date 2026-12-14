using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class State(ProfileStore db)
{
    public const long Bot = 1;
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
