using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class CaseContent
{
    public Dictionary<long, Message> Cases { get; }
    public Dictionary<long, Message> Stages { get; }
    public Dictionary<long, Message> Clues { get; }
    public Dictionary<long, Message> Evidence { get; }
    public Dictionary<long, Message> ClientStages { get; }
    public Dictionary<long, Message> ClueUi { get; }
    public Dictionary<long, Message> CaseUi { get; }
    public HashSet<long> Videos { get; }
    public Message[] Placements { get; }
    public long[] MissingClientStageReferences { get; }
    public long[] UnknownStageAdvanceTypes { get; }
    public CaseContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "case_mechanics_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "case_mechanics.json", manifest, "case_mechanics_sha256", 1024 * 1024));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Case content build differs");
        var tables = data.Child("tables");
        Dictionary<long, Message> Index(string name)
        {
            var rows = tables.Rows(name);
            if (rows.Length > 10000 || rows.Any(r => r.I("ID") is <= 0 or > uint.MaxValue)) throw new ProtocolException("Case content count or ID exceeds bound");
            return rows.ToDictionary(r => r.I("ID"));
        }
        Cases = Index("p_casetable"); Stages = Index("p_casestagetable"); Clues = Index("p_casecluetable"); Evidence = Index("p_caseevidencetable");
        ClientStages = Index("c_casestagetable"); ClueUi = Index("c_caseclueuitable"); CaseUi = Index("c_caseuitable"); Videos = Index("c_caseperform").Keys.ToHashSet(); Placements = tables.Rows("c_casestageclueplacement");
        if (Cases.Count is < 1 or > 128 || Stages.Count > 2048 || Clues.Count > 4096 || Placements.Length > 4096) throw new ProtocolException("Case graph exceeds bound");
        foreach (var row in Clues.Values)
            if (!Cases.ContainsKey(row.I("CaseID")) || row.I("CluePutType") is not (1 or 2) || row.I("ClueSourceType") is not (1 or 2) || row.I("AutoUnlockCase") is < 0 or > 1) throw new ProtocolException("Case clue references or recovered enums differ");
        foreach (var row in Evidence.Values) if (!Cases.ContainsKey(row.I("CaseID"))) throw new ProtocolException("Case evidence reference differs");
        foreach (var stage in Stages.Values)
        {
            var id = stage.I("CaseID");
            if (!Cases.ContainsKey(id) || stage.I("StageAdvanceType") is < 1 or > 255 || stage.I("EndingType") is < 0 or > 2 ||
                stage.Numbers("NextStageList").Any(next => !Stages.TryGetValue(next, out var row) || row.I("CaseID") != id) ||
                stage.Numbers("ClueIDList").Concat(stage.Numbers("GiveClueIDList")).Any(clue => !Clues.TryGetValue(clue, out var row) || row.I("CaseID") != id)) throw new ProtocolException("Case stage references or enums differ");
        }
        foreach (var row in Cases.Values)
        {
            if (row.I("CaseType") is < 1 or > 4 || row.I("MultiEnding") is < 0 or > 1 || row.I("StartStage") > 0 && (!Stages.TryGetValue(row.I("StartStage"), out var start) || start.I("CaseID") != row.I("ID"))) throw new ProtocolException("Case root differs");
            HashSet<long> active = []; HashSet<long> visited = [];
            void Visit(long id)
            {
                if (active.Contains(id)) throw new ProtocolException("Authored case graph contains a cycle");
                if (!visited.Add(id)) return;
                active.Add(id); foreach (var next in Stages[id].Numbers("NextStageList")) Visit(next); active.Remove(id);
            }
            if (row.I("StartStage") > 0) Visit(row.I("StartStage"));
            if (row.Numbers("SaveStage").Any(id => !visited.Contains(id))) throw new ProtocolException("Case checkpoint is outside its root graph");
        }
        MissingClientStageReferences = ClientStages.Values.Where(r => r.I("ServerStageID") != 0 && !Stages.ContainsKey(r.I("ServerStageID"))).Select(r => r.I("ID")).Order().ToArray();
        UnknownStageAdvanceTypes = Stages.Values.Select(r => r.I("StageAdvanceType")).Except(new long[] { 1, 2, 3 }).Distinct().Order().ToArray();
    }
    public HashSet<long> AllowedVideos(long id)
    {
        if (!CaseUi.TryGetValue(id, out var ui)) return [];
        return ui.Numbers("StageIDList").Where(ClientStages.ContainsKey).Select(stage => ClientStages[stage].I("StagePerformID"))
            .Concat([ui.I("InitialPerformID"), ui.I("AcceptPerformID")]).Where(Videos.Contains).ToHashSet();
    }
}
