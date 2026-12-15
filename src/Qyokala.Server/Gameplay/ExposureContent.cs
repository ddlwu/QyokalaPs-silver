using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class ExposureContent
{
    public Dictionary<long, long[]> Regions { get; }
    public Dictionary<long, Message[]> Groups { get; } = [];
    public HashSet<long> UnavailableGroups { get; } = [];
    public ExposureContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "exposure_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "exposure.json", manifest, "exposure_sha256", 1048576));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Exposure build differs");
        Regions = data.Child("tables").Rows("p_subregionnpcgroup").ToDictionary(r => r.I("ID"), r => r.Numbers("NPCGroupIDList"));
        var rules = data.Child("tables").Rows("p_npcgroupenterbattle");
        if (Regions.Count is < 1 or > 1024 || rules.Length is < 1 or > 8192 || Regions.Any(p => p.Key <= 0 || p.Value.Length > 512 || p.Value.Distinct().Count() != p.Value.Length || p.Value.Any(id => id is < 1 or > uint.MaxValue)))
            throw new ProtocolException("Exposure metadata exceeds bounds");
        foreach (var group in rules.GroupBy(r => r.I("NPCGroupID")))
        {
            var rows = group.ToArray();
            if (rows.Length != 1 || rows[0].I("TodTime") != 0 || rows[0].I("TodWeather") != 0 || rows[0].Flag("Expand")) { UnavailableGroups.Add(group.Key); continue; }
            var pairs = rows[0].Rows("EnterBattleList");
            if (group.Key is < 1 or > uint.MaxValue || pairs.Length is < 1 or > 512) throw new ProtocolException("Exposure battle choice count is invalid");
            var battles = pairs.Select(pair =>
            {
                var values = pair.List("items").Cast<string>().ToArray();
                if (values.Length != 3 || values[0] != "FIntPoint" || !uint.TryParse(values[1], NumberStyles.None, CultureInfo.InvariantCulture, out var battle) || battle == 0 || !uint.TryParse(values[2], NumberStyles.None, CultureInfo.InvariantCulture, out var weight))
                    throw new ProtocolException("Authored exposure battle/weight pair is malformed");
                return Of(("battle_id", battle), ("weight", weight));
            }).ToArray();
            if (battles.Sum(b => b.I("weight")) == 0) UnavailableGroups.Add(group.Key); else Groups.Add(group.Key, battles);
        }
        UnavailableGroups.UnionWith(Regions.Values.SelectMany(r => r).Where(id => !Groups.ContainsKey(id)));
    }
}
