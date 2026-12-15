using System.Text;
using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class Social(Catalog catalog, State state, Quests quests, Economy economy, long role)
{
    public Message Profile { get; set; } = new();
    private const string Help = "/give all | /give all characters|weapons|currency|costumes | /give <item_id> <quantity> | /level max | /reputation max | /character max | /talent max | /constellation max | /stamina max | /unlock all | /gacha rules|overflow|claim | /worldskill points <tree_type> <balance> | /wallet | /inventory | /quest list | /battle | /battle stop";
    private const string BulkHelp = "Use /give all, /give all characters, /give all weapons, /give all currency [target], or /give all costumes.";
    private static readonly HashSet<string> Commands = ["CS_PROFILE_QUERY_REQ", "CS_FRIEND_LIST_REQ", "CS_FRIEND_RELATION_QUERY_REQ", "CS_CHAT_GET_CONV_LIST", "CS_CHAT_CREATE_CONV", "CS_CHAT_DEL_CONV", "CS_CHAT_GET_MSG_LIST", "CS_CHAT_SEND_MSG", "CS_CHAT_CLEAR_UNREAD"];
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    public Envelope Notice(string text)
    {
        state.Visible(role, true);
        return R("SC_CHAT_MSG_NTF", ("msg", state.AddMessage(role, State.Bot, role, text)));
    }
    private Message ProfileFor(long uid)
    {
        if (uid == State.Bot) return Of(("uid", State.Bot), ("name", Encoding.UTF8.GetBytes("Qyokala Bot")), ("level", 1), ("world_level", 1), ("platform_data", new Message()), ("introduction", Encoding.UTF8.GetBytes("Local server command bot. /help")));
        var p = economy.ProfileData(Profile); p["uid"] = role; p["platform_data"] = new Message(); return p;
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (!Commands.Contains(name)) return null;
        var invalid = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); var uids = request.Numbers("uid_list");
        switch (name)
        {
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
        if (parts.SequenceEqual(["/gacha", "rules"])) return (economy.GachaRulesDescription(), []);
        if (parts.SequenceEqual(["/gacha", "overflow"])) return (economy.GachaOverflowDescription(), []);
        if (parts.SequenceEqual(["/gacha", "claim"]))
        {
            var changes = economy.DeliverGachaOverflow(); return (economy.GachaOverflowDescription(), changes);
        }
        if (parts.Length == 4 && parts[0] == "/worldskill" && parts[1] == "points")
        {
            if (parts.Skip(2).Any(p => p.Length is < 1 or > 7 || !p.All(char.IsAsciiDigit)) || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var tree) || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var target)) throw new ArgumentException("Use /worldskill points <tree_type> <remaining_balance>.");
            return economy.SetWorldSkillPoints(tree, target);
        }
        var reason = catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_GM");
        if (parts.SequenceEqual(["/unlock", "all"])) return economy.UnlockAllMenus();
        if (parts.SequenceEqual(["/stamina", "max"])) return economy.MaximumStamina();
        if (parts.Length == 2 && parts[1] == "max")
        {
            var category = parts[0] switch { "/level" or "/reputation" => "level", "/character" => "characters", "/talent" => "talents", "/constellation" => "constellations", _ => null };
            if (category != null) return economy.Maximize(category);
        }
        if (parts.Length >= 2 && parts[0] == "/give" && parts[1] == "all")
        {
            var category = parts.Length == 2 ? BulkGrantCategory.All : parts[2] switch
            {
                "characters" => BulkGrantCategory.Characters,
                "weapons" => BulkGrantCategory.Weapons,
                "currency" => BulkGrantCategory.Currency,
                "costumes" => BulkGrantCategory.Costumes,
                _ => throw new ArgumentException(BulkHelp)
            };
            var target = Economy.BulkCurrencyTarget;
            if (parts.Length == 4 && category == BulkGrantCategory.Currency)
            {
                var value = parts[3];
                if (value.Length is < 1 or > 7 || !value.All(char.IsAsciiDigit) || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out target) || target is < 1 or > Economy.BulkCurrencyTarget)
                    throw new ArgumentException($"Currency target must be between 1 and {Economy.BulkCurrencyTarget}.");
            }
            else if (parts.Length > 3) throw new ArgumentException(BulkHelp);
            return economy.GiveAll(category, target);
        }
        if (parts.Length == 3 && parts[0] == "/give")
        {
            if (parts.Skip(1).Any(p => p.Length > 10 || p.Length == 0 || !p.All(char.IsAsciiDigit))) throw new ArgumentException("Use /give <item_id> <quantity>.");
            var id = long.Parse(parts[1]); var quantity = long.Parse(parts[2]); var notifications = economy.Grant(id, quantity, "gm:give", reason);
            return ($"Granted item {id}, quantity {quantity}; saved locally.", notifications);
        }
        if (parts.SequenceEqual(["/inventory"])) return ($"Local inventory: {economy.Bag().Length} stacks, {economy.Equipment().Length} equipment instances, {economy.Motives().Length} motives.", []);
        if (parts.SequenceEqual(["/wallet"])) return ("Wallet: " + string.Join(", ", economy.Wallet().Select(m => $"type {m.I("type")} = {m.I("amount")}")), []);
        if (parts[0] == "/quest") return quests.Command(parts[1..]);
        // Compatibility with the existing staged client's command extension only.
        // A clean client still needs the native combat protocol; this is not proof of combat support.
        if (parts.SequenceEqual(["/battle"])) return ("[offline-practice:enter] Attack practice mode. Use /battle stop to return.", []);
        if (parts.SequenceEqual(["/battle", "stop"])) return ("[offline-practice:leave] Exploration mode.", []);
        return ("Qyokala Bot: unknown command. " + Help, []);
    }
}
