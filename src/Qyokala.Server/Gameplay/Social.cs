using System.Text;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class Social(Catalog catalog, State state, Quests quests, long role)
{
    public Message Profile { get; set; } = new();
    private const string Help = "/give all | /give <item_id> <jumlah> | /inventory | /quest list | /battle | /battle stop";
    private static readonly HashSet<string> Commands = ["CS_PROFILE_QUERY_REQ", "CS_FRIEND_LIST_REQ", "CS_FRIEND_RELATION_QUERY_REQ", "CS_CHAT_GET_CONV_LIST", "CS_CHAT_CREATE_CONV", "CS_CHAT_DEL_CONV", "CS_CHAT_GET_MSG_LIST", "CS_CHAT_SEND_MSG", "CS_CHAT_CLEAR_UNREAD", "CS_ITEM_BAG_GET_LIST"];
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private Message ProfileFor(long uid)
    {
        if (uid == State.Bot) return Of(("uid", State.Bot), ("name", Encoding.UTF8.GetBytes("Qyokala Bot")), ("level", 1), ("world_level", 1), ("platform_data", new Message()), ("introduction", Encoding.UTF8.GetBytes("Local server command bot. /help")));
        var p = Profile.Copy(); p["uid"] = role; p["platform_data"] = new Message(); return p;
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (!Commands.Contains(name)) return null;
        var invalid = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); var uids = request.Numbers("uid_list");
        switch (name)
        {
            case "CS_ITEM_BAG_GET_LIST": return [R("SC_ITEM_BAG_GET_LIST", ("result", 0), ("items", state.Items(role)))];
            case "CS_PROFILE_QUERY_REQ":
                if (uids.Length > 64) return [R("SC_PROFILE_QUERY_RSP", ("result", invalid))];
                return [R("SC_PROFILE_QUERY_RSP", ("result", 0), ("query_result_list", uids.Distinct().Select(uid => Of(("result", uid == role || uid == State.Bot ? 0 : invalid), ("profile_data", uid == role || uid == State.Bot ? ProfileFor(uid) : Of(("uid", uid))))).ToArray()))];
            case "CS_FRIEND_LIST_REQ": return [R("SC_FRIEND_LIST_RSP", ("result", 0), ("friend_list", new[] { Of(("profile_data", ProfileFor(State.Bot)), ("is_online", true)) }))];
            case "CS_FRIEND_RELATION_QUERY_REQ":
                if (uids.Length > 64) return [R("SC_FRIEND_RELATION_QUERY_RSP", ("result", invalid))];
                return [R("SC_FRIEND_RELATION_QUERY_RSP", ("result", 0), ("relation_list", uids.Distinct().Where(uid => uid != 0).Select(uid => Of(("uid", uid), ("relation_flags", uid == role ? 16 : uid == State.Bot ? 1 : 0))).ToArray()))];
            case "CS_CHAT_GET_CONV_LIST": return [R("SC_CHAT_GET_CONV_LIST", ("convs", state.Visible(role) ? new[] { state.Conversation(role) } : Array.Empty<Message>()))];
        }
        var response = name.Replace("CS_", "SC_", StringComparison.Ordinal); var peer = request.I("peer_role_id");
        if (peer != State.Bot)
        {
            var fields = Of(("result", catalog.Code("ENM_TEXT_CHAT_TARGET_INVALID"))); if (name != "CS_CHAT_CREATE_CONV") fields["peer_role_id"] = peer; return [catalog.Reply(response, fields)];
        }
        switch (name)
        {
            case "CS_CHAT_CREATE_CONV": state.Visible(role, true); return [R(response, ("result", 0), ("conv", state.Conversation(role)))];
            case "CS_CHAT_DEL_CONV": state.Visible(role, false); return [R(response, ("result", 0), ("peer_role_id", peer))];
            case "CS_CHAT_GET_MSG_LIST": var messages = state.Messages(role, request.I("from_seq"), request.I("count")); return [R(response, ("result", 0), ("peer_role_id", peer), ("msgs", messages.Rows), ("has_more", messages.More))];
            case "CS_CHAT_CLEAR_UNREAD": return [R(response, ("result", 0), ("peer_role_id", peer), ("last_read_seq", state.ClearUnread(role)))];
        }
        var text = request.Text("content");
        if (request.I("msg_type") != 1 || string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > 1024) return [R(response, ("result", catalog.Code("ENM_TEXT_CHAT_CONTENT_INVALID")), ("peer_role_id", peer))];
        state.Visible(role, true); var outgoing = state.AddMessage(role, role, peer, text); List<Envelope> replies = [R(response, ("result", 0), ("peer_role_id", peer), ("msg", outgoing))];
        (string Text, List<Envelope> Notifications) result;
        try { result = Command(text.Trim()); } catch (ArgumentException e) { result = (e.Message, []); }
        replies.AddRange(result.Notifications); var incoming = state.AddMessage(role, peer, role, result.Text); replies.Add(R("SC_CHAT_MSG_NTF", ("msg", incoming))); return replies;
    }
    private (string Text, List<Envelope> Notifications) Command(string text)
    {
        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts[0] == "/help") return (Help, []);
        var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        if (parts.SequenceEqual(["/give", "all"]))
        {
            var changes = state.GiveAll(role); var notifications = changes.Chunk(128).Select(items => R("SC_ITEM_BAG_CHANGE_NTF", ("reason", reason), ("items", items))).ToList();
            return ($"/give all: {changes.Length} item diperbarui. Maksimal 999 per ID, mengikuti HoldLimit; tersimpan lokal.", notifications);
        }
        if (parts.Length == 3 && parts[0] == "/give")
        {
            if (parts.Skip(1).Any(p => p.Length > 10 || p.Length == 0 || !p.All(char.IsAsciiDigit))) throw new ArgumentException("Gunakan /give <item_id> <jumlah>.");
            var item = state.Give(role, long.Parse(parts[1]), long.Parse(parts[2])); return ($"Item {item.I("item_id")}: jumlah sekarang {item.I("item_num")}.", [R("SC_ITEM_BAG_CHANGE_NTF", ("reason", reason), ("items", new[] { item }))]);
        }
        if (parts.SequenceEqual(["/inventory"])) return ($"Inventori lokal: {state.Items(role).Length} ID item.", []);
        if (parts[0] == "/quest") return quests.Command(parts[1..]);
        // Compatibility with the existing staged client's command extension only.
        // A clean client still needs the native combat protocol; this is not proof of combat support.
        if (parts.SequenceEqual(["/battle"])) return ("[offline-practice:enter] Mode latihan serangan. Gunakan /battle stop untuk kembali.", []);
        if (parts.SequenceEqual(["/battle", "stop"])) return ("[offline-practice:leave] Mode eksplorasi.", []);
        return ("Qyokala Bot: perintah tidak dikenal. " + Help, []);
    }
}
