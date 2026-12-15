using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Quests
{
    public long? CurrentMap { get; set; }
    public Action<string, Message>? Diagnostic { get; set; }
    private bool MatchesWorld(Message action)
    {
        if (CurrentMap == null || !content.Maps.TryGetValue(CurrentMap.Value, out var map)) return false;
        return action.I("MapID") == 0 || action.I("MapID") == map.I("WorldID") || action.I("MapID") == CurrentMap.Value;
    }
    private static long Positive(string value)
    {
        if (value.Length is < 1 or > 15 || !value.All(char.IsAsciiDigit) || !long.TryParse(value, out var number) || number <= 0) throw new ArgumentException("Authored server action parameter is not a positive integer.");
        return number;
    }
    private static (long Item, long Count)[] ItemPairs(string value)
    {
        if (value.Length is < 1 or > 4096) throw new ArgumentException("Authored item list exceeds its bound.");
        var pairs = value.Split('|'); if (pairs.Length > 128) throw new ArgumentException("Authored item list exceeds its count bound.");
        return pairs.Select(pair =>
        {
            var fields = pair.Split('#'); if (fields.Length != 2) throw new ArgumentException("Authored item pair is malformed.");
            var item = Positive(fields[0]); var count = Positive(fields[1]);
            if (item > uint.MaxValue || count > 1_000_000) throw new ArgumentException("Authored item pair exceeds its numeric bound.");
            return (Item: item, Count: count);
        }).ToArray();
    }
    private static long[] ClueIds(string value)
    {
        if (value.Length is < 1 or > 4096) throw new ArgumentException("Authored clue list exceeds its bound.");
        var fields = value.Split('#');
        if (fields.Length > 128) throw new ArgumentException("Authored clue list exceeds its count bound.");
        var ids = fields.Select(Positive).ToArray();
        if (ids.Any(id => id > uint.MaxValue) || ids.Distinct().Count() != ids.Length) throw new ArgumentException("Authored clue list has invalid or duplicate identities.");
        return ids;
    }
    private void Pending(long kind, long task, Message action, string reason)
    {
        if (reason.Length > 1024) reason = reason[..1024];
        var previous = db.Query("SELECT reason FROM qy_quest_pending WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, action.I("ID")).FirstOrDefault()?.Text("reason");
        if (previous == reason) return;
        db.Execute("INSERT INTO qy_quest_pending VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(role,type,task,action) DO UPDATE SET reason=excluded.reason", role, kind, task, action.I("ID"), reason);
        Diagnostic?.Invoke("QUEST_SERVER_ACTION_PENDING", Of(("task_type", kind), ("task_id", task), ("step_id", action.I("origin_step")), ("action_id", action.I("ID")), ("server_target_type", action.I("server_target_type")), ("authored_world_id", action.I("MapID")), ("server_param1", action.Text("server_param1")), ("server_param2", action.Text("server_param2")), ("server_param3", action.Text("server_param3")), ("reason", reason)));
    }
    private bool ApplyServerAction(long kind, long task, Message action, List<Envelope> notifications)
    {
        var id = action.I("ID"); var type = action.I("server_target_type");
        if (!content.QuestActions.Rules.TryGetValue(type, out var rule)) { Pending(kind, task, action, content.QuestActions.PendingRules.GetValueOrDefault(type)?.Text("reason") ?? $"Server action type {type} has no validated implementation."); return false; }
        if (!MatchesWorld(action)) return false;
        if (db.Query("SELECT progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id).FirstOrDefault()?.I("progress") >= 1) return false;
        if (!PrepareAffinityQuota(kind, task, action, rule, notifications)) return false;
        var signalled = db.Query("SELECT 1 FROM qy_quest_signal WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id).Length != 0;
        if (!content.QuestActions.AutomaticClientTypes.Contains(action.I("target_type")) && !signalled) return false;
        List<Envelope> output = []; var complete = false;
        try
        {
            db.Atomic(() =>
            {
                var operation = rule.Text("operation");
                var effectApplied = db.Query("SELECT 1 FROM qy_quest_effect WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id).Length != 0;
                switch (operation)
                {
                    case "grant_items": case "spend_items":
                        if (!effectApplied) output.AddRange(economy.QuestItems(ItemPairs(action.Text("server_param1")), operation == "grant_items", $"quest-action:{kind}:{task}:{id}"));
                        complete = true; break;
                    case "wait_owned_item":
                        var item = Positive(action.Text("server_param1")); var quantity = Positive(action.Text("server_param2"));
                        complete = economy.OwnedQuantity(item) >= quantity;
                        if (!complete) Pending(kind, task, action, $"Waiting for item {item}, quantity {quantity}.");
                        break;
                    case "wait_team_level":
                        var level = Positive(action.Text("server_param1")); complete = economy.LevelData().I("team_level") >= level;
                        if (!complete) Pending(kind, task, action, $"Waiting for team level {level}.");
                        break;
                    case "unlock_case":
                        if (!effectApplied) output.AddRange(Cases.Unlock(Positive(action.Text("server_param1"))));
                        complete = true; break;
                    case "hide_case":
                        if (!effectApplied) output.AddRange(Cases.Hide(Positive(action.Text("server_param1"))));
                        complete = true; break;
                    case "grant_case_clue":
                        if (!effectApplied)
                            foreach (var clueId in ClueIds(action.Text("server_param1"))) output.AddRange(Cases.GrantClue(clueId));
                        complete = true; break;
                    case "wait_owned_case_clue":
                        var clues = ClueIds(action.Text("server_param1"));
                        if (clues.Any(clue => !content.Cases.Clues.ContainsKey(clue))) throw new ArgumentException("Authored case-clue condition references unavailable clues.");
                        if (action.Text("server_param2").Length != 0) throw new ArgumentException("Case-clue condition mode " + action.Text("server_param2") + " has no recovered behavior.");
                        complete = clues.All(Cases.HasClue);
                        if (!complete) Pending(kind, task, action, "Waiting for owned case clues " + string.Join(',', clues) + ".");
                        break;
                    case "begin_main_subquest":
                        var child = Positive(action.Text("server_param1"));
                        if (child == task && kind == 1 || !content.Tasks.ContainsKey((1, child))) throw new ArgumentException("Authored subquest reference is invalid.");
                        if (!effectApplied && Data(1, child) == null) output.Add(Notification(Begin(1, child), "ETASK_ACTION_UPDATE_TYPE_NEW"));
                        complete = true; break;
                    case "advance_case_task_stage":
                        if (!effectApplied) output.AddRange(Cases.AdvanceTaskStage(Positive(action.Text("server_param1")), Positive(action.Text("server_param2"))));
                        complete = true; break;
                    case "wait_finished_case_stage":
                        var caseId = Positive(action.Text("server_param1")); var stageId = Positive(action.Text("server_param2"));
                        complete = Cases.HasFinishedStage(caseId, stageId);
                        if (!complete) Pending(kind, task, action, $"Waiting for completed case {caseId}, stage {stageId}.");
                        break;
                    case "wait_finished_subquest":
                        var prerequisite = Positive(action.Text("server_param1")); var namespaceId = Positive(action.Text("server_param2"));
                        if (!content.Tasks.ContainsKey((namespaceId, prerequisite))) throw new ArgumentException("Authored prerequisite quest was not found.");
                        complete = Data(namespaceId, prerequisite)?.Finished == true;
                        if (!complete) Pending(kind, task, action, $"Waiting for finished quest {namespaceId}:{prerequisite}.");
                        break;
                    default:
                        complete = ApplyWorldAction(operation, kind, task, action, effectApplied, output);
                        if (!complete) Pending(kind, task, action, "Waiting for persisted condition: " + operation + ".");
                        break;
                }
                if (!complete) return;
                if (operation is "grant_items" or "spend_items" or "begin_main_subquest" or "unlock_case" or "grant_case_clue" or "advance_case_task_stage" or "hide_case" or "set_world_time" or "set_world_weather" or "select_savepoint" or "stage_spawn_transform" or "restrict_functions" or "release_functions" or "begin_quest") db.Execute("INSERT OR IGNORE INTO qy_quest_effect VALUES($p0,$p1,$p2,$p3)", role, kind, task, id);
                SetAction(kind, task, id, 1);
                db.Execute("DELETE FROM qy_quest_signal WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id);
                db.Execute("DELETE FROM qy_quest_pending WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, id);
            });
        }
        catch (Exception e) when (e is ArgumentException or OverflowException) { Pending(kind, task, action, e.Message); return false; }
        if (!complete) return false;
        notifications.AddRange(output);
        Diagnostic?.Invoke("QUEST_SERVER_ACTION_COMPLETED", Of(("task_type", kind), ("task_id", task), ("action_id", id), ("server_target_type", type), ("operation", rule.Text("operation")), ("verification", rule.Flag("runtime_verified") ? "runtime verified" : "derived from authored build data; runtime verification pending")));
        return true;
    }
    private bool AdvanceIfReady(long kind, long task, List<Envelope> notifications, bool changed)
    {
        var state = Data(kind, task); if (state == null || state.Value.Finished) return false;
        var step = state.Value.Data.Child("current_step"); var actions = step.Rows("actions").ToDictionary(a => a.I("action_id"), a => a.I("progress"));
        var required = content.Step(kind, step.I("step_id"))!.Numbers("actions").Where(id => content.Action(kind, id)?.Flag("necessary") == true).ToArray();
        if (required.Length == 0 ? !changed : required.Any(id => actions.GetValueOrDefault(id) < 1)) return false;
        notifications.AddRange(Advance(kind, task).Notifications); return true;
    }
    public List<Envelope> Pump(long map)
    {
        CurrentMap = map; List<Envelope> notifications = [];
        notifications.AddRange(Letters.DeliverQuestLetters());
        for (var pass = 0; pass < 64; pass++) // Local bound for automatic chains; no packet can run an unbounded quest loop.
        {
            var changed = false;
            foreach (var quest in db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND activated=1 AND finished=0 ORDER BY type,task LIMIT 2048", role))
            {
                var kind = quest.I("type"); var task = quest.I("task"); var definition = content.Step(kind, quest.I("step"));
                if (definition == null || definition.I("origin_task_id") != task) throw new ProtocolException("Active server-action quest step is invalid");
                var localChange = false;
                foreach (var id in definition.Numbers("actions"))
                {
                    var action = content.Action(kind, id); if (action == null || action.I("server_target_type") is 0 or 4 or 46) continue;
                    localChange |= ApplyServerAction(kind, task, action, notifications);
                }
                var advanced = AdvanceIfReady(kind, task, notifications, localChange);
                if (localChange && !advanced) notifications.Add(Notification(Data(kind, task)!.Value.Data, "ETASK_ACTION_UPDATE_TYPE_NORMAL"));
                changed |= localChange || advanced;
            }
            if (!changed) break;
            notifications.AddRange(Letters.DeliverQuestLetters());
        }
        return notifications;
    }
    private List<Envelope> ServerActionReport(long kind, long id, long progress, Message action)
    {
        Envelope Reply(int result, long actual) => R("SC_TASK_ACTION_UPDATE", ("result", result), ("action_id", id), ("task_type", kind), ("progress", actual), ("max_progress", 1));
        if (progress is not (0 or 1)) return [Reply(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), 0)];
        if (db.Query("SELECT progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND action=$p2", role, kind, id).Any(a => a.I("progress") >= 1)) return [Reply(0, 1)];
        if (CurrentMap == null || !MatchesWorld(action)) return [Reply(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), 0)];
        foreach (var quest in db.Query("SELECT task,step FROM offline_quest WHERE role=$p0 AND type=$p1 AND activated=1 AND finished=0", role, kind))
        {
            var task = quest.I("task");
            if (action.I("origin_step") != quest.I("step") || content.Step(kind, quest.I("step"))?.Numbers("actions").Contains(id) != true) continue;
            if (progress == 1) db.Execute("INSERT OR IGNORE INTO qy_quest_signal VALUES($p0,$p1,$p2,$p3)", role, kind, task, id);
            List<Envelope> notifications = []; var completed = ApplyServerAction(kind, task, action, notifications);
            if (completed && !AdvanceIfReady(kind, task, notifications, true)) notifications.Add(Notification(Data(kind, task)!.Value.Data, "ETASK_ACTION_UPDATE_TYPE_NORMAL"));
            return [Reply(0, completed ? 1 : 0), .. notifications];
        }
        return [Reply(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), 0)];
    }
}
