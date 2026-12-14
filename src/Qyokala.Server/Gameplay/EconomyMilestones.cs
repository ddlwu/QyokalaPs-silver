using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Economy
{
    private Message? observedNewbieData;
    private Dictionary<long, (long Progress, long Finished)>? observedAchievements;
    public long? MenuProgressRevision() => observedNewbieData == null && observedAchievements == null ? null : db.Query("SELECT total_changes() AS revision").Single().I("revision");
    private void ObserveNewbieData(Message data)
    {
        observedNewbieData = data.Copy(); observedNewbieData.Remove("result");
    }
    private void ObserveAchievements(Message data) => observedAchievements = data.Rows("achievement_list").ToDictionary(r => r.I("achievement_id"), r => (r.I("progress"), r.I("finish_time")));
    public List<Envelope> MenuProgressUpdates(long? beforeRevision)
    {
        if (beforeRevision == null || MenuProgressRevision() == beforeRevision) return [];
        List<Envelope> output = [];
        if (observedNewbieData != null)
        {
            var data = NewbieData();
            bool Changed(Message row, string list, string id, params string[] fields)
            {
                var prior = observedNewbieData.Rows(list).SingleOrDefault(r => r.I(id) == row.I(id));
                return prior == null || fields.Any(f => row.I(f) != prior.I(f));
            }
            var targets = data.Rows("newbies").Where(r => Changed(r, "newbies", "newbie_id", "progress", "is_finish", "is_reward")).ToArray();
            var stages = data.Rows("stages").Where(r => Changed(r, "stages", "stage_id", "is_unlocked", "is_reward")).ToArray();
            if (targets.Length + stages.Length > 0) output.Add(R("SC_NEWBIE_PROGRESS_UPDATE_NTF", ("newbies", targets), ("stages", stages)));
            ObserveNewbieData(data);
        }
        if (observedAchievements != null)
        {
            var data = AchievementData();
            foreach (var row in data.Rows("achievement_list"))
                if (!observedAchievements.TryGetValue(row.I("achievement_id"), out var prior) || prior != (row.I("progress"), row.I("finish_time")))
                    output.Add(R("SC_ACHIEVEMENT_COMPLETE_NOTIFY", ("achievement_id", row.I("achievement_id")), ("progress", row.I("progress")), ("finish_time", row.I("finish_time"))));
            ObserveAchievements(data);
        }
        return output;
    }
    private (long Progress, long Finished) Objective(string kind, Message definition)
    {
        var id = definition.I("ID"); var goal = definition.I("NeedCount");
        var saved = db.Query("SELECT progress,finished FROM qy_objective_progress WHERE role=$p0 AND kind=$p1 AND id=$p2", role, kind, id).SingleOrDefault();
        var evaluated = EventProgress(definition.I("SubType"), definition.List("Args").Cast<string>().ToArray());
        var progress = Math.Max(saved?.I("progress") ?? 0, Math.Clamp(evaluated ?? 0, 0, goal));
        var finished = saved?.I("finished") ?? 0;
        if (progress >= goal && finished == 0) finished = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (saved == null || progress != saved.I("progress") || finished != saved.I("finished"))
            db.Execute("INSERT INTO qy_objective_progress VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(role,kind,id) DO UPDATE SET progress=excluded.progress,finished=excluded.finished", role, kind, id, progress, finished);
        return (progress, finished);
    }
    private Message NewbieState(Message target)
    {
        var state = Objective("newbie", target);
        return Of(("newbie_id", target.I("ID")), ("progress", state.Progress), ("is_finish", state.Finished > 0), ("is_reward", HasUnlock("newbie_claim", target.I("ID"))));
    }
    private Message NewbieData()
    {
        var targets = content.Menus.NewbieTargets.Values.OrderBy(r => r.I("ID")).Select(NewbieState).ToArray();
        var completed = targets.Where(r => r.Flag("is_finish")).Select(r => r.I("newbie_id")).ToHashSet();
        var stageIds = content.Menus.NewbieStages.Keys.Order().ToArray(); List<Message> stages = [];
        for (var n = 0; n < stageIds.Length; n++)
        {
            var id = stageIds[n];
            // Local progression policy: first stage opens initially; later stages require the previous authored stage's goals.
            var prior = n == 0 ? [] : content.Menus.NewbieTargets.Values.Where(r => r.I("StageID") == stageIds[n - 1]).ToArray();
            var unlocked = n == 0 || stages[^1].Flag("is_unlocked") && prior.Length > 0 && prior.All(r => completed.Contains(r.I("ID")));
            stages.Add(Of(("stage_id", id), ("is_unlocked", unlocked), ("is_reward", HasUnlock("newbie_stage_claim", id))));
        }
        return Of(("result", 0), ("stages", stages.ToArray()), ("newbies", targets));
    }
    private List<Envelope>? NewbieMenus(string name, Message request)
    {
        if (name == "CS_NEWBIE_GET_DATA_REQUEST")
        {
            var snapshot = NewbieData(); ObserveNewbieData(snapshot);
            return [catalog.Reply("SC_NEWBIE_GET_DATA_RESPONSE", snapshot)];
        }
        if (name is not ("CS_NEWBIE_CLAIM_NEWBIE_REWARD_REQUEST" or "CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST")) return null;
        var stage = name == "CS_NEWBIE_CLAIM_STAGE_REWARD_REQUEST"; var field = stage ? "stage_id" : "newbie_id"; var id = request.I(field);
        var response = stage ? "SC_NEWBIE_CLAIM_STAGE_REWARD_RESPONSE" : "SC_NEWBIE_CLAIM_NEWBIE_REWARD_RESPONSE";
        var definitions = stage ? content.Menus.NewbieStages : content.Menus.NewbieTargets; var claimKind = stage ? "newbie_stage_claim" : "newbie_claim";
        Envelope Reply(int result) => R(response, ("result", result), (field, id));
        if (!definitions.TryGetValue(id, out var definition)) return [Reply(Invalid)];
        if (HasUnlock(claimKind, id)) return [Reply(0)];
        var data = NewbieData(); var targetStage = stage ? id : definition.I("StageID");
        if (!data.Rows("stages").Single(s => s.I("stage_id") == targetStage).Flag("is_unlocked")) return [Reply(Invalid)];
        var goals = stage ? data.Rows("newbies").Where(n => content.Menus.NewbieTargets[n.I("newbie_id")].I("StageID") == id).ToArray() : data.Rows("newbies").Where(n => n.I("newbie_id") == id).ToArray();
        if (goals.Length == 0 || goals.Any(n => !n.Flag("is_finish"))) return [Reply(Invalid)];
        try
        {
            List<Envelope> output = [];
            db.Atomic(() =>
            {
                var rewards = definition.List("Reward").Cast<string>().Select(EconomyContent.ParseItem).ToArray();
                output.AddRange(Exchange([], rewards, claimKind + ":" + id, catalog.Enum("EnmItemReason", stage ? "ENM_ITEM_CHANGE_NEWBIE_STAGE_REWARD" : "ENM_ITEM_CHANGE_NEWBIE_EVENT_REWARD")));
                db.Execute("INSERT INTO qy_unlock VALUES($p0,$p1,$p2)", role, claimKind, id);
            });
            var updated = NewbieData(); updated.Remove("result");
            ObserveNewbieData(updated);
            return [Reply(0), .. output, catalog.Reply("SC_NEWBIE_PROGRESS_UPDATE_NTF", updated)];
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { return [Reply(Invalid)]; }
    }
    private Message AchievementData()
    {
        var rows = content.Menus.Achievements.Values.OrderBy(r => r.I("ID")).Select(row =>
        {
            var state = Objective("achievement", row);
            return Of(("achievement_id", row.I("ID")), ("progress", state.Progress), ("finish_time", state.Finished), ("is_rewarded", HasUnlock("achievement_claim", row.I("ID"))));
        }).ToArray();
        var completed = rows.ToDictionary(r => r.I("achievement_id"), r => r.I("finish_time"));
        var groups = content.Menus.AchievementGroups.Keys.Order().Select(id =>
        {
            var members = content.Menus.Achievements.Values.Where(r => r.I("GroupID") == id).ToArray();
            var finished = members.Length > 0 && members.All(r => completed[r.I("ID")] > 0) ? members.Max(r => completed[r.I("ID")]) : 0;
            return Of(("achievement_group_id", id), ("finish_time", finished), ("is_rewarded", HasUnlock("achievement_group_claim", id)));
        }).ToArray();
        return Of(("achievement_list", rows), ("achievement_group_list", groups));
    }
    private List<Envelope>? AchievementMenus(string name, Message request)
    {
        if (name == "CS_ACHIEVEMENT_QUERY")
        {
            var snapshot = AchievementData(); ObserveAchievements(snapshot);
            return [R("SC_ACHIEVEMENT_QUERY", ("result", 0), ("data", snapshot))];
        }
        if (name != "CS_ACHIEVEMENT_CLAIM_REWARD") return null;
        var ids = request.Numbers("all_achievement_ids"); var groups = request.Numbers("all_achievement_group_ids");
        Envelope Reply(int code, long[]? awarded = null, long[]? groupAwarded = null) => R("SC_ACHIEVEMENT_CLAIM_REWARD", ("result", code), ("all_achievement_ids", awarded ?? []), ("all_achievement_group_ids", groupAwarded ?? []));
        if (ids.Length + groups.Length is < 1 or > 128 || ids.Distinct().Count() != ids.Length || groups.Distinct().Count() != groups.Length || ids.Any(id => !content.Menus.Achievements.ContainsKey(id)) || groups.Any(id => !content.Menus.AchievementGroups.ContainsKey(id))) return [Reply(Invalid)];
        var data = AchievementData(); List<long> claimed = [], groupClaims = []; List<Envelope> output = [];
        void Claim(long id, bool group)
        {
            var kind = group ? "achievement_group_claim" : "achievement_claim";
            if (HasUnlock(kind, id)) { (group ? groupClaims : claimed).Add(id); return; }
            var state = (group ? data.Rows("achievement_group_list") : data.Rows("achievement_list")).Single(r => r.I(group ? "achievement_group_id" : "achievement_id") == id);
            if (state.I("finish_time") == 0) return;
            var definition = (group ? content.Menus.AchievementGroups : content.Menus.Achievements)[id];
            List<Envelope> awarded = [];
            try
            {
                db.Atomic(() =>
                {
                    awarded.AddRange(Exchange([], definition.List("Reward").Cast<string>().Select(EconomyContent.ParseItem).ToArray(), kind + ":" + id, catalog.Enum("EnmItemReason", "ENM_ITEM_CHANGE_ACHIEVEMENT")));
                    db.Execute("INSERT INTO qy_unlock VALUES($p0,$p1,$p2)", role, kind, id);
                });
                (group ? groupClaims : claimed).Add(id); output.AddRange(awarded);
            }
            catch (Exception e) when (e is ArgumentException or OverflowException) { }
        }
        foreach (var id in ids) Claim(id, false); foreach (var id in groups) Claim(id, true);
        var repeat = ids.All(id => HasUnlock("achievement_claim", id)) && groups.All(id => HasUnlock("achievement_group_claim", id));
        return [Reply(claimed.Count + groupClaims.Count > 0 || repeat ? 0 : Invalid, claimed.ToArray(), groupClaims.ToArray()), .. Batch(output)];
    }
}
