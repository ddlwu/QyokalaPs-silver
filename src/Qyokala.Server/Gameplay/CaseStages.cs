using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Cases
{
    public Func<long, List<Envelope>>? BeginQuest { get; set; }
    private long[] StagePath(long caseId, long phase)
    {
        if (phase == 0) return [];
        var root = Definitions.Cases[caseId].I("StartStage"); if (root == 0) return [];
        List<long> path = []; HashSet<long> active = [];
        bool Find(long id)
        {
            if (!active.Add(id) || active.Count > 2048) throw new ProtocolException("Case path exceeds bound or contains a cycle");
            path.Add(id); if (id == phase) return true;
            foreach (var next in Definitions.Stages[id].Numbers("NextStageList")) if (Find(next)) return true;
            path.RemoveAt(path.Count - 1); active.Remove(id); return false;
        }
        return Find(root) ? path.ToArray() : throw new ProtocolException("Stored case phase is outside its authored graph");
    }
    private long[] NextStages(Message state)
    {
        var phase = state.I("finished_phase"); var root = Definitions.Cases[state.I("case_id")].I("StartStage");
        return phase == 0 ? root > 0 ? [root] : [] : Definitions.Stages[phase].Numbers("NextStageList");
    }
    private static bool CluesReady(Message state, Message stage)
    {
        var clues = state.Rows("clue_status").ToDictionary(c => c.I("clue_id"));
        return stage.Numbers("ClueIDList").All(id => clues.TryGetValue(id, out var clue) && clue.Flag("on_slot") && clue.Flag("deduced"));
    }
    public bool HasFinishedStage(long id, long stage)
    {
        if (!Definitions.Stages.TryGetValue(stage, out var definition) || definition.I("CaseID") != id) throw new ArgumentException("Authored case stage reference is unavailable");
        var (state, unlocked) = Read(id); if (!unlocked) return false;
        return StagePath(id, state.I("finished_phase")).Contains(stage) || state.Numbers("ending_phases").Any(ending => StagePath(id, ending).Contains(stage));
    }
    private bool Finished(Message state)
        => state.I("finished_phase") > 0 && Definitions.Stages[state.I("finished_phase")].Numbers("NextStageList").Length == 0;
    private void CompleteStage(Message state, long stageId, List<Envelope> changes)
    {
        var stage = Definitions.Stages[stageId]; var id = state.I("case_id");
        if (stage.I("CaseID") != id) throw new ProtocolException("Case cannot advance into another case's stage");
        var fresh = db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,$p1,$p2)", role, "case_stage_" + id, stageId) == 1;
        if (fresh)
        {
            foreach (var task in stage.Numbers("AfterTaskID"))
            {
                if (!content.Tasks.ContainsKey((1, task)) || BeginQuest == null) throw new ArgumentException("Case stage requires an unavailable authored follow-up task: " + task);
                changes.AddRange(BeginQuest(task));
            }
            foreach (var clueId in stage.Numbers("GiveClueIDList"))
            {
                if (state.Rows("clue_status").Any(c => c.I("clue_id") == clueId)) continue;
                var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                state["clue_status"] = state.Rows("clue_status").Append(Of(("clue_id", clueId), ("gain_time", time), ("on_slot", false), ("node_id", 0), ("deduced", false))).ToArray();
                changes.Add(R("SC_CASE_NEW_CLUE_NTF", ("clue_id", clueId), ("gain_time", time)));
            }
        }
        state["finished_phase"] = stageId;
        if (stage.I("EndingType") > 0) state["ending_phases"] = state.Numbers("ending_phases").Append(stageId).Distinct().Order().Cast<object>().ToArray();
        Diagnostic?.Invoke("CASE_STAGE_COMPLETED", Of(("case_id", id), ("stage_id", stageId), ("advance_type", stage.I("StageAdvanceType")), ("first_completion", fresh)));
    }
    private void AdvanceAuto(Message state, List<Envelope> changes)
    {
        for (var pass = 0; pass < Definitions.Stages.Count; pass++)
        {
            var eligible = NextStages(state).Where(id => Definitions.Stages[id].I("StageAdvanceType") == 1 && CluesReady(state, Definitions.Stages[id])).ToArray();
            if (eligible.Length == 0)
            {
                foreach (var next in NextStages(state).Where(id => Definitions.UnknownStageAdvanceTypes.Contains(Definitions.Stages[id].I("StageAdvanceType"))))
                    Diagnostic?.Invoke("CASE_STAGE_RULE_UNAVAILABLE", Of(("case_id", state.I("case_id")), ("stage_id", next), ("advance_type", Definitions.Stages[next].I("StageAdvanceType")), ("reason", "Authored advance value has no recovered behavior; stage remains incomplete")));
                return;
            }
            if (eligible.Length > 1)
            {
                Diagnostic?.Invoke("CASE_BRANCH_PENDING", Of(("case_id", state.I("case_id")), ("reason", "Multiple authored branches satisfy automatic conditions; no branch was guessed"))); return;
            }
            CompleteStage(state, eligible[0], changes);
        }
        throw new ProtocolException("Case automatic stage chain exceeds bound");
    }
    public List<Envelope> AdvanceTaskStage(long id, long stage)
    {
        if (!IsUnlocked(id)) throw new ArgumentException("Case is not unlocked: " + id);
        if (HasFinishedStage(id, stage)) return [];
        List<Envelope> changes = [];
        db.Atomic(() =>
        {
            var state = Read(id).State; AdvanceAuto(state, changes);
            if (!NextStages(state).Contains(stage) || Definitions.Stages[stage].I("StageAdvanceType") != 2 || !CluesReady(state, Definitions.Stages[stage]))
                throw new ArgumentException("Authored task stage is not the next eligible case stage: " + stage);
            CompleteStage(state, stage, changes); AdvanceAuto(state, changes); Save(state, true); changes.Add(Updated(state));
        });
        return changes;
    }
    private List<Envelope> Publish(Message request)
    {
        var id = request.I("case_id");
        if (!IsUnlocked(id)) throw new CaseError(Code("NOT_EXIST"));
        var state = Read(id).State; List<Envelope> changes = []; AdvanceAuto(state, changes);
        var candidates = NextStages(state).Where(stage => Definitions.Stages[stage].I("StageAdvanceType") == 3 && CluesReady(state, Definitions.Stages[stage])).ToArray();
        if (candidates.Length == 0)
        {
            var previous = StagePath(id, state.I("finished_phase")).Reverse().FirstOrDefault(stage => state.Numbers("published_phases").Contains(stage));
            if (previous != 0) return [R("SC_CASE_PUBLISH_RSP", ("result", 0), ("case_id", id), ("already_published", true), ("publish_phase", previous))];
        }
        if (candidates.Length != 1) throw new CaseError(Code("CANNOT_PUBLISH"));
        var stageId = candidates[0]; var repeated = state.Numbers("published_phases").Contains(stageId);
        CompleteStage(state, stageId, changes); state["published_phases"] = state.Numbers("published_phases").Append(stageId).Distinct().Order().Cast<object>().ToArray();
        AdvanceAuto(state, changes); Save(state, true);
        return [R("SC_CASE_PUBLISH_RSP", ("result", 0), ("case_id", id), ("already_published", repeated), ("publish_phase", stageId)), Updated(state), .. changes];
    }
}
