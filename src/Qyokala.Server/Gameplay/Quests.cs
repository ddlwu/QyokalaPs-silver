using System.Text;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Quests(Catalog catalog, ProfileStore db, Content content, long role, Economy? economyService = null)
{
    private readonly Economy economy = economyService ?? new(catalog, db, content, role);
    private Letters? letterService;
    public Letters Letters => letterService ??= new(catalog, db, content, role, economy)
    {
        BeginQuest = (kind, id) => Data(kind, id) == null ? [Notification(Begin(kind, id), "ETASK_ACTION_UPDATE_TYPE_NEW")] : [],
        Diagnostic = (name, fields) => Diagnostic?.Invoke(name, fields)
    };
    private Cases? caseService;
    public Cases Cases
    {
        get
        {
            if (caseService != null) return caseService;
            caseService = new(catalog, db, content, role, economy)
            {
                BeginQuest = id => Data(1, id) == null ? [Notification(Begin(1, id), "ETASK_ACTION_UPDATE_TYPE_NEW")] : []
            };
            return caseService;
        }
    }
    private readonly Dictionary<(long Kind, long Task, long Var), long> sessionVariables = [];
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    public (Message Data, bool Finished)? Data(long kind, long task)
    {
        var row = db.Query("SELECT step,activated,finished FROM offline_quest WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task).FirstOrDefault();
        if (row == null) return null;
        var progress = db.Query("SELECT action,progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task).ToDictionary(r => r.I("action"), r => r.I("progress"));
        var actions = content.Step(kind, row.I("step"))?.Numbers("actions") ?? [];
        return (Of(("task_id", task), ("task_type", kind), ("is_activated", row.Flag("activated")),
            ("current_step", Of(("step_id", row.I("step")), ("actions", actions.Select(a => Of(("action_id", a), ("progress", progress.GetValueOrDefault(a)), ("max_progress", 1))).ToArray()))),
            ("local_variables", Variables(kind, task))), row.Flag("finished"));
    }
    public Message TaskData()
    {
        List<Message> processing = [], finished = [];
        foreach (var row in db.Query("SELECT type,task FROM offline_quest WHERE role=$p0 ORDER BY type,task", role))
        {
            var state = Data(row.I("type"), row.I("task"))!.Value; (state.Finished ? finished : processing).Add(state.Data);
        }
        return Of(("processing_tasks", processing.ToArray()), ("finished_tasks", finished.ToArray()));
    }
    public List<Envelope> SettleRewards()
    {
        List<Envelope> changes = [];
        foreach (var row in db.Query("SELECT type,task FROM offline_quest WHERE role=$p0 AND finished=1 ORDER BY type,task", role))
        {
            var reward = content.Tasks[(row.I("type"), row.I("task"))].I("reward_id");
            if (reward > 0) changes.AddRange(economy.Reward($"quest:{row.I("type")}:{row.I("task")}", reward).Notifications);
        }
        return changes;
    }
    public Message[] RecoverInterruptedBattles()
    {
        // Matching P_TaskActions: 1001 waits for battle; 1014 starts a task battle.
        List<Message> recovered = [];
        foreach (var row in db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND finished=0", role))
        {
            var kind = row.I("type"); var task = row.I("task"); var current = row.I("step");
            var steps = content.Tasks[(kind, task)].Numbers("steps");
            var currentIndex = Array.IndexOf(steps, current);
            if (currentIndex < 0) throw new ProtocolException("Stored quest step is outside its task");
            var first = -1; var last = -1;
            for (var end = currentIndex; end < steps.Length && end - currentIndex <= 256; end++)
            {
                var definition = content.Step(kind, steps[end]); var rollback = definition?.I("rollback_step_when_fail") ?? 0;
                if (rollback <= 0 || definition == null || !definition.Numbers("actions").Any(id => content.Action(kind, id)?.I("target_type") == 1001)) continue;
                var start = Array.IndexOf(steps, rollback);
                if (start < 0 || start >= end || end - start > 256 || content.Step(kind, rollback)?.I("origin_task_id") != task)
                    throw new ProtocolException("Interrupted battle has an invalid authored rollback interval");
                if (start > currentIndex) continue;
                var starts = steps[start..(currentIndex + 1)].SelectMany(step => content.Step(kind, step)?.Numbers("actions") ?? [])
                    .Where(action => content.Action(kind, action)?.I("target_type") == 1014).ToHashSet();
                var alreadyStarted = db.Query("SELECT action,progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task)
                    .Any(action => action.I("progress") > 0 && starts.Contains(action.I("action")));
                if (end != currentIndex && !alreadyStarted) continue;
                first = start; last = end; break;
            }
            if (first < 0) continue;
            var restored = steps[first];
            var actions = steps[first..(last + 1)].SelectMany(step => content.Step(kind, step)?.Numbers("actions") ?? []).Distinct().ToArray();
            if (actions.Length > 4096) throw new ProtocolException("Interrupted battle action count exceeds bound");
            db.Atomic(() =>
            {
                foreach (var action in actions)
                {
                    db.Execute("DELETE FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, action);
                    db.Execute("DELETE FROM qy_quest_signal WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, action);
                    db.Execute("DELETE FROM qy_quest_pending WHERE role=$p0 AND type=$p1 AND task=$p2 AND action=$p3", role, kind, task, action);
                }
                db.Execute("UPDATE offline_quest SET step=$p0 WHERE role=$p1 AND type=$p2 AND task=$p3 AND finished=0", restored, role, kind, task);
            });
            recovered.Add(Of(("task_type", kind), ("task_id", task), ("previous_step", current), ("restored_step", restored), ("replayed_actions", actions.Length)));
        }
        return recovered.ToArray();
    }
    public Message Begin(long kind, long task)
    {
        if (!content.TaskTypes.ContainsKey(kind) || !content.Tasks.TryGetValue((kind, task), out var definition) || definition.Numbers("steps").Length == 0) throw new ArgumentException("Quest was not found in this build's data.");
        var first = definition.Numbers("steps")[0]; var step = content.Step(kind, first);
        if (step == null || step.I("origin_task_id") != task) throw new ArgumentException("The initial quest step definition is incomplete.");
        db.Execute("INSERT INTO offline_quest VALUES($p0,$p1,$p2,$p3,$p4,0) ON CONFLICT(role,type,task) DO NOTHING", role, kind, task, first, definition.I("ActiveState") == 1 ? 1 : 0);
        return Data(kind, task)!.Value.Data;
    }
    public Envelope Notification(Message data, string eventName) => R("SC_NTF_TASK_PROGRESS_UPDATE", ("updated_data", data), ("updateType", catalog.Enum("EnmTaskActionUpdateType", eventName)));
    public (string Text, List<Envelope> Notifications) Advance(long kind, long task)
    {
        var current = Data(kind, task); if (current == null || current.Value.Finished) throw new ArgumentException("No active quest was found.");
        var steps = content.Tasks[(kind, task)].Numbers("steps"); var index = Array.IndexOf(steps, current.Value.Data.Child("current_step").I("step_id"));
        if (index < 0) throw new ProtocolException("Stored quest step is outside its task");
        var finished = index + 1 >= steps.Length; var next = finished ? steps[index] : steps[index + 1];
        if (content.Step(kind, next) == null) throw new ArgumentException("The next quest step definition is unavailable.");
        List<Envelope> notifications = [];
        db.Atomic(() =>
        {
            db.Execute("UPDATE offline_quest SET step=$p0,finished=$p1 WHERE role=$p2 AND type=$p3 AND task=$p4", next, finished ? 1 : 0, role, kind, task);
            notifications.Add(Notification(Data(kind, task)!.Value.Data, finished ? "ETASK_ACTION_UPDATE_TYPE_FINISH" : "ETASK_ACTION_UPDATE_TYPE_NORMAL"));
            if (!finished) return;
            notifications.AddRange(ReleaseTaskFunctions(kind, task));
            db.Execute("DELETE FROM offline_quest_track WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task);
            var reward = content.Tasks[(kind, task)].I("reward_id");
            if (reward > 0) notifications.AddRange(economy.Reward($"quest:{kind}:{task}", reward).Notifications);
            foreach (var successor in content.Tasks[(kind, task)].Numbers("next_tasks").Distinct()) if (Data(kind, successor) == null) notifications.Add(Notification(Begin(kind, successor), "ETASK_ACTION_UPDATE_TYPE_NEW"));
        });
        return ($"Quest {task}: {(finished ? "finished; reward recorded locally" : "step " + next)}.", notifications);
    }
    public List<Envelope> SettleMap(long map)
    {
        List<Envelope> notifications = [];
        foreach (var row in db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND finished=0", role))
        {
            var kind = row.I("type"); var task = row.I("task");
            var required = (content.Step(kind, row.I("step"))?.Numbers("actions") ?? []).Select(id => content.Action(kind, id)).Where(a => a?.Flag("necessary") == true).Cast<Message>().ToArray();
            var matched = required.Where(a => a.I("server_target_type") is 4 or 46 && a.Text("server_param1") == map.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (matched.Length == 0) continue;
            db.Atomic(() =>
            {
                foreach (var action in matched) SetAction(kind, task, action.I("ID"), 1);
                var progress = Data(kind, task)!.Value.Data.Child("current_step").Rows("actions").ToDictionary(a => a.I("action_id"), a => a.I("progress"));
                if (required.All(a => progress.GetValueOrDefault(a.I("ID")) >= 1)) notifications.AddRange(Advance(kind, task).Notifications);
            });
        }
        return notifications;
    }
    public bool AuthorizesMapTravel(long sourceMap, long destination)
    {
        if (!content.Maps.TryGetValue(sourceMap, out var source) || !content.Travel.LoadableMaps.Contains(destination)) return false;
        var expected = destination.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var quest in db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND activated=1 AND finished=0", role))
        {
            var kind = quest.I("type"); var task = quest.I("task"); var step = content.Step(kind, quest.I("step"));
            if (step?.I("origin_task_id") != task) continue;
            foreach (var id in step.Numbers("actions"))
            {
                var action = content.Action(kind, id);
                if (action?.I("origin_step") == quest.I("step") && action.Flag("necessary") && action.I("server_target_type") == 46 &&
                    action.Text("server_param1") == expected && action.I("MapID") == source.I("WorldID")) return true;
            }
        }
        return false;
    }
    private void SetAction(long kind, long task, long action, long progress) => db.Execute("INSERT INTO offline_quest_action VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(role,type,task,action) DO UPDATE SET progress=MAX(progress,excluded.progress)", role, kind, task, action, progress);
    private Message[] Variables(long kind, long task)
    {
        var values = content.Variables.Where(p => p.Key.Type == kind && p.Value.I("TaskID") == task).ToDictionary(p => p.Key.Id, p => p.Value.I("VarValue"));
        foreach (var row in db.Query("SELECT var,value FROM offline_quest_variable WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task)) values[row.I("var")] = row.I("value");
        foreach (var (key, value) in sessionVariables) if (key.Kind == kind && key.Task == task) values[key.Var] = value;
        return values.OrderBy(p => p.Key).Select(p => Of(("var_id", p.Key), ("value", p.Value))).ToArray();
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name is not ("CS_REQ_TASK_LIST" or "CS_TASK_GET_REQ" or "CS_TASK_ACCEPT_REQ" or "CS_TASK_ACTIVATE_REQ" or
            "CS_TASK_ACTION_UPDATE" or "CS_TASK_LOCAL_VAR_UPDATE_REQ" or "CS_TASK_RESET_REQ" or
            "CS_TASK_TRACK_DATA_REQ" or "CS_TASK_TRACK_REQ" or "CS_TASK_CANCEL_TRACK_REQ")) return null;
        var invalid = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); var kind = request.I("task_type"); var task = request.I("task_id");
        switch (name)
        {
            case "CS_REQ_TASK_LIST": return [R("SC_RES_TASK_LIST", ("result", 0), ("task_data", TaskData()))];
            case "CS_TASK_GET_REQ":
                if (request.Rows("task").Length > 128) return [R("SC_TASK_GET_RSP", ("result", invalid))];
                return [R("SC_TASK_GET_RSP", ("result", 0), ("tasks", request.Rows("task").Select(t =>
                {
                    var s = Data(t.I("task_type"), t.I("task_id")); return Of(("result", s == null ? catalog.Code("ENM_TEXT_TASK_ID_NOT_FOUND") : 0), ("task", s?.Data ?? Of(("task_id", t.I("task_id")), ("task_type", t.I("task_type")))), ("finished", s?.Finished ?? false));
                }).ToArray()))];
            case "CS_TASK_ACCEPT_REQ": case "CS_TASK_ACTIVATE_REQ":
                var response = name.Replace("CS_", "SC_", StringComparison.Ordinal).Replace("_REQ", "_RSP", StringComparison.Ordinal);
                try
                {
                    var existing = Data(kind, task); if (existing?.Finished == true || name == "CS_TASK_ACTIVATE_REQ" && existing == null) throw new ArgumentException("The quest is not active or has already finished.");
                    var data = Begin(kind, task); db.Execute("UPDATE offline_quest SET activated=1 WHERE role=$p0 AND type=$p1 AND task=$p2", role, kind, task); data["is_activated"] = true;
                    List<Envelope> replies = [R(response, ("result", 0), ("task_id", task), ("task_type", kind))];
                    if (existing == null || name == "CS_TASK_ACTIVATE_REQ") replies.Add(Notification(data, existing == null ? "ETASK_ACTION_UPDATE_TYPE_NEW" : "ETASK_ACTION_UPDATE_TYPE_ACTIVATE")); return replies;
                }
                catch (ArgumentException) { return [R(response, ("result", invalid), ("task_id", task), ("task_type", kind))]; }
            case "CS_TASK_ACTION_UPDATE": return UpdateAction(request);
            case "CS_TASK_LOCAL_VAR_UPDATE_REQ":
                var key = (kind, task, request.I("var_id")); var valid = content.Variables.TryGetValue((kind, key.Item3), out var definition) && definition.I("TaskID") == task && Data(kind, task) is { Finished: false };
                if (valid)
                {
                    if (request.Flag("persist")) { db.Execute("INSERT INTO offline_quest_variable VALUES($p0,$p1,$p2,$p3,$p4) ON CONFLICT(role,type,task,var) DO UPDATE SET value=excluded.value", role, kind, task, key.Item3, request.I("value")); sessionVariables.Remove(key); }
                    else sessionVariables[key] = request.I("value");
                }
                return [R("SC_TASK_LOCAL_VAR_UPDATE_RSP", ("result", valid ? 0 : invalid), ("task_type", kind), ("task_id", task), ("var_id", key.Item3), ("value", valid ? request.I("value") : 0))];
            case "CS_TASK_RESET_REQ": return Reset(request);
            case "CS_TASK_TRACK_DATA_REQ":
                return [R("SC_TASK_TRACK_DATA_RSP", ("tracked", db.Query("SELECT map,type,task FROM offline_quest_track WHERE role=$p0 ORDER BY map", role).Select(r => Of(("world_map_id", r.I("map")), ("task", Of(("task_type", r.I("type")), ("task_id", r.I("task")))))).ToArray()))];
            case "CS_TASK_TRACK_REQ": case "CS_TASK_CANCEL_TRACK_REQ": return Track(name, request);
            default: return null;
        }
    }
    private List<Envelope> UpdateAction(Message request)
    {
        var kind = request.I("task_type"); var id = request.I("action_id"); var progress = request.I("progress"); var action = content.Action(kind, id);
        if (action != null && content.QuestActions.Rules.ContainsKey(action.I("server_target_type"))) return ServerActionReport(kind, id, progress, action);
        Envelope Reply(int result, long amount) => R("SC_TASK_ACTION_UPDATE", ("result", result), ("action_id", id), ("task_type", kind), ("progress", amount), ("max_progress", 1));
        if (action?.I("server_target_type") == 46 && progress is 0 or 1)
        {
            var completed = db.Query("SELECT progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND action=$p2", role, kind, id).FirstOrDefault();
            if (completed?.I("progress") == 1) return [Reply(0, 1)];
            foreach (var quest in db.Query("SELECT task,step FROM offline_quest WHERE role=$p0 AND type=$p1 AND finished=0", role, kind))
                if (action.I("origin_step") == quest.I("step") && content.Step(kind, quest.I("step"))?.Numbers("actions").Contains(id) == true)
                    return [Reply(0, 0)]; // Arrival is committed only by CS_FIN_ENTER_MAP.
            return [Reply(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), 0)];
        }
        if (action != null && action.I("server_target_type") == 0 && progress is 0 or 1)
        {
            var old = db.Query("SELECT progress FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND action=$p2", role, kind, id).FirstOrDefault();
            if (old != null && old.I("progress") >= progress) return [Reply(0, old.I("progress"))];
            foreach (var q in db.Query("SELECT task,step FROM offline_quest WHERE role=$p0 AND type=$p1 AND finished=0", role, kind))
            {
                var step = q.I("step"); var definition = content.Step(kind, step);
                if (definition == null || !definition.Numbers("actions").Contains(id) || action.I("origin_step") != step) continue;
                var task = q.I("task"); SetAction(kind, task, id, progress); var data = Data(kind, task)!.Value.Data;
                var amounts = data.Child("current_step").Rows("actions").ToDictionary(a => a.I("action_id"), a => a.I("progress"));
                List<Envelope> replies = [Reply(0, Math.Max(progress, amounts[id]))];
                var required = definition.Numbers("actions").Where(a => content.Action(kind, a)?.Flag("necessary") == true).ToArray();
                if (required.Length == 0 ? progress == 1 : required.All(a => amounts.GetValueOrDefault(a) >= 1)) replies.AddRange(Advance(kind, task).Notifications);
                return replies;
            }
            foreach (var q in db.Query("SELECT task,step,finished FROM offline_quest WHERE role=$p0 AND type=$p1", role, kind))
            {
                var steps = content.Tasks[(kind, q.I("task"))].Numbers("steps"); var origin = action.I("origin_step"); var index = Array.IndexOf(steps, origin);
                if (index >= 0 && content.Step(kind, origin)!.Numbers("actions").Contains(id) && (q.Flag("finished") || index < Array.IndexOf(steps, q.I("step"))))
                { SetAction(kind, q.I("task"), id, progress); return [Reply(0, progress)]; }
            }
        }
        return [Reply(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"), 0)];
    }
    private List<Envelope> Reset(Message request)
    {
        var invalid = catalog.Code("ENM_TEXT_PARAM_NOT_VALID"); if (request.Rows("tasks").Length > 128) return [R("SC_TASK_RESET_RSP", ("result", invalid))];
        List<Message> results = []; List<Envelope> notifications = []; HashSet<(long, long)> seen = [];
        foreach (var t in request.Rows("tasks"))
        {
            var pair = (t.I("task_type"), t.I("task_id")); if (!seen.Add(pair)) continue;
            var valid = content.Tasks.TryGetValue(pair, out var d) && d.I("Resettable") == 1 && Data(pair.Item1, pair.Item2) != null;
            results.Add(Of(("result", valid ? 0 : invalid), ("task", t)));
            if (!valid) continue;
            db.Execute("DELETE FROM offline_quest_action WHERE role=$p0 AND type=$p1 AND task=$p2", role, pair.Item1, pair.Item2);
            db.Execute("DELETE FROM qy_quest_signal WHERE role=$p0 AND type=$p1 AND task=$p2", role, pair.Item1, pair.Item2);
            db.Execute("DELETE FROM qy_quest_pending WHERE role=$p0 AND type=$p1 AND task=$p2", role, pair.Item1, pair.Item2);
            db.Execute("UPDATE offline_quest SET step=$p0,finished=0 WHERE role=$p1 AND type=$p2 AND task=$p3", d!.Numbers("steps")[0], role, pair.Item1, pair.Item2);
            notifications.Add(Notification(Data(pair.Item1, pair.Item2)!.Value.Data, "ETASK_ACTION_UPDATE_TYPE_RESET"));
        }
        return [R("SC_TASK_RESET_RSP", ("result", 0), ("results", results.ToArray())), .. notifications];
    }
    private List<Envelope> Track(string name, Message request)
    {
        var t = request.Child("task"); var kind = t.I("task_type"); var task = t.I("task_id"); var world = request.I("world_map_id");
        var known = content.Worlds.Keys.Concat(content.Worlds.Values.Select(w => w.I("BelongWorldID")))
            .Concat(content.Travel.LoadableMaps.Select(id => content.Maps[id].I("WorldID"))).Where(w => w != 0).ToHashSet();
        var valid = known.Contains(world) && Data(kind, task) is { Finished: false };
        if (valid)
        {
            if (name == "CS_TASK_TRACK_REQ") db.Execute("INSERT INTO offline_quest_track VALUES($p0,$p1,$p2,$p3) ON CONFLICT(role,map) DO UPDATE SET type=excluded.type,task=excluded.task", role, world, kind, task);
            else db.Execute("DELETE FROM offline_quest_track WHERE role=$p0 AND map=$p1 AND type=$p2 AND task=$p3", role, world, kind, task);
        }
        return [R(name.Replace("CS_", "SC_", StringComparison.Ordinal).Replace("_REQ", "_RSP", StringComparison.Ordinal), ("result", valid ? 0 : catalog.Code("ENM_TEXT_PARAM_NOT_VALID")), ("task", t), ("world_map_id", world))];
    }
    public (string Text, List<Envelope> Notifications) Command(string[] parts)
    {
        if (parts.SequenceEqual(["list"]))
        {
            var active = db.Query("SELECT type,task,step FROM offline_quest WHERE role=$p0 AND finished=0 ORDER BY type,task LIMIT 8", role);
            return (active.Length == 0 ? "No active quests. /quest start <id> [type]; /quest next <id> [type]." : "Active quests: " + string.Join(", ", active.Select(q => $"{q.I("task")} (type {q.I("type")}, step {q.I("step")})")), []);
        }
        if (parts.Length is 2 or 3 && parts[0] is "start" or "next" && parts.Skip(1).All(p => p.Length <= 10 && p.All(char.IsAsciiDigit)))
        {
            var task = long.Parse(parts[1]); var kind = parts.Length == 3 ? long.Parse(parts[2]) : 1;
            if (parts[0] == "next") { var next = Advance(kind, task); return ("DEBUG: quest step skipped manually. " + next.Text, next.Notifications); }
            var existing = Data(kind, task); if (existing?.Finished == true) throw new ArgumentException("The quest has already finished; progress was preserved."); var data = Begin(kind, task);
            var destinations = (content.Step(kind, data.Child("current_step").I("step_id"))?.Numbers("actions") ?? []).Select(a => content.Action(kind, a)).Where(a => a?.I("server_target_type") == 4).Select(a => long.TryParse(a!.Text("server_param1"), out var n) ? n : 0).Where(n => n != 0).Distinct().ToArray();
            var note = "";
            if (destinations.Length == 1 && content.Travel.LoadableMaps.Contains(destinations[0])) { db.SetSetting("quest_initial_map_" + role, Encoding.ASCII.GetBytes(destinations[0].ToString())); note = $" Log in again to load map {destinations[0]}."; }
            return ($"Quest {task} is ready for testing.{note} Cutscenes require the original resources.", existing == null ? [Notification(data, "ETASK_ACTION_UPDATE_TYPE_NEW")] : []);
        }
        return ("/quest list | /quest start <id> [type] | /quest next <id> [type] (debug: skip a step)", []);
    }
}
