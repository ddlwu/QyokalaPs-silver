using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private Message GraphicGuideState(long id) => Of(("guide_id", id), ("state", catalog.Enum("EnmGuideState",
        HasUnlock("graphic_guide", id) ? "ENM_GUIDE_STATE_READED" : "ENM_GUIDE_STATE_INVALID")));

    private bool GraphicGuideCondition(long id)
    {
        if (id == 0 || HasUnlock("condition", id)) return true;
        var condition = content.Systems.Tables.Rows("p_unlockconditiontable").SingleOrDefault(r => r.I("ID") == id);
        if (condition == null) return false;
        var events = condition.Numbers("FinishEvents");
        if (events.Length is < 1 or > 64) return false;
        var states = events.Select(eventId =>
        {
            if (!content.GraphicGuides.UnlockEvents.TryGetValue(eventId, out var row)) return false;
            var value = EventProgress(row.I("SubType"), row.List("Args").Cast<string>().ToArray());
            return value != null && row.I("NeedCount") > 0 && value >= row.I("NeedCount");
        }).ToArray();
        var kind = condition.I("UnlockType"); var enums = content.GraphicGuides.UnlockTypes;
        var ready = kind == enums.I("UnlockAnd") ? states.All(s => s) : kind == enums.I("UnlockOr") && states.Any(s => s);
        if (ready) db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'condition',$p1)", role, id);
        return ready;
    }

    private List<Envelope>? GraphicGuides(string name, Message request)
    {
        if (name == "CS_REQ_GUIDE_INFO") return [R("SC_RES_GUIDE_INFO", ("result", 0),
            ("guide_list", content.GraphicGuides.Guides.Keys.Order().Select(GraphicGuideState).ToArray()))];
        if (name != "CS_REQ_READ_GUIDE") return null;
        var ids = request.Numbers("guide_id");
        Envelope Reply(int result) => R("SC_RES_READ_GUIDE", ("result", result),
            ("guide_info", result == 0 ? ids.Select(GraphicGuideState).ToArray() : []));
        if (ids.Length is < 1 or > 128 || ids.Distinct().Count() != ids.Length || ids.Any(id => !content.GraphicGuides.Guides.ContainsKey(id))) return [Reply(Invalid)];
        List<Envelope> notifications = [];
        try
        {
            db.Atomic(() =>
            {
                foreach (var id in ids)
                {
                    if (HasUnlock("graphic_guide", id)) continue;
                    var row = content.GraphicGuides.Guides[id];
                    if (!GraphicGuideCondition(row.I("unlockCondition"))) throw new ArgumentException("Graphic guide is locked.");
                    if (row.I("DropID") > 0)
                    {
                        var source = "graphic-guide:" + id;
                        var reward = Reward(source, row.I("DropID"));
                        if (db.Query("SELECT state FROM qy_reward_receipt WHERE role=$p0 AND source=$p1", role, source).FirstOrDefault()?.Text("state") != "granted")
                            throw new ArgumentException("Graphic-guide reward is unavailable.");
                        notifications.AddRange(reward.Notifications);
                    }
                    db.Execute("INSERT INTO qy_unlock VALUES($p0,'graphic_guide',$p1)", role, id);
                }
            });
            return [Reply(0), .. Batch(notifications)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
}
