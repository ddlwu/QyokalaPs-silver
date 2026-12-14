using System.Globalization;
using System.Text.Json;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class CityActivities(Catalog catalog, ProfileStore db, Content content, Economy economy, long role, Func<DateTimeOffset>? clock = null, Action<string, Message>? diagnostic = null)
{
    private DateTimeOffset Now => clock?.Invoke() ?? DateTimeOffset.UtcNow;
    private int Invalid => catalog.Code("ENM_TEXT_PARAM_NOT_VALID");
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private bool Offered(long id) => content.Events.SignInRewards.ContainsKey(id) || content.Events.PermanentTaskActivities && content.Systems.Tables.Rows("p_activitytaskgrouptable").Any(r => r.I("ActivityId") == id && r.I("ResetDuration") == 0 && r.I("UnlockTimeOffset") == 0);
    private Message List() => Of(("activity_infos", content.Events.Activities.Values.Where(r => Offered(r.I("ID"))).OrderByDescending(r => r.I("SortID")).ThenBy(r => r.I("ID")).Select(row =>
        Of(("activity_id", row.I("ID")), ("activity_type", row.I("Type")), ("start_time", 0), ("end_time", 0),
            ("state", catalog.Enum("EnmActivityState", "ENM_ACTIVITY_STATE_RUNNING")), ("sort_id", row.I("SortID")),
            ("show_permanent_in_limited_tab", row.I("ShowUnlimitedActivityInLimitedTab")), ("lock_display", row.I("LockDisplay")), ("feature_lock", row.I("FeatureLock")))).ToArray()));
    private string SignInKey(long activity) => "signin_attendance_" + role + "_" + activity;
    private long Attendance(long activity, int maximum)
    {
        var key = SignInKey(activity); var bytes = db.Setting(key); var state = bytes.Length == 0 ? new Message() : Message.Json(bytes);
        var days = state.I("days"); var previous = state.Text("date");
        if (days < 0 || days > maximum || previous.Length != 0 && !DateOnly.TryParseExact(previous, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new ProtocolException("Stored sign-in attendance is invalid");
        var today = Now.ToOffset(TimeSpan.FromMinutes(content.Events.ResetOffsetMinutes)).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        // Local policy: observing a new date accrues one day, with no catch-up for absent dates.
        if (days < maximum && string.CompareOrdinal(today, previous) > 0)
        {
            days++; db.SetSetting(key, JsonSerializer.SerializeToUtf8Bytes(Of(("days", days), ("date", today))));
        }
        return days;
    }
    private HashSet<long> Claimed(long activity) => db.Query("SELECT id FROM qy_unlock WHERE role=$p0 AND kind=$p1", role, "signin_" + activity).Select(r => r.I("id")).ToHashSet();
    private Message Data(long activity, Message[] rewards)
    {
        var days = Attendance(activity, rewards.Length); var claimed = Claimed(activity);
        return Of(("activity_id", activity), ("signin_datas", rewards.Select(r => Of(("day", r.I("Day")), ("is_signed_in", r.I("Day") <= days), ("has_claimed", claimed.Contains(r.I("Day"))))).ToArray()),
            ("reward_confs", rewards.Select(r => Of(("day", r.I("Day")), ("items", r.List("Items").Cast<string>().Select(EconomyContent.ParseItem).Select(i => Of(("item_id", i.Item), ("count", i.Count))).ToArray()))).ToArray()));
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name is not ("CS_ACTIVITY_LIST_REQ" or "CS_ACTIVITY_UNLOCK_REQ" or "CS_SIGNIN_ACTIVITY_DATA" or "CS_SIGNIN_ACTIVITY_REWARD")) return null;
        if (name == "CS_ACTIVITY_LIST_REQ") return [R("SC_ACTIVITY_LIST_RES", ("result", 0), ("activity_list", List()))];
        var id = request.I("activity_id");
        if (name == "CS_ACTIVITY_UNLOCK_REQ") return [R("SC_ACTIVITY_UNLOCK_RES", ("result", Offered(id) ? 0 : Invalid), ("activity_id", id))];
        if (!content.Events.SignInRewards.TryGetValue(id, out var rewards)) return [R(name == "CS_SIGNIN_ACTIVITY_DATA" ? "SC_SIGNIN_ACTIVITY_DATA" : "SC_SIGNIN_ACTIVITY_REWARD", ("result", Invalid))];
        if (name == "CS_SIGNIN_ACTIVITY_DATA")
        {
            Message result = new(); db.Atomic(() => result = Data(id, rewards)); return [R("SC_SIGNIN_ACTIVITY_DATA", ("result", 0), ("activity_data", result))];
        }
        List<Envelope> changes = []; List<Message> granted = []; long last = 0; var failure = Invalid;
        try
        {
            db.Atomic(() =>
            {
                var attendance = Attendance(id, rewards.Length); var claimed = Claimed(id); last = claimed.DefaultIfEmpty().Max();
                foreach (var row in rewards.Where(r => r.I("Day") <= attendance && !claimed.Contains(r.I("Day"))))
                {
                    foreach (var reward in row.List("Items").Cast<string>().Select(EconomyContent.ParseItem))
                    {
                        var item = reward.Item; var count = reward.Count;
                        if (!Economy.Supports(content, item, out var reason))
                        {
                            failure = catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER");
                            throw new ArgumentException("Reward item " + item + ": " + reason);
                        }
                        if (content.Items[item].I("UseType") == content.Economy.UseEffects.I("AddCharacter") && economy.OwnedQuantity(item) != 0)
                        {
                            // Explicit private-server conversion amount; the awakening item identity is authored.
                            item = content.Characters[content.Items[item].Numbers("Param").Single()].I("Awaken_Item_Id");
                            if (!Economy.Supports(content, item, out _)) throw new ArgumentException("Duplicate character awakening item is unavailable.");
                        }
                        changes.AddRange(economy.Exchange([], [(item, count)], "signin:" + id + ":" + row.I("Day"), catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_TASK_ACTIVITY")));
                        granted.Add(Of(("item_id", item), ("count", count)));
                    }
                    last = row.I("Day"); db.Execute("INSERT INTO qy_unlock VALUES($p0,$p1,$p2)", role, "signin_" + id, last);
                }
            });
            diagnostic?.Invoke("SIGNIN_REWARD_COMPLETED", Of(("activity_id", id), ("day", last), ("reward_rows", granted.Count), ("local_reset_offset_minutes", content.Events.ResetOffsetMinutes)));
            return [R("SC_SIGNIN_ACTIVITY_REWARD", ("result", 0), ("activity_id", id), ("day", last), ("reward_items", granted.ToArray())), .. economy.Batch(changes), R("SC_SIGNIN_ACTIVITY_DATA", ("result", 0), ("activity_data", Data(id, rewards)))];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            diagnostic?.Invoke("SIGNIN_REWARD_REJECTED", Of(("activity_id", id), ("result", failure), ("reason", e.Message)));
            return [R("SC_SIGNIN_ACTIVITY_REWARD", ("result", failure), ("activity_id", id))];
        }
    }
}
