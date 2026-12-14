using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class RookieGuides(Catalog catalog, ProfileStore db, Content content, long role)
{
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private Message Info(long guide)
    {
        var row = db.Query("SELECT step,started,completed FROM qy_guide_state WHERE role=$p0 AND guide=$p1", role, guide).FirstOrDefault();
        return Of(("guide_id", guide), ("step_id", row?.I("step") ?? 0), ("is_step_start", row?.Flag("started") ?? false), ("is_guide_complete", row?.Flag("completed") ?? false));
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name is not ("CS_ROOKIE_GUIDE_INFOS_REQ" or "CS_ROOKIE_GUIDE_STEP_START_REQ" or
            "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ" or "CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ")) return null;
        var invalid = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); var guide = request.I("guide_id"); var step = request.I("step_id");
        switch (name)
        {
            case "CS_ROOKIE_GUIDE_INFOS_REQ":
                var guides = db.Query("SELECT guide FROM qy_guide_state WHERE role=$p0 ORDER BY guide", role).Select(r => Info(r.I("guide"))).ToArray();
                var events = db.Query("SELECT DISTINCT guide FROM qy_guide_event WHERE role=$p0 ORDER BY guide", role).Select(r => Of(("guide_id", r.I("guide")),
                    ("index_completed", db.Query("SELECT event_index FROM qy_guide_event WHERE role=$p0 AND guide=$p1 ORDER BY event_index", role, r.I("guide")).Select(e => e.I("event_index")).ToArray()))).ToArray();
                return [R("SC_ROOKIE_GUIDE_INFOS_RES", ("result", 0), ("guide_infos", guides), ("event_complete_infos", events))];
            case "CS_ROOKIE_GUIDE_STEP_START_REQ": case "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ":
                var complete = name == "CS_ROOKIE_GUIDE_STEP_COMPLETE_REQ";
                var response = complete ? "SC_ROOKIE_GUIDE_STEP_COMPLETE_RES" : "SC_ROOKIE_GUIDE_STEP_START_RES";
                if (!content.Collectibles.Guides.ContainsKey(guide) || (step != 0 || !complete) && !content.Collectibles.GuideSteps[guide].Contains(step))
                    return [R(response, ("result", invalid), ("guide_info", Of(("guide_id", guide), ("step_id", step))))];
                var previous = Info(guide);
                if (complete || !previous.Flag("is_guide_complete"))
                    db.Execute("INSERT INTO qy_guide_state VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(role,guide) DO UPDATE SET step=excluded.step,started=excluded.started,completed=MAX(completed,excluded.completed)", role, guide, complete ? 0 : step, complete ? 0 : 1, complete ? 1 : 0);
                var reply = Info(guide);
                // Native _AckReport matches the exact request step, including omitted zero
                // on ReqGuideStepComplete. A guessed last step leaves the client queue stuck.
                reply["step_id"] = step;
                return [R(response, ("result", 0), ("guide_info", reply))];
            case "CS_ROOKIE_GUIDE_EVENT_MODIFY_REQ":
                var indices = request.Numbers("index_completed");
                var valid = content.Collectibles.Guides.TryGetValue(guide, out var definition) && indices.Length <= 3 && indices.Distinct().Count() == indices.Length && indices.All(i => i is >= 1 and <= 3 && definition.I("EventType" + i) > 0);
                if (valid) foreach (var index in indices) db.Execute("INSERT OR IGNORE INTO qy_guide_event VALUES($p0,$p1,$p2)", role, guide, index);
                // Persist the union, but acknowledge the exact snapshot so the native
                // pending-report queue can retire an older retried snapshot.
                return [R("SC_ROOKIE_GUIDE_EVENT_MODIFY_RES", ("result", valid ? 0 : invalid), ("event_complete_info", Of(("guide_id", guide), ("index_completed", indices))))];
            default: return null;
        }
    }
}
