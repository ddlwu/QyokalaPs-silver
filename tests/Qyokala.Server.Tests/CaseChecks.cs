using System.Text.Json;
using Qyokala.Server.Gameplay;
using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

internal static class CaseChecks
{
    public static void Run(Catalog catalog, Content content, string data, string temp, Action<bool, string> check)
    {
        var path = Path.Combine(temp, "native-cases.sqlite3"); const long role = GameApplication.Role;
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var app = new GameApplication(catalog, db, content, 103, 32014); var cases = app.Quests.Cases;
            Message Data() => catalog.Decode(cases.Handle("CS_CASE_DATA", new())!.Single());
            Message Mark(long id, long video) => catalog.Decode(cases.Handle("CS_CASE_MARK_VIDEO_PLAYED_REQ", Of(("case_id", id), ("video_playid", video)))!.Single());
            check(content.Cases.Cases.Count == 28 && content.Cases.Stages.Count == 238 && content.Cases.Clues.Count == 221 && content.Cases.MissingClientStageReferences.SequenceEqual(new long[] { 20021060 }) && content.Cases.UnknownStageAdvanceTypes.SequenceEqual(new long[] { 4 }), "Native case metadata retains all authored definitions and identifies the unmatched client stage and unnamed advance type instead of inventing them");
            check(Data().Rows("processing_case").Length == 0 && db.Query("SELECT * FROM qy_case").Length == 0, "Opening case data does not unlock an unearned case or populate fabricated progress");
            check(cases.GrantClue(1002201).Count == 0 && cases.HasClue(1002201) && !cases.IsUnlocked(1002), "A clue received before its case is retained privately until the actual case unlock");
            var before = db.Query("SELECT data FROM qy_case WHERE id=1002").Single().Bytes("data");
            check(cases.GrantClue(1002201).Count == 0 && before.SequenceEqual(db.Query("SELECT data FROM qy_case WHERE id=1002").Single().Bytes("data")), "Duplicate clue acquisition preserves the original gain timestamp and state");
            var unlocked = catalog.Decode(cases.Unlock(1002).Single());
            check(unlocked.I("case_id") == 1002 && unlocked.Rows("clue_status").Single().I("clue_id") == 1002201 && unlocked.Rows("clue_status").Single().I("gain_time") > 0, "Current-build unlock notification uses native ClueStatus records with gain times rather than the older repeated-ID layout");
            check(cases.Unlock(1002).Count == 0 && Data().Rows("processing_case").Single().I("case_id") == 1002, "Case unlock is idempotent and the query returns only unlocked native state");
            var clue = catalog.Decode(cases.GrantClue(1002202).Single());
            check(clue.I("clue_id") == 1002202 && clue.I("gain_time") > 0, "New clue notification uses the recovered official-build gain_time field");
            var auto = content.Cases.Clues.Values.First(c => c.I("AutoUnlockCase") == 1 && c.I("CaseID") != 1002);
            check(cases.GrantClue(auto.I("ID")).Any(r => r.Command == catalog.Ids["SC_CASE_RECEIVE_NTF"]) && cases.IsUnlocked(auto.I("CaseID")), "Only the authored AutoUnlockCase flag allows a clue to unlock its parent case");
            var video = content.Cases.AllowedVideos(1002).First();
            check(Mark(1002, video).I("result") == 0 && Mark(1002, video).I("result") == 0 && Data().Rows("processing_case").Single(c => c.I("case_id") == 1002).Numbers("video_played_ids").SequenceEqual(new[] { video }), "A case records only its own authored performance video and repeated completion is idempotent");
            var foreign = content.Cases.Videos.Except(content.Cases.AllowedVideos(1002)).First();
            check(Mark(1002, foreign).I("result") == catalog.Code("ENM_TEXT_CASE_VIDEO_PLAYID_INVALID") && Mark(1003, foreign).I("result") == catalog.Code("ENM_TEXT_CASE_NOT_EXIST"), "Foreign video identities and locked cases receive the exact native errors without new ownership");
            cases.GrantEvidence(1003); var received = catalog.Decode(cases.Unlock(1003).Single());
            check(received.Numbers("evidence_ids").SequenceEqual(new long[] { 1003 }), "Evidence acquired before unlock is included in the native case receive notification");
            var decrypted = cases.Handle("CS_CASE_EVIDENCE_DECRYPTED", Of(("evidence_id", 1003)))!;
            check(catalog.Decode(decrypted[0]).I("result") == 0 && catalog.Decode(decrypted[1]).Child("processing_case").Rows("evidence_status").Single().Flag("decrypted"), "Owned evidence decryption persists and sends its complete native case update");
            var snapshot = JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")); var rejected = false;
            try { db.Atomic(() => { cases.Unlock(4003); cases.GrantClue(long.MaxValue); }); } catch (ArgumentException) { rejected = true; }
            check(rejected && snapshot == JsonSerializer.Serialize(db.Query("SELECT * FROM qy_case ORDER BY id")), "A later invalid clue rolls back an earlier case unlock within one transaction");
            var all = cases.UnlockAll();
            check(Data().Rows("processing_case").Length == 28 && Data().Rows("processing_case").Sum(c => c.Rows("clue_status").Length) == 221 && Data().Rows("processing_case").All(c => c.I("finished_phase") == 0 && !c.Flag("reward_claimed")), "Explicit local admin unlock supplies all actual cases and clues without completing deductions, phases or rewards");
            check(all.Count > 0 && cases.UnlockAll().Count == 0, "Repeated full case admin unlock cannot replay acquisition notifications");
            check(catalog.Decode(cases.Hide(1001).Single()).I("case_id") == 1001 && cases.Hide(1001).Count == 0 && Data().Rows("processing_case").Length == 27 && db.Query("SELECT * FROM qy_case WHERE id=1001").Length == 1, "Native case hide removes the visible entry idempotently while retaining its owned state");
        }
        using (var db = new ProfileStore(path, Path.Combine(data, "schema.sql")))
        {
            var cases = new Cases(catalog, db, content, role); var rows = catalog.Decode(cases.Handle("CS_CASE_DATA", new())!.Single()).Rows("processing_case");
            check(rows.Length == 27 && rows.All(c => c.I("case_id") != 1001) && rows.Single(c => c.I("case_id") == 1002).Numbers("video_played_ids").Length == 1 && rows.Single(c => c.I("case_id") == 1003).Rows("evidence_status").Single().Flag("decrypted"), "Native case ownership, hidden entries, evidence and replay suppression survive a database reopen");
            check(cases.Unlock(1001).Count == 1 && cases.IsUnlocked(1001), "An explicit authored or admin case unlock can restore a hidden case without creating a second owned row");
            var original = db.Query("SELECT data FROM qy_case WHERE id=3001").Single().Bytes("data");
            var corrupt = catalog.Decode("msg.ProcessingCase", original); corrupt["published_phases"] = new object[] { 3001101L };
            db.Execute("UPDATE qy_case SET data=$p0 WHERE id=3001", catalog.Encode("msg.ProcessingCase", corrupt));
            var rejected = false; try { cases.Handle("CS_CASE_DATA", new()); } catch (ProtocolException) { rejected = true; }
            check(rejected, "A task stage forged as a published phase is rejected before native case state is served");
            corrupt = catalog.Decode("msg.ProcessingCase", original);
            foreach (var clue in corrupt.Rows("clue_status").Take(2)) { clue["on_slot"] = true; clue["node_id"] = 1; }
            db.Execute("UPDATE qy_case SET data=$p0 WHERE id=3001", catalog.Encode("msg.ProcessingCase", corrupt));
            rejected = false; try { cases.Handle("CS_CASE_DATA", new()); } catch (ProtocolException) { rejected = true; }
            check(rejected, "Two stored clues occupying the same nonzero node are rejected rather than rendering an inconsistent board");
            db.Execute("UPDATE qy_case SET data=$p0 WHERE id=3001", original);
        }
    }
}
