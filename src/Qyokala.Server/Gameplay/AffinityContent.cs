using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class AffinityContent
{
    public HashSet<long> Characters { get; }
    public Dictionary<long, Message> Gifts { get; }
    public Dictionary<(long Character, long Level), Message> Levels { get; }
    public long CharacterDailyLimit { get; }
    public long TotalDailyLimit { get; }
    public long ReturnGiftThreshold { get; }
    public AffinityContent(string directory, Content content)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "affinity_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "affinity.json", manifest, "affinity_sha256", 524288));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Affinity build differs");
        Characters = data.Numbers("characters").ToHashSet();
        Gifts = data.Child("tables").Rows("p_affinitygift").ToDictionary(r => r.I("ID"));
        Levels = data.Child("tables").Rows("p_affinitylevel").ToDictionary(r => (r.I("CharacterID"), r.I("Level")));
        var common = data.Child("tables").Rows("p_affinitycommon").ToDictionary(r => r.I("Key"), r => r.I("Value"));
        long Constant(string name) => common[data.Child("common_keys").I(name)];
        CharacterDailyLimit = Constant("MaxGiftLimitPerCharacter"); TotalDailyLimit = Constant("MaxGiftLimitAllCharacter"); ReturnGiftThreshold = Constant("ReturnGiftAffinityThreshold");
        if (Characters.Count is < 1 or > 256 || Gifts.Count is < 1 or > 1024 || Levels.Count > 8192 || !Characters.IsSubsetOf(content.Characters.Keys) ||
            CharacterDailyLimit is < 1 or > 1000 || TotalDailyLimit < CharacterDailyLimit || TotalDailyLimit > 10000 || ReturnGiftThreshold is < 1 or > 1000000 ||
            Characters.Any(id => !Levels.ContainsKey((id, 1)))) throw new ProtocolException("Affinity bounds or character identities are invalid");
        foreach (var row in Levels.Values)
        {
            var character = row.I("CharacterID"); var level = row.I("Level");
            if (!Characters.Contains(character) || level < 1 || level > Constant("MaxLevelLimit") || level > 1 && !Levels.ContainsKey((character, level - 1)) ||
                row.I("Exp") is < 0 or > 1000000 || row.I("Stage") is < 1 or > 255 || row.I("BreakTaskId") != 0 && !content.Tasks.ContainsKey((1, row.I("BreakTaskId"))))
                throw new ProtocolException("Affinity level references are invalid");
            foreach (var reward in row.List("Reward")) if (!content.Items.ContainsKey(EconomyContent.ParseItem((string)reward).Item)) throw new ProtocolException("Affinity reward references an unknown item");
        }
        if (Gifts.Values.Any(r => !content.Items.ContainsKey(r.I("ID")) || r.I("BasicValue") <= 0 || r.I("BasicValue") > 1000000 || r.I("ExtraValue") is < 0 or > 1000000 || !r.Numbers("PreferCharacters").All(Characters.Contains) || !r.Numbers("LimitCharacters").All(Characters.Contains)))
            throw new ProtocolException("Affinity gift references are invalid");
    }
}
