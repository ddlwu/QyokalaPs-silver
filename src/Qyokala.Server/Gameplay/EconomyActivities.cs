using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private Message[] ActivityTasks(long activity)
    {
        var groups = content.Systems.Tables.Rows("p_activitytaskgrouptable").Where(r => r.I("ActivityId") == activity).Select(r => r.I("ID")).ToHashSet();
        return content.Systems.Tables.Rows("p_activitytasktable").Where(r => groups.Contains(r.I("GroupId"))).OrderBy(r => r.I("ID")).ToArray();
    }
    private Message ActivityTask(Message row)
    {
        var count = row.I("NeedCount"); if (count <= 0 || count > uint.MaxValue) throw new ProtocolException("Activity target exceeds bound");
        var group = content.Systems.Tables.Rows("p_activitytaskgrouptable").Single(r => r.I("ID") == row.I("GroupId"));
        var available = group.I("ResetDuration") == 0 && group.I("UnlockTimeOffset") == 0;
        if (row.I("UnlockTaskID") > 0) available &= EventProgress(content.Systems.Enums.Child("GlobalEventSub").I("GES_Task"), [row.I("UnlockTaskID").ToString(System.Globalization.CultureInfo.InvariantCulture)]) == 1;
        var progress = available ? Math.Clamp(EventProgress(row.I("SubType"), row.List("Args").Cast<string>().ToArray()) ?? 0, 0, count) : 0;
        var claimed = db.Query("SELECT 1 FROM qy_activity_claim WHERE role=$p0 AND task=$p1", role, row.I("ID")).Length != 0;
        return Of(("activity_task_id", row.I("ID")), ("progress", progress), ("is_finished", progress >= count), ("has_claimed", claimed));
    }
    private long TaskActivityId(Message row)
        => content.Systems.Tables.Rows("p_activitytaskgrouptable").Single(r => r.I("ID") == row.I("GroupId")).I("ActivityId");
    private List<Envelope>? Activities(string name, Message request)
    {
        if (name == "CS_TASK_ACTIVITY_DATA_REQ")
        {
            var activity = request.I("activity_id"); var tasks = ActivityTasks(activity);
            return [R("SC_TASK_ACTIVITY_DATA_RSP", ("result", tasks.Length == 0 ? Invalid : 0), ("activity_id", activity), ("activity_data", tasks.Select(ActivityTask).ToArray()))];
        }
        if (name is not ("CS_TASK_ACTIVITY_REWARD_REQ" or "CS_TASK_ACTIVITY_CLAIM_ALL_REQ")) return null;
        var all = name == "CS_TASK_ACTIVITY_CLAIM_ALL_REQ"; var taskId = request.I("activity_task_id"); var activityId = request.I("activity_id");
        var requested = all ? ActivityTasks(activityId) : content.Systems.Tables.Rows("p_activitytasktable").Where(r => r.I("ID") == taskId).ToArray();
        List<long> claimed = []; List<Envelope> changes = []; List<Message> granted = [];
        Envelope Reply(int result) => all ? R("SC_TASK_ACTIVITY_CLAIM_ALL_RSP", ("result", result), ("activity_id", activityId), ("claimed_task_ids", result == 0 ? claimed.ToArray() : []))
            : R("SC_TASK_ACTIVITY_REWARD_RSP", ("result", result), ("activity_task_id", taskId), ("reward_items", result == 0 ? granted.ToArray() : []));
        if (requested.Length == 0 || requested.Length > 128) return [Reply(Invalid)];
        try
        {
            db.Atomic(() =>
            {
                foreach (var row in requested)
                {
                    var state = ActivityTask(row);
                    if (state.Flag("has_claimed")) continue;
                    if (!state.Flag("is_finished")) { if (all) continue; throw new ArgumentException("Activity goal not reached."); }
                    var rewards = row.List("Reward").Cast<string>().Select(EconomyContent.ParseItem).ToArray();
                    changes.AddRange(Exchange([], rewards, "activity:" + row.I("ID"), catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_TASK_ACTIVITY")));
                    db.Execute("INSERT INTO qy_activity_claim VALUES($p0,$p1)", role, row.I("ID")); claimed.Add(row.I("ID"));
                    granted.AddRange(rewards.Select(r => Of(("item_id", r.Item), ("count", r.Count))));
                }
            });
            if (!all) activityId = TaskActivityId(requested[0]);
            return [Reply(0), .. Batch(changes), R("SC_TASK_ACTIVITY_DATA_RSP", ("result", 0), ("activity_id", activityId), ("activity_data", ActivityTasks(activityId).Select(ActivityTask).ToArray()))];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
}
