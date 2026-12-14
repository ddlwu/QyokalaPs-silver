using Qyokala.Server.Protocol;
using Qyokala.Server.Storage;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed partial class Cases(Catalog catalog, ProfileStore db, Content content, long role, Economy? economyService = null)
{
    private readonly Economy assets = economyService ?? new(catalog, db, content, role);
    public Action<string, Message>? Diagnostic { get; set; }
    private CaseContent Definitions => content.Cases;
    private Envelope R(string name, params (string, object)[] fields) => catalog.Reply(name, Of(fields));
    private int Code(string name) => catalog.Code("ENM_TEXT_CASE_" + name);
    private static Message Empty(long id) => Of(("case_id", id), ("finished_phase", 0), ("clue_status", Array.Empty<Message>()), ("evidence_status", Array.Empty<Message>()), ("published_phases", Array.Empty<long>()), ("ending_phases", Array.Empty<long>()), ("video_played_ids", Array.Empty<long>()), ("reward_claimed", false));
    private (Message State, bool Unlocked) Read(long id)
    {
        if (!Definitions.Cases.ContainsKey(id)) throw new ArgumentException("Authored case definition unavailable: " + id);
        var row = db.Query("SELECT unlocked,data FROM qy_case WHERE role=$p0 AND id=$p1", role, id).SingleOrDefault();
        if (row == null) return (Empty(id), false);
        var bytes = row.Bytes("data"); if (bytes.Length > 65536) throw new ProtocolException("Stored case exceeds bound");
        var state = catalog.Decode("msg.ProcessingCase", bytes); Validate(id, state); return (state, row.Flag("unlocked"));
    }
    private void Validate(long id, Message state)
    {
        var clues = state.Rows("clue_status"); var evidence = state.Rows("evidence_status"); var phase = state.I("finished_phase");
        var published = state.Numbers("published_phases"); var endings = state.Numbers("ending_phases"); var videos = state.Numbers("video_played_ids");
        bool Stage(long stage) => Definitions.Stages.TryGetValue(stage, out var row) && row.I("CaseID") == id;
        if (state.I("case_id") != id || phase != 0 && !Stage(phase) || clues.Length > Definitions.Clues.Count || clues.Select(c => c.I("clue_id")).Distinct().Count() != clues.Length ||
            clues.Any(c => !Definitions.Clues.TryGetValue(c.I("clue_id"), out var row) || row.I("CaseID") != id || c.I("gain_time") is < 0 or > 253402300799 || c.I("node_id") is < 0 or > uint.MaxValue || !c.Flag("on_slot") && (c.I("node_id") != 0 || c.Flag("deduced"))) ||
            clues.Where(c => c.Flag("on_slot") && c.I("node_id") != 0).GroupBy(c => c.I("node_id")).Any(group => group.Count() > 1) ||
            evidence.Select(e => e.I("evidence_id")).Distinct().Count() != evidence.Length || evidence.Any(e => !Definitions.Evidence.TryGetValue(e.I("evidence_id"), out var row) || row.I("CaseID") != id) ||
            published.Distinct().Count() != published.Length || endings.Distinct().Count() != endings.Length || videos.Distinct().Count() != videos.Length ||
            published.Any(stage => !Stage(stage) || Definitions.Stages[stage].I("StageAdvanceType") != 3) || endings.Any(stage => !Stage(stage) || Definitions.Stages[stage].I("EndingType") == 0) || videos.Any(video => !Definitions.AllowedVideos(id).Contains(video)))
            throw new ProtocolException("Stored native case state differs from its authored identities");
        if (phase != 0) _ = StagePath(id, phase);
    }
    private void Save(Message state, bool unlocked)
    {
        var id = state.I("case_id"); Validate(id, state); var bytes = catalog.Encode("msg.ProcessingCase", state);
        if (bytes.Length > 65536) throw new ProtocolException("Case state exceeds storage bound");
        db.Execute("INSERT INTO qy_case VALUES($p0,$p1,$p2,$p3) ON CONFLICT(role,id) DO UPDATE SET unlocked=MAX(unlocked,excluded.unlocked),data=excluded.data", role, id, unlocked ? 1 : 0, bytes);
    }
    private bool Hidden(long id) => db.Query("SELECT 1 FROM qy_unlock WHERE role=$p0 AND kind='case_hidden' AND id=$p1", role, id).Length != 0;
    public bool IsUnlocked(long id) => Definitions.Cases.ContainsKey(id) && Read(id).Unlocked && !Hidden(id);
    public bool HasClue(long id) => Definitions.Clues.TryGetValue(id, out var row) && Read(row.I("CaseID")).State.Rows("clue_status").Any(c => c.I("clue_id") == id);
    private Envelope Updated(Message state) => R("SC_CASE_UPDATE_NTF", ("processing_case", state));
    public List<Envelope> Unlock(long id)
    {
        var (state, unlocked) = Read(id); if (unlocked && !Hidden(id)) return [];
        db.Execute("DELETE FROM qy_unlock WHERE role=$p0 AND kind='case_hidden' AND id=$p1", role, id);
        Save(state, true);
        Diagnostic?.Invoke("CASE_UNLOCKED", Of(("case_id", id)));
        return [R("SC_CASE_RECEIVE_NTF", ("case_id", id), ("clue_status", state.Rows("clue_status")), ("evidence_ids", state.Rows("evidence_status").Select(e => e.I("evidence_id")).ToArray()))];
    }
    public List<Envelope> GrantClue(long id)
    {
        if (!Definitions.Clues.TryGetValue(id, out var definition)) throw new ArgumentException("Authored case clue unavailable: " + id);
        var caseId = definition.I("CaseID"); var (state, unlocked) = Read(caseId);
        if (state.Rows("clue_status").Any(c => c.I("clue_id") == id)) return [];
        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        state["clue_status"] = state.Rows("clue_status").Append(Of(("clue_id", id), ("on_slot", false), ("node_id", 0), ("gain_time", time), ("deduced", false))).ToArray();
        Save(state, unlocked);
        Diagnostic?.Invoke("CASE_CLUE_GRANTED", Of(("case_id", caseId), ("clue_id", id), ("case_unlocked", unlocked)));
        if (!unlocked || Hidden(caseId)) return definition.I("AutoUnlockCase") == 1 ? Unlock(caseId) : [];
        return [R("SC_CASE_NEW_CLUE_NTF", ("clue_id", id), ("gain_time", time))];
    }
    public List<Envelope> GrantEvidence(long id)
    {
        if (!Definitions.Evidence.TryGetValue(id, out var definition)) throw new ArgumentException("Authored case evidence unavailable: " + id);
        var (state, unlocked) = Read(definition.I("CaseID"));
        if (state.Rows("evidence_status").Any(e => e.I("evidence_id") == id)) return [];
        state["evidence_status"] = state.Rows("evidence_status").Append(Of(("evidence_id", id), ("decrypted", false))).ToArray(); Save(state, unlocked);
        return unlocked && !Hidden(definition.I("CaseID")) ? [R("SC_CASE_NEW_EVIDENCE_NTF", ("evidence_id", id))] : [];
    }
    public List<Envelope> Hide(long id)
    {
        var (_, unlocked) = Read(id);
        var fresh = db.Execute("INSERT OR IGNORE INTO qy_unlock VALUES($p0,'case_hidden',$p1)", role, id) == 1;
        return fresh && unlocked ? [R("SC_CASE_HIDE_NTF", ("case_id", id))] : [];
    }
    public List<Envelope> UnlockAll()
    {
        List<Envelope> changes = [];
        db.Atomic(() =>
        {
            foreach (var id in Definitions.Cases.Keys.Order()) changes.AddRange(Unlock(id));
            foreach (var id in Definitions.Clues.Keys.Order()) changes.AddRange(GrantClue(id));
            foreach (var id in Definitions.Evidence.Keys.Order()) changes.AddRange(GrantEvidence(id));
        });
        return changes;
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        var board = Board(name, request); if (board != null) return board;
        if (name == "CS_CASE_DATA")
        {
            var rows = db.Query("SELECT id FROM qy_case WHERE role=$p0 AND unlocked=1 ORDER BY id", role).Where(r => !Hidden(r.I("id"))).Select(r => Read(r.I("id")).State).ToArray();
            return [R("SC_CASE_DATA", ("processing_case", rows), ("finished_case", rows.Where(Finished).Select(r => r.I("case_id")).ToArray()))];
        }
        if (name == "CS_CASE_MARK_VIDEO_PLAYED_REQ")
        {
            var id = request.I("case_id"); var video = request.I("video_playid");
            if (!IsUnlocked(id)) return [R("SC_CASE_MARK_VIDEO_PLAYED_RSP", ("result", Code("NOT_EXIST")), ("case_id", id), ("video_playid", video))];
            if (!Definitions.AllowedVideos(id).Contains(video)) return [R("SC_CASE_MARK_VIDEO_PLAYED_RSP", ("result", Code("VIDEO_PLAYID_INVALID")), ("case_id", id), ("video_playid", video))];
            var state = Read(id).State; state["video_played_ids"] = state.Numbers("video_played_ids").Append(video).Distinct().Order().Cast<object>().ToArray(); Save(state, true);
            return [R("SC_CASE_MARK_VIDEO_PLAYED_RSP", ("result", 0), ("case_id", id), ("video_playid", video))];
        }
        if (name == "CS_CASE_EVIDENCE_DECRYPTED")
        {
            var id = request.I("evidence_id");
            if (!Definitions.Evidence.TryGetValue(id, out var evidence) || !IsUnlocked(evidence.I("CaseID"))) return [R("SC_CASE_EVIDENCE_DECRYPTED", ("result", Code("EVIDENCE_NOT_EXIST")), ("evidence_id", id))];
            var state = Read(evidence.I("CaseID")).State; var owned = state.Rows("evidence_status").SingleOrDefault(e => e.I("evidence_id") == id);
            if (owned == null) return [R("SC_CASE_EVIDENCE_DECRYPTED", ("result", Code("EVIDENCE_NOT_EXIST")), ("evidence_id", id))];
            owned["decrypted"] = true; Save(state, true);
            return [R("SC_CASE_EVIDENCE_DECRYPTED", ("result", 0), ("evidence_id", id)), Updated(state)];
        }
        return null;
    }
}
