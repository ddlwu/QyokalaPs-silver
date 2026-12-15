using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed partial class Quests
{
    private Affinity? affinityService;
    public Affinity Affinity => affinityService ??= new(catalog, db, content, role, economy) { Diagnostic = (name, fields) => Diagnostic?.Invoke(name, fields) };
    private bool PrepareAffinityQuota(long kind, long task, Message action, Message rule, List<Envelope> notifications)
    {
        if (rule.Text("operation") != "grant_task_gift_quota") return true;
        var id = action.I("ID");
        if (db.Query("SELECT 1 FROM qy_quest_effect WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id).Length != 0) return true;
        List<Envelope> output = [];
        try
        {
            db.Atomic(() =>
            {
                output.AddRange(Affinity.GrantQuestQuota(kind, task, id, Positive(action.Text("server_param1")), Positive(action.Text("server_param2"))));
                db.Execute("INSERT INTO qy_quest_effect VALUES($p0,$p1,$p2,$p3)", role, kind, task, id);
                db.Execute("DELETE FROM qy_quest_pending WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id);
            });
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { Pending(kind, task, action, e.Message); return false; }
        notifications.AddRange(output); return true;
    }
}
