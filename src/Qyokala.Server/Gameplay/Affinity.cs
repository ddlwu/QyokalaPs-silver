using System.Globalization;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Affinity(Catalog catalog, ProfileStore db, Content content, long role, Economy economy, Func<DateTimeOffset>? clock = null)
{
    public Action<string, Message>? Diagnostic { get; set; }
    private AffinityContent Definitions => content.Affinity;
    private string Today => (clock?.Invoke() ?? DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private int Error(string name) => catalog.Code("ENM_TEXT_AFFINITY_" + name);
    private Envelope R(string name, Message data) => catalog.Reply(name, data);
    private sealed class AffinityError(int code) : Exception("Affinity native result " + code) { public int Code { get; } = code; }
    private (string Day, long Used) Daily()
    {
        var today = Today;
        db.Execute("INSERT OR IGNORE INTO qy_affinity_day VALUES($p0,$p1,0)", role, today);
        var row = db.Query("SELECT day,used FROM qy_affinity_day WHERE role=$p0", role).Single();
        if (!DateOnly.TryParseExact(row.Text("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || row.I("used") < 0 || row.I("used") > Definitions.TotalDailyLimit)
            throw new ProtocolException("Stored affinity day is invalid");
        if (string.CompareOrdinal(today, row.Text("day")) > 0) { db.Execute("UPDATE qy_affinity_day SET day=$p0,used=0 WHERE role=$p1", today, role); return (today, 0); }
        return (row.Text("day"), row.I("used"));
    }
    private Message Character(long uid)
    {
        var owned = db.Query("SELECT character FROM qy_character WHERE role=$p0 AND instance=$p1", role, uid).SingleOrDefault();
        if (owned == null || !Definitions.Characters.Contains(owned.I("character"))) throw new AffinityError(Error("INVALID_CHARUID"));
        return owned;
    }
    private Message Read(long uid)
    {
        var character = Character(uid).I("character"); var day = Daily();
        var first = Of(("char_uid", uid), ("level", 1), ("exp", 0), ("claimed_reward_level", 0), ("total_gift_count", 0), ("red_point_info", new Message()));
        db.Execute("INSERT OR IGNORE INTO qy_affinity VALUES($p0,$p1,$p2,$p3,0,0)", role, uid, catalog.Encode("msg.AffinityInfo", first), day.Day);
        var row = db.Query("SELECT data,day,used,gift_exp FROM qy_affinity WHERE role=$p0 AND uid=$p1", role, uid).Single();
        var data = catalog.Decode("msg.AffinityInfo", row.Bytes("data"));
        if (data.I("char_uid") != uid || !Definitions.Levels.TryGetValue((character, data.I("level")), out var level) || data.I("exp") < 0 ||
            level.I("Exp") == 0 && data.I("exp") != 0 || level.I("Exp") > 0 && data.I("exp") >= level.I("Exp") ||
            data.I("claimed_reward_level") < 0 || data.I("claimed_reward_level") > data.I("level") || data.I("total_gift_count") < 0 ||
            row.I("used") < 0 || row.I("used") > Definitions.CharacterDailyLimit || row.I("gift_exp") < 0 || row.I("gift_exp") >= Definitions.ReturnGiftThreshold ||
            !DateOnly.TryParseExact(row.Text("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || string.CompareOrdinal(row.Text("day"), day.Day) > 0)
            throw new ProtocolException("Stored affinity state differs from authored bounds");
        ValidateReads(data, character);
        var used = row.I("used");
        if (row.Text("day") != day.Day) { db.Execute("UPDATE qy_affinity SET day=$p0,used=0 WHERE role=$p1 AND uid=$p2", day.Day, role, uid); used = 0; }
        data["remaining_day_gift_cnt"] = Definitions.CharacterDailyLimit - used; data["remaining_extra_day_gift_cnt"] = 0L;
        return data;
    }
    private void Save(Message data) => db.Execute("UPDATE qy_affinity SET data=$p0 WHERE role=$p1 AND uid=$p2", catalog.Encode("msg.AffinityInfo", data), role, data.I("char_uid"));
    private Message[] Owned() => db.Query("SELECT instance,character FROM qy_character WHERE role=$p0 ORDER BY instance LIMIT 257", role)
        .Where(r => Definitions.Characters.Contains(r.I("character"))).Select(r => Read(r.I("instance"))).ToArray();
    private Message[] QuotaRows()
    {
        var rows = db.Query("SELECT type,task,action,character,remaining,given FROM qy_affinity_task_gift WHERE role=$p0 ORDER BY type,task,action LIMIT 4097", role);
        if (rows.Length > 4096) throw new ProtocolException("Stored affinity quest quota count exceeds bound");
        foreach (var row in rows)
        {
            var action = content.Action(row.I("type"), row.I("action"));
            if (action?.I("server_target_type") != 53 || content.Step(row.I("type"), action.I("origin_step"))?.I("origin_task_id") != row.I("task") ||
                !Definitions.Characters.Contains(row.I("character")) || action.Text("server_param1") != row.I("character").ToString(CultureInfo.InvariantCulture) ||
                row.I("remaining") < 0 || row.I("given") < 0 || action.Text("server_param2") != checked(row.I("remaining") + row.I("given")).ToString(CultureInfo.InvariantCulture))
                throw new ProtocolException("Stored affinity quest quota differs from its authored source");
        }
        return rows;
    }
    private Message[] Quotas() => QuotaRows().GroupBy(r => r.I("character")).OrderBy(g => g.Key).Select(g => Of(("char_id", g.Key), ("cnt", g.Sum(r => r.I("remaining"))))).ToArray();
    private Message Snapshot() => Of(("affinity_list", Owned()), ("total_remaining_day_gift_cnt", Definitions.TotalDailyLimit - Daily().Used), ("task_gift_quota_list", Quotas()), ("daily_invite_remaining_cnt", 0));
    public List<Envelope> GrantQuestQuota(long kind, long task, long action, long character, long count)
    {
        var definition = content.Action(kind, action);
        if (!Definitions.Characters.Contains(character) || count is < 1 or > 100 || definition?.I("server_target_type") != 53 || content.Step(kind, definition.I("origin_step"))?.I("origin_task_id") != task ||
            definition.Text("server_param1") != character.ToString(CultureInfo.InvariantCulture) || definition.Text("server_param2") != count.ToString(CultureInfo.InvariantCulture))
            throw new ArgumentException("Authored affinity gift quota is invalid.");
        var changed = db.Execute("INSERT OR IGNORE INTO qy_affinity_task_gift VALUES($p0,$p1,$p2,$p3,$p4,$p5,0)", role, kind, task, action, character, count);
        _ = QuotaRows();
        return changed == 0 ? [] : [R("SC_AFFINITY_INFO_UPDATE_NTF", Snapshot())];
    }
    public bool HasQuestGift(long kind, long task, long character) => QuotaRows().Any(r => r.I("type") == kind && r.I("task") == task && r.I("character") == character && r.I("given") > 0);
    private List<Envelope> Gift(Message request)
    {
        var uid = request.I("char_uid"); var data = Read(uid); var character = Character(uid).I("character"); var items = request.Rows("items");
        if (request.Flag("is_invite")) throw new ArgumentException("Affinity invite session validation is unavailable; no gift is consumed.");
        if (items.Length is < 1 or > 128 || items.Select(i => i.I("item_id")).Distinct().Count() != items.Length) throw new ArgumentException("Gift list is empty, duplicated or exceeds bounds.");
        long count = 0, gain = 0;
        foreach (var item in items)
        {
            var quantity = item.I("count");
            if (quantity is < 1 or > 10000 || !Definitions.Gifts.TryGetValue(item.I("item_id"), out var definition)) throw new ArgumentException("Gift identity or quantity is invalid.");
            var limits = definition.Numbers("LimitCharacters");
            if (limits.Length != 0 && !limits.Contains(character)) throw new AffinityError(Error("GIFT_CHARACTER_LIMITED"));
            count = checked(count + quantity);
            gain = checked(gain + quantity * (definition.I("BasicValue") + (definition.Numbers("PreferCharacters").Contains(character) ? definition.I("ExtraValue") : 0)));
        }
        var quota = QuotaRows().Where(r => r.I("character") == character && r.I("remaining") > 0).ToArray();
        var free = Math.Min(count, quota.Sum(q => q.I("remaining"))); var normal = count - free; var day = Daily();
        if (normal > Definitions.TotalDailyLimit - day.Used) throw new AffinityError(Error("NOT_ENOUGH_TOTAL_GIFT_CNT"));
        if (normal > data.I("remaining_day_gift_cnt")) throw new AffinityError(Error("NOT_ENOUGH_GIFT_CNT"));
        var oldGiftExp = db.Query("SELECT gift_exp FROM qy_affinity WHERE role=$p0 AND uid=$p1", role, uid).Single().I("gift_exp");
        // The return-drop threshold is authored; its award/reset semantics are not recovered.
        if (checked(oldGiftExp + gain) >= Definitions.ReturnGiftThreshold) throw new ArgumentException("Gift reaches an unresolved return-gift threshold; no items or quota are consumed.");
        var level = data.I("level"); var exp = checked(data.I("exp") + gain);
        for (var pass = 0; pass < 256; pass++)
        {
            var definition = Definitions.Levels[(character, level)]; var required = definition.I("Exp");
            if (required == 0) throw new AffinityError(Error("STAGE_MAX_LEVEL"));
            if (exp < required) break;
            if (definition.I("BreakTaskId") != 0 || !Definitions.Levels.ContainsKey((character, level + 1))) throw new AffinityError(Error("STAGE_MAX_LEVEL"));
            exp -= required; level++;
            if (Definitions.Levels[(character, level)].I("Exp") == 0) { exp = 0; break; }
        }
        var changes = economy.QuestItems(items.Select(i => (i.I("item_id"), i.I("count"))).ToArray(), false, "affinity-gift:" + uid);
        var remaining = free;
        foreach (var q in quota)
        {
            var used = Math.Min(remaining, q.I("remaining")); if (used == 0) break;
            db.Execute("UPDATE qy_affinity_task_gift SET remaining=remaining-$p0,given=given+$p0 WHERE role=$p1 AND type=$p2 AND task=$p3 AND action=$p4", used, role, q.I("type"), q.I("task"), q.I("action")); remaining -= used;
        }
        data["level"] = level; data["exp"] = exp; data["total_gift_count"] = checked(data.I("total_gift_count") + count); Save(data);
        db.Execute("UPDATE qy_affinity SET used=used+$p0,gift_exp=gift_exp+$p1 WHERE role=$p2 AND uid=$p3", normal, gain, role, uid);
        db.Execute("UPDATE qy_affinity_day SET used=used+$p0 WHERE role=$p1", normal, role);
        var after = Read(uid); var taskQuota = Quotas().FirstOrDefault(q => q.I("char_id") == character)?.I("cnt") ?? 0;
        Diagnostic?.Invoke("AFFINITY_GIFT_COMMITTED", Of(("char_uid", uid), ("character_id", character), ("item_count", count), ("affinity_gain", gain), ("quest_quota_used", free), ("ordinary_quota_used", normal), ("level", level)));
        return [R("SC_RES_AFFINITY_GIFT", Of(("result", 0), ("affinity_info", after), ("total_remaining_day_gift_cnt", Definitions.TotalDailyLimit - Daily().Used), ("items", Array.Empty<Message>()), ("task_gift_cnt", taskQuota))), .. changes];
    }
    private List<Envelope> Reward(Message request)
    {
        var uid = request.I("char_uid"); var data = Read(uid); var character = Character(uid).I("character"); var claimed = data.I("claimed_reward_level");
        if (claimed >= data.I("level")) throw new AffinityError(Error("ALREADY_CLAIMED"));
        var rewards = Enumerable.Range(checked((int)claimed + 1), checked((int)(data.I("level") - claimed))).SelectMany(level => Definitions.Levels[(character, level)].List("Reward").Select(v => EconomyContent.ParseItem((string)v))).ToArray();
        var changes = rewards.Length == 0 ? [] : economy.QuestItems(rewards, true, "affinity-level-reward:" + uid);
        data["claimed_reward_level"] = data.I("level"); Save(data);
        return [R("SC_RES_AFFINITY_REWARD", Of(("result", 0), ("affinity_info", data), ("items", rewards.Select(p => Of(("item_id", p.Item), ("count", p.Count))).ToArray()))), .. changes];
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name is not ("CS_REQ_AFFINITY_INFO" or "CS_REQ_AFFINITY_GIFT" or "CS_REQ_AFFINITY_REWARD" or "CS_REQ_AFFINITY_READ_STAGE" or "CS_REQ_AFFINITY_READ_INTEL" or "CS_REQ_AFFINITY_READ_VOICE")) return null;
        List<Envelope> result = [];
        try
        {
            db.Atomic(() =>
            {
                if (name == "CS_REQ_AFFINITY_INFO") { var info = Snapshot(); info["result"] = 0; result = [R("SC_RES_AFFINITY_INFO", info)]; }
                else result = name switch { "CS_REQ_AFFINITY_GIFT" => Gift(request), "CS_REQ_AFFINITY_REWARD" => Reward(request), _ => MarkRead(name, request) };
            });
        }
        catch (Exception e) when (e is AffinityError or ArgumentException or OverflowException)
        {
            var code = e is AffinityError error ? error.Code : catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
            Diagnostic?.Invoke("AFFINITY_OPERATION_REJECTED", Of(("operation", name), ("char_uid", request.I("char_uid")), ("result", code), ("reason", e.Message)));
            result = [R(name.Replace("CS_REQ_", "SC_RES_", StringComparison.Ordinal), Of(("result", code)))];
        }
        return result;
    }
}
