using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class Letters(Catalog catalog, ProfileStore db, Content content, long role, Economy assets)
{
    public Func<long, long, List<Envelope>>? BeginQuest { get; set; }
    public Action<string, Message>? Diagnostic { get; set; }
    private int State(string name) => catalog.Enum("EnmLetterState", "ENM_LETTER_STATE_" + name);
    private int Error(string name) => catalog.Code("ENM_TEXT_LETTER_" + name);
    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    private Message? Owned(long id)
    {
        if (!content.Letters.Letters.ContainsKey(id)) throw new ArgumentException("Authored letter is unavailable.");
        var row = db.Query("SELECT data FROM qy_letter WHERE role=$p0 AND id=$p1", role, id).SingleOrDefault();
        if (row == null) return null;
        var data = catalog.Decode("msg.LetterData", row.Bytes("data"));
        var definition = content.Letters.Letters[id];
        if (data.I("id") != id || data.I("state") < State("UNREAD") || data.I("state") > State("REPLIED") ||
            new[] { "recv_time", "read_time", "reply_time" }.Any(k => data.I(k) < 0 || data.I(k) > uint.MaxValue) ||
            data.I("read_time") != 0 && data.I("read_time") < data.I("recv_time") || data.I("reply_time") != 0 && data.I("reply_time") < data.I("read_time"))
            throw new ProtocolException("Stored letter state is invalid");
        var state = data.I("state"); var optionId = data.I("option_id"); var items = data.Rows("commit_items");
        if (state == State("UNREAD") && (data.I("read_time") != 0 || data.I("reply_time") != 0) ||
            state >= State("READ") && data.I("read_time") == 0 ||
            state != State("REPLIED") && (optionId != 0 || items.Length != 0 || data.I("reply_time") != 0) ||
            data.Flag("is_rewarded") && (state < State("READ") || definition.List("Reward").Length == 0))
            throw new ProtocolException("Stored letter progress fields contradict its state");
        if (state == State("REPLIED"))
        {
            if (data.I("reply_time") == 0 || !content.Letters.Options.TryGetValue((definition.I("ReplyTemp"), optionId), out var option) ||
                option.I("OptionType") == 1 && items.Length != 0 || option.I("OptionType") == 2 && !SameItems(items, option.List("CommitItem").Select(v => EconomyContent.ParseItem((string)v)).Select(p => Of(("item_id", p.Item), ("count", p.Count))).ToArray()))
                throw new ProtocolException("Stored letter reply differs from its authored option");
        }
        return data;
    }
    private void Save(Message data) => db.Execute("INSERT INTO qy_letter VALUES($p0,$p1,$p2) ON CONFLICT(role,id) DO UPDATE SET data=excluded.data", role, data.I("id"), catalog.Encode("msg.LetterData", data));
    public bool Read(long id) => Owned(id)?.I("state") >= State("READ");
    public bool Replied(long id, long option)
    {
        var definition = content.Letters.Letters.GetValueOrDefault(id) ?? throw new ArgumentException("Authored letter is unavailable.");
        if (option < 0 || option != 0 && !content.Letters.Options.ContainsKey((definition.I("ReplyTemp"), option))) throw new ArgumentException("Authored letter reply option is unavailable.");
        var owned = Owned(id);
        return owned?.I("state") == State("REPLIED") && (option == 0 || owned.I("option_id") == option);
    }
    public List<Envelope> DeliverQuestLetters()
    {
        List<Envelope> output = [];
        var received = db.Query("SELECT id FROM qy_letter WHERE role=$p0 LIMIT 4097", role).Select(r => r.I("id")).ToHashSet();
        var tasks = db.Query("SELECT type,task FROM offline_quest WHERE role=$p0 LIMIT 2049", role).Select(r => (r.I("type"), r.I("task"))).ToHashSet();
        if (received.Count > 4096 || tasks.Count > 2048) throw new ProtocolException("Quest letter trigger state exceeds bound");
        // Mapping is derived from authored self-referential OpenLetterUI quests. Other trigger events remain gated.
        foreach (var definition in content.Letters.Letters.Values.Where(r => r.I("Event") == 3 && r.I("Delay") == 0))
        {
            var args = definition.Numbers("TriggerIntArgs"); var id = definition.I("ID");
            if (args.Length != 2 || !tasks.Contains((args[0], args[1])) || received.Contains(id)) continue;
            var letter = Of(("id", id), ("state", State("UNREAD")), ("recv_time", Now)); Save(letter);
            output.Add(catalog.Reply("SC_LETTER_RECV_NTF", Of(("letter_data", letter))));
            Diagnostic?.Invoke("QUEST_LETTER_DELIVERED", Of(("letter_id", id), ("task_type", args[0]), ("task_id", args[1]), ("verification", "derived trigger; runtime verification pending")));
        }
        return output;
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name is not ("CS_LETTER_ALL_REQ" or "CS_LETTER_READ_REQ" or "CS_LETTER_REPLY_REQ" or "CS_LETTER_GET_REWARD_REQ" or "CS_LETTER_MARK_PAGE_OPENED_REQ")) return null;
        List<Envelope> notifications = DeliverQuestLetters();
        var response = name.Replace("CS_", "SC_", StringComparison.Ordinal).Replace("_REQ", "_RSP", StringComparison.Ordinal);
        var id = request.I("letter_id"); var result = 0; var reply = Of(("result", 0), ("letter_id", id));
        if (name == "CS_LETTER_ALL_REQ")
        {
            var letters = db.Query("SELECT id FROM qy_letter WHERE role=$p0 ORDER BY id LIMIT 4097", role);
            if (letters.Length > 4096) throw new ProtocolException("Stored letter count exceeds bound");
            return [catalog.Reply(response, Of(("result", 0), ("letter_datas", letters.Select(r => Owned(r.I("id"))!).ToArray()), ("has_opened_page", db.Setting("letter_page_" + role).Length != 0)))];
        }
        if (name == "CS_LETTER_MARK_PAGE_OPENED_REQ")
        {
            db.SetSetting("letter_page_" + role, [1]);
            return [catalog.Reply(response, Of(("result", 0))), .. notifications];
        }
        if (!content.Letters.Letters.TryGetValue(id, out var definition)) result = Error("NOT_EXIST");
        else
        {
            var owned = Owned(id);
            if (owned == null) result = Error("NOT_RECV");
            else
            {
                try
                {
                    List<Envelope> committed = [];
                    db.Atomic(() =>
                    {
                        if (name == "CS_LETTER_READ_REQ")
                        {
                            if (owned.I("state") == State("UNREAD")) { owned["state"] = State("READ"); owned["read_time"] = Math.Max(Now, owned.I("recv_time")); Save(owned); }
                        }
                        else if (name == "CS_LETTER_REPLY_REQ")
                        {
                            var optionId = request.I("option_id"); var items = request.Rows("commit_items");
                            if (!content.Letters.Options.TryGetValue((definition.I("ReplyTemp"), optionId), out var option)) { result = Error("OPTION_NOT_EXIST"); return; }
                            if (owned.I("state") == State("REPLIED"))
                            {
                                if (owned.I("option_id") != optionId || !SameItems(items, owned.Rows("commit_items"))) result = Error("ALREADY_REPLIED");
                                return;
                            }
                            if (owned.I("state") != State("READ")) { result = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); return; }
                            if (option.I("OptionType") == 3 || option.I("Event") is not (0 or 2))
                                throw new ArgumentException("Letter affinity submission or trigger requires an unrecovered native contract.");
                            var expected = option.List("CommitItem").Select(v => EconomyContent.ParseItem((string)v)).ToArray();
                            if (option.I("OptionType") == 1 && items.Length != 0 || option.I("OptionType") == 2 && !SameItems(items, expected.Select(p => Of(("item_id", p.Item), ("count", p.Count))).ToArray()))
                            { result = Error("NOT_ALLOW_ITEM"); return; }
                            if (expected.Length > 0) committed.AddRange(assets.QuestItems(expected, false, $"letter-reply:{id}:{optionId}"));
                            if (option.I("Event") == 2)
                            {
                                var args = option.Numbers("TriggerIntArgs");
                                if (args.Length != 2 || BeginQuest == null) throw new ArgumentException("Letter quest trigger parameters are unavailable.");
                                committed.AddRange(BeginQuest(args[0], args[1]));
                            }
                            owned["state"] = State("REPLIED"); owned["reply_time"] = Math.Max(Now, owned.I("read_time")); owned["option_id"] = optionId;
                            owned["commit_items"] = items.Cast<object>().ToArray(); Save(owned);
                        }
                        else
                        {
                            var rewards = definition.List("Reward").Select(v => EconomyContent.ParseItem((string)v)).ToArray();
                            if (rewards.Length == 0) { result = Error("NOT_EXIST_REWARD"); return; }
                            if (owned.Flag("is_rewarded")) return;
                            if (owned.I("state") < State("READ")) { result = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); return; }
                            if (definition.I("ReplyTemp") != 0 && owned.I("state") != State("REPLIED")) { result = Error("NOT_REPLIED"); return; }
                            committed.AddRange(assets.QuestItems(rewards, true, "letter-reward:" + id)); owned["is_rewarded"] = true; Save(owned);
                        }
                    });
                    if (result == 0) notifications.AddRange(committed);
                }
                catch (Exception e) when (e is ArgumentException or OverflowException)
                {
                    result = catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
                    Diagnostic?.Invoke("LETTER_OPERATION_PENDING", Of(("letter_id", id), ("operation", name), ("reason", e.Message)));
                }
                if (name == "CS_LETTER_REPLY_REQ") reply["letter_data"] = Owned(id)!;
            }
        }
        reply["result"] = result;
        return [catalog.Reply(response, reply), .. notifications];
    }
    private static bool SameItems(Message[] a, Message[] b) => a.Length <= 128 && b.Length <= 128 && a.Length == b.Length &&
        a.All(p => p.I("item_id") > 0 && p.I("count") > 0) && a.Select(p => p.I("item_id")).Distinct().Count() == a.Length &&
        a.OrderBy(p => p.I("item_id")).Select(p => (p.I("item_id"), p.I("count"))).SequenceEqual(b.OrderBy(p => p.I("item_id")).Select(p => (p.I("item_id"), p.I("count"))));
}
