using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class MenuContent
{
    public Message Tables { get; }
    public Message Enums { get; }
    public Dictionary<long, Message> NewbieStages { get; }
    public Dictionary<long, Message> NewbieTargets { get; }
    public Dictionary<long, Message> Achievements { get; }
    public Dictionary<long, Message> AchievementGroups { get; }
    public Dictionary<long, Message> StoreGoods { get; }
    public Dictionary<long, Message> WorldSkillNodes { get; }
    public HashSet<long> ChargeTypes { get; }
    public MenuContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "menus_manifest.json")));
        var document = Message.Json(Catalog.VerifiedFile(directory, "menus.json", manifest, "menus_sha256", 2 * 1024 * 1024));
        if (document.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Menu content build differs");
        Tables = document.Child("tables"); Enums = document.Child("enums");
        Dictionary<long, Message> Index(string table)
        {
            var rows = Tables.Rows(table);
            if (rows.Length is < 1 or > 10_000 || rows.Any(r => r.I("ID") is <= 0 or > uint.MaxValue)) throw new ProtocolException("Menu table bounds differ: " + table);
            return rows.ToDictionary(r => r.I("ID"));
        }
        NewbieStages = Index("p_newbiestagetable"); NewbieTargets = Index("p_newbietable");
        Achievements = Index("p_achievementtable"); AchievementGroups = Index("p_achievementgrouptable");
        WorldSkillNodes = Index("p_worldskilltreenodetable");
        StoreGoods = Index("p_storetable_item"); foreach (var pair in Index("p_storetable_gift")) StoreGoods.Add(pair.Key, pair.Value);
        ChargeTypes = Tables.Rows("c_newstoretable").Select(r => r.I("ChargeType")).ToHashSet();
        if (ChargeTypes.Any(id => id <= 0) || NewbieTargets.Values.Any(r => !NewbieStages.ContainsKey(r.I("StageID")) || r.I("NeedCount") <= 0) ||
            Achievements.Values.Any(r => !AchievementGroups.ContainsKey(r.I("GroupID")) || r.I("NeedCount") <= 0) || StoreGoods.Values.Any(r => !ChargeTypes.Contains(r.I("Charge_Type")) || r.I("Item_num") <= 0))
            throw new ProtocolException("Menu content references are invalid");
        foreach (var row in NewbieTargets.Values.Concat(NewbieStages.Values).Concat(Achievements.Values).Concat(AchievementGroups.Values))
            foreach (var reward in row.List("Reward")) _ = EconomyContent.ParseItem((string)reward);
    }
}
