using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Cases
{
    private List<Envelope> Back(Message request)
    {
        var id = request.I("case_id"); var mode = request.I("back_type");
        if (!IsUnlocked(id)) throw new CaseError(Code("NOT_EXIST"));
        if (Definitions.Cases[id].I("CaseType") != 3) throw new CaseError(Code("NOT_DEDUCTION"));
        var rollback = catalog.Enum("EnmCaseBackType", "ENM_CASE_BACK_TYPE_ROLLBACK"); var traceback = catalog.Enum("EnmCaseBackType", "ENM_CASE_BACK_TYPE_TRACEBACK");
        if (mode != rollback && mode != traceback) throw new CaseError(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"));
        var state = Read(id).State; var path = StagePath(id, state.I("finished_phase"));
        var checkpoint = Definitions.Cases[id].Numbers("SaveStage").LastOrDefault(path.Contains);
        if (checkpoint == 0) throw new CaseError(Code("CANNOT_BACK"));
        var phase = state.I("finished_phase"); var current = Definitions.Stages[phase]; var ending = 0L;
        if (current.I("EndingType") > 0) ending = phase;
        else if (current.I("StageAdvanceType") == 3 && current.Numbers("NextStageList").Length == 1) ending = current.Numbers("NextStageList")[0];
        var afterStory = ending > 0 && state.Numbers("ending_phases").Contains(ending);
        var locked = !afterStory && current.Numbers("NextStageList").Any(next => Definitions.Stages[next].I("EndingType") > 0);
        if (locked || mode != (afterStory ? traceback : rollback)) throw new CaseError(Code("CANNOT_BACK"));
        var retainedClues = StagePath(id, checkpoint).SelectMany(stage => Definitions.Stages[stage].Numbers("ClueIDList")).ToHashSet();
        foreach (var clue in state.Rows("clue_status"))
            if (!retainedClues.Contains(clue.I("clue_id"))) { clue["on_slot"] = false; clue["node_id"] = 0; clue["deduced"] = false; }
        state["finished_phase"] = checkpoint; Save(state, true);
        Diagnostic?.Invoke("CASE_CHECKPOINT_RESTORED", Of(("case_id", id), ("stage_id", checkpoint), ("back_type", mode), ("preserved_ending_count", state.Numbers("ending_phases").Length)));
        return [R("SC_CASE_BACK_RSP", ("result", 0), ("back_type", mode), ("processing_case", state))];
    }
    private List<Envelope> ClaimReward(Message request)
    {
        var id = request.I("case_id"); if (!IsUnlocked(id)) throw new CaseError(Code("NOT_EXIST"));
        var state = Read(id).State;
        if (!Finished(state)) throw new CaseError(Code("NOT_FINISHED"));
        if (state.Flag("reward_claimed")) throw new CaseError(Code("REWARD_ALREADY_CLAIMED"));
        var reward = Definitions.Cases[id].I("Reward"); if (reward == 0) throw new CaseError(Code("NO_REWARD"));
        var source = "case:" + id; var granted = assets.Reward(source, reward);
        var receipt = db.Query("SELECT state,detail FROM qy_reward_receipt WHERE role=$p0 AND source=$p1", role, source).SingleOrDefault();
        if (!granted.Granted && receipt?.Text("state") != "granted")
        {
            Diagnostic?.Invoke("CASE_REWARD_PENDING", Of(("case_id", id), ("reward_id", reward), ("reason", receipt?.Text("detail") ?? "Reward definition is unavailable")));
            return [R("SC_CASE_CLAIM_REWARD_RSP", ("result", catalog.Code("ENM_TEXT_CMD_FORBIDDEN_BY_SERVER")), ("case_id", id))];
        }
        state["reward_claimed"] = true; Save(state, true);
        var items = assets.FixedDrop(reward).Select(pair => Of(("item_id", pair.Item), ("count", pair.Count))).ToArray();
        return [R("SC_CASE_CLAIM_REWARD_RSP", ("result", 0), ("case_id", id), ("reward_items", items)), Updated(state), .. granted.Notifications];
    }
}
