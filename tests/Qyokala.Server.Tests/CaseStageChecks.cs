using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class CaseStageChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        const long role = GameApplication.Role;
        using var db = new ProfileStore(Path.Combine(temp, "case-stage-workflow.sqlite3"), Path.Combine(data, "schema.sql"));
        var app = new GameApplication(catalog, db, content, 105, 32014); var cases = app.Quests.Cases;
        Message Call(string name, Message request) => catalog.Decode(cases.Handle(name, request)![0]);
        Message Snapshot(long id) => catalog.Decode(cases.Handle("CS_CASE_DATA", new())!.Single()).Rows("processing_case").Single(c => c.I("case_id") == id);
        Message Put(params long[] ids) => Call("CS_CASE_CLUE_PUT", Of(("clues", ids.Select(id => Of(("clue_id", id), ("node_id", content.Cases.ClueUi[id].Numbers("NodeID")[0]))).ToArray())));
        Message Deduce(params long[] ids) => Call("CS_CASE_CLUE_DEDUCE_REQ", Of(("clue_ids", ids)));
        long Phase(long id) => Snapshot(id).I("finished_phase");
        cases.Unlock(1002); foreach (var id in Enumerable.Range(1002201, 7)) cases.GrantClue(id);
        var before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id"));
        var invalidBatch = Of(("clues", new[] { Of(("clue_id", 1002201), ("node_id", 1002201)), Of(("clue_id", 1002202), ("node_id", 999999)) }));
        check(Call("CS_CASE_CLUE_PUT", invalidBatch).I("result") != 0 && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "An invalid later clue placement rolls back every earlier placement and automatic stage change in its batch");
        check(Put(1002201).I("result") == 0 && Phase(1002) == 1002102 && Snapshot(1002).Rows("clue_status").Single(c => c.I("clue_id") == 1002201).Flag("deduced"), "Normal case clue placement marks the actual clue deduced and traverses the authored empty automatic opening stages");
        check(Put(1002201).I("result") == 0 && Phase(1002) == 1002102, "Retry of an identical placed clue cannot advance an unsatisfied case stage");
        check(Call("CS_CASE_CLUE_UNPUT_REQ", Of(("clue_id", 1002201))).I("result") == catalog.Code("ENM_TEXT_CASE_CLUE_CANNOT_UNPUT"), "A committed deduced clue cannot be removed from the case graph");
        check(Put(1002202, 1002203).I("result") == 0 && Phase(1002) == 1002103 && !cases.HasFinishedStage(1002, 1002104), "The three authored opening clues complete their case stage and stop at the real task-controlled successor");
        var rejected = false; before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id"));
        try { cases.AdvanceTaskStage(1002, 1002106); } catch (ArgumentException) { rejected = true; }
        check(rejected && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "A case task action cannot jump past the required immediate successor");
        app.Quests.CurrentMap = 100001001001; app.Quests.Begin(1, 11005);
        db.Execute("UPDATE offline_quest SET step=11005003 WHERE role=$p0 AND type=1 AND task=11005", role);
        var action = catalog.Decode(app.Quests.Handle("CS_TASK_ACTION_UPDATE", Of(("task_type", 1), ("action_id", 1100500301), ("progress", 1)))![0]);
        check(action.I("result") == 0 && action.I("progress") == 1 && Phase(1002) == 1002104, "The exact authored story action 1100500301 advances its matching type-Task case stage through the quest receipt gate");
        check(Put(1002204).I("result") == 0 && Phase(1002) == 1002105 && Put(1002205, 1002206, 1002207).I("result") == 0 && Phase(1002) == 1002106, "Remaining authored main-case clues reach the actual leaf without skipping a task stage");
        check(catalog.Decode(cases.Handle("CS_CASE_DATA", new())!.Single()).Numbers("finished_case").Contains(1002) && Call("CS_CASE_CLAIM_REWARD_REQ", Of(("case_id", 1002))).I("result") == catalog.Code("ENM_TEXT_CASE_NO_REWARD"), "Finished-case identity is derived from the real graph leaf and does not invent a reward absent from P_CaseTable");
        cases.Unlock(3001); foreach (var id in Enumerable.Range(3001201, 12)) cases.GrantClue(id);
        cases.AdvanceTaskStage(3001, 3001101);
        Put(3001201, 3001202); Put(3001203); cases.AdvanceTaskStage(3001, 3001104);
        Put(3001204, 3001205); cases.AdvanceTaskStage(3001, 3001106); Put(3001206, 3001207); cases.AdvanceTaskStage(3001, 3001108);
        check(Phase(3001) == 3001108 && Snapshot(3001).Rows("clue_status").Where(c => c.I("clue_id") <= 3001207).All(c => c.Flag("deduced")) && cases.HasClue(3001217), "Multi-ending case follows its authored initial sequence, grants the configured stage clue and reaches its checkpoint before requiring explicit deduction");
        check(Put(3001208).I("result") == 0 && !Snapshot(3001).Rows("clue_status").Single(c => c.I("clue_id") == 3001208).Flag("deduced") && Phase(3001) == 3001108, "After the authored checkpoint, a placed multi-ending clue remains undeduced until the native deduce request");
        check(Call("CS_CASE_CLUE_UNPUT_REQ", Of(("clue_id", 3001208))).I("result") == 0 && Call("CS_CASE_CLUE_UNPUT_REQ", Of(("clue_id", 3001208))).I("result") == catalog.Code("ENM_TEXT_CASE_CLUE_NOT_PUT"), "Undeduced checkpoint clues can be removed and an already removed clue receives the native error");
        Put(3001208); Put(3001209);
        check(Deduce(3001208, 3001209).I("result") == 0 && Phase(3001) == 30011101, "Exact first-branch deduction selects its authored branch and empty successor without choosing the alternate branch");
        Put(3001211, 3001212);
        check(Phase(3001) == 30011101 && Deduce(3001211, 3001212).I("result") == 0 && Phase(3001) == 30011111, "A multi-ending case waits for explicit deduction before entering the publish predecessor");
        var published = Call("CS_CASE_PUBLISH_REQ", Of(("case_id", 3001)));
        check(published.I("result") == 0 && published.I("publish_phase") == 300111110 && Phase(3001) == 300111110, "Native publish selects the one eligible authored publish stage and waits for its story ending");
        check(Call("CS_CASE_PUBLISH_REQ", Of(("case_id", 3001))).Flag("already_published") && Phase(3001) == 300111110, "A retried publish reports its prior phase instead of advancing the next story stage");
        var rollback = catalog.Enum("EnmCaseBackType", "ENM_CASE_BACK_TYPE_ROLLBACK"); var traceback = catalog.Enum("EnmCaseBackType", "ENM_CASE_BACK_TYPE_TRACEBACK");
        check(Call("CS_CASE_BACK_REQ", Of(("case_id", 3001), ("back_type", rollback))).I("result") == catalog.Code("ENM_TEXT_CASE_CANNOT_BACK"), "Case back remains locked while the published ending story is unfinished");
        cases.AdvanceTaskStage(3001, 30011121);
        check(Snapshot(3001).Numbers("ending_phases").Contains(30011121) && cases.HasFinishedStage(3001, 300111110), "Finishing the authored ending task records its real ending identity and published predecessor");
        var ownedBeforeBack = Snapshot(3001).Rows("clue_status").ToDictionary(c => c.I("clue_id"), c => c.I("gain_time"));
        var restored = Call("CS_CASE_BACK_REQ", Of(("case_id", 3001), ("back_type", traceback)));
        check(restored.I("result") == 0 && restored.Child("processing_case").I("finished_phase") == 3001108 && restored.Child("processing_case").Numbers("ending_phases").Contains(30011121), "Native traceback restores the actual checkpoint while preserving the acquired ending history");
        var returnedClues = Snapshot(3001).Rows("clue_status");
        check(returnedClues.Length == ownedBeforeBack.Count && returnedClues.All(c => ownedBeforeBack[c.I("clue_id")] == c.I("gain_time")) && returnedClues.Where(c => c.I("clue_id") <= 3001207).All(c => c.Flag("on_slot") && c.Flag("deduced")) && returnedClues.Where(c => c.I("clue_id") >= 3001208).All(c => !c.Flag("on_slot") && !c.Flag("deduced") && c.I("node_id") == 0), "Checkpoint return retains ownership, acquisition times and prefix deductions while releasing only branch placements");
        check(cases.HasFinishedStage(3001, 30011121), "An acquired ending's quest condition survives traceback without pretending the current branch remains complete");
        var mixed = Of(("clues", new[] { Of(("clue_id", 1002201), ("node_id", 1002201)), Of(("clue_id", 3001208), ("node_id", 3001208)) }));
        before = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id"));
        check(Call("CS_CASE_CLUE_PUT", mixed).I("result") != 0 && before == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "A mixed-case clue batch cannot move or deduce either case's state");
        check(db.Query("PRAGMA quick_check")[0].Text("quick_check") == "ok", "Complete main-case and branching deduction workflows retain SQLite integrity");
    }
}
