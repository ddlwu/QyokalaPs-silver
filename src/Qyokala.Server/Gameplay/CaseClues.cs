using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Cases
{
    private sealed class CaseError(int result) : Exception { public int Result { get; } = result; }
    private HashSet<long> AllowedNodes(Message state, long clue)
    {
        var stages = NextStages(state).ToHashSet();
        var clientStages = Definitions.ClientStages.Values.Where(s => stages.Contains(s.I("ServerStageID"))).Select(s => s.I("ID")).ToHashSet();
        var nodes = Definitions.Placements.Where(p => p.I("CaseID") == state.I("case_id") && p.I("ClueID") == clue && clientStages.Contains(p.I("StageID"))).Select(p => p.I("NodeID")).ToHashSet();
        if (nodes.Count == 0 && Definitions.ClueUi.TryGetValue(clue, out var ui)) nodes.UnionWith(ui.Numbers("NodeID"));
        return nodes;
    }
    private long ClueCase(long[] ids)
    {
        if (ids.Length is < 1 or > 128 || ids.Distinct().Count() != ids.Length) throw new CaseError(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"));
        if (ids.Any(id => !Definitions.Clues.ContainsKey(id))) throw new CaseError(Code("CLUE_NOT_EXIST"));
        var cases = ids.Select(id => Definitions.Clues[id].I("CaseID")).Distinct().ToArray();
        if (cases.Length != 1) throw new CaseError(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"));
        if (!IsUnlocked(cases[0])) throw new CaseError(Code("NOT_EXIST"));
        return cases[0];
    }
    private List<Envelope> PutClues(Message request)
    {
        var requested = request.Rows("clues"); var id = ClueCase(requested.Select(c => c.I("clue_id")).ToArray()); var state = Read(id).State;
        var owned = state.Rows("clue_status").ToDictionary(c => c.I("clue_id")); var changed = new List<Message>();
        foreach (var row in requested)
        {
            var clueId = row.I("clue_id"); var node = row.I("node_id");
            if (!owned.TryGetValue(clueId, out var clue)) throw new CaseError(Code("CLUE_NOT_EXIST"));
            if (node < 0 || node > uint.MaxValue || node == 0 && Definitions.Clues[clueId].I("CluePutType") != 2 || node != 0 && !AllowedNodes(state, clueId).Contains(node)) throw new CaseError(catalog.Code("ENM_TEXT_PARAM_NOT_VALID"));
            if (clue.Flag("on_slot"))
            {
                if (clue.I("node_id") != node) throw new CaseError(Code("CLUE_ALREADY_PUT"));
                changed.Add(clue.Copy()); continue;
            }
            if (node != 0 && owned.Values.Any(c => c.I("clue_id") != clueId && c.Flag("on_slot") && c.I("node_id") == node)) throw new CaseError(Code("CLUE_NODE_CONFLICT"));
            var reachedCheckpoint = Definitions.Cases[id].Numbers("SaveStage").Any(stage => StagePath(id, state.I("finished_phase")).Contains(stage));
            clue["on_slot"] = true; clue["node_id"] = node; clue["deduced"] = Definitions.Cases[id].I("MultiEnding") != 1 || !reachedCheckpoint;
            changed.Add(clue.Copy());
        }
        List<Envelope> notifications = []; AdvanceAuto(state, notifications); Save(state, true);
        return [R("SC_CASE_CLUE_PUT", ("result", 0), ("clues", changed.ToArray()), ("case_id", id), ("finished_phase", state.I("finished_phase"))), Updated(state), .. notifications];
    }
    private List<Envelope> UnputClue(Message request)
    {
        var clueId = request.I("clue_id"); var id = ClueCase([clueId]); var state = Read(id).State;
        var clue = state.Rows("clue_status").SingleOrDefault(c => c.I("clue_id") == clueId) ?? throw new CaseError(Code("CLUE_NOT_EXIST"));
        if (!clue.Flag("on_slot")) throw new CaseError(Code("CLUE_NOT_PUT"));
        if (clue.Flag("deduced")) throw new CaseError(Code("CLUE_CANNOT_UNPUT"));
        clue["on_slot"] = false; clue["node_id"] = 0; Save(state, true);
        return [R("SC_CASE_CLUE_UNPUT_RSP", ("result", 0), ("clue_id", clueId), ("case_id", id)), Updated(state)];
    }
    private List<Envelope> DeduceClues(Message request)
    {
        var ids = request.Numbers("clue_ids"); var id = ClueCase(ids); var state = Read(id).State; var owned = state.Rows("clue_status").ToDictionary(c => c.I("clue_id"));
        foreach (var clueId in ids)
        {
            if (!owned.TryGetValue(clueId, out var clue)) throw new CaseError(Code("CLUE_NOT_EXIST"));
            if (!clue.Flag("on_slot")) throw new CaseError(Code("CLUE_NOT_PUT"));
            clue["deduced"] = true;
        }
        List<Envelope> notifications = []; AdvanceAuto(state, notifications); Save(state, true);
        return [R("SC_CASE_CLUE_DEDUCE_RSP", ("result", 0), ("clue_ids", ids), ("case_id", id)), Updated(state), .. notifications];
    }
    private List<Envelope>? Board(string name, Message request)
    {
        if (name is not ("CS_CASE_CLUE_PUT" or "CS_CASE_CLUE_UNPUT_REQ" or "CS_CASE_CLUE_DEDUCE_REQ" or "CS_CASE_PUBLISH_REQ" or "CS_CASE_BACK_REQ" or "CS_CASE_CLAIM_REWARD_REQ")) return null;
        List<Envelope>? output = null;
        try
        {
            db.Atomic(() => output = name switch { "CS_CASE_CLUE_PUT" => PutClues(request), "CS_CASE_CLUE_UNPUT_REQ" => UnputClue(request), "CS_CASE_CLUE_DEDUCE_REQ" => DeduceClues(request), "CS_CASE_PUBLISH_REQ" => Publish(request), "CS_CASE_BACK_REQ" => Back(request), "CS_CASE_CLAIM_REWARD_REQ" => ClaimReward(request), _ => throw new ProtocolException("Unreachable case operation") });
        }
        catch (CaseError error)
        {
            Diagnostic?.Invoke("CASE_OPERATION_REJECTED", Of(("command_name", name), ("result", error.Result)));
            var response = name.Replace("CS_", "SC_", StringComparison.Ordinal); if (response.EndsWith("_REQ", StringComparison.Ordinal)) response = response[..^4] + "_RSP";
            return [R(response, ("result", error.Result))];
        }
        return output;
    }
}
