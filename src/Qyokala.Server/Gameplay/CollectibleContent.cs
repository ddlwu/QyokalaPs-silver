using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class CollectibleContent
{
    public Dictionary<string, Dictionary<long, Message>> Cosmetics { get; }
    public Dictionary<long, Message> CharacterSkins { get; }
    public Dictionary<long, Message> Books { get; }
    public Dictionary<long, Message> Furniture { get; }
    public Dictionary<long, string> CosmeticEffects { get; }
    public HashSet<long> BookItems { get; }
    public Dictionary<long, Message> SilverCreatures { get; }
    public Dictionary<long, Message> Guides { get; }
    public Dictionary<long, HashSet<long>> GuideSteps { get; }
    public CollectibleContent(string directory, Message effects)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "collectibles_manifest.json")));
        var document = Message.Json(Catalog.VerifiedFile(directory, "collectibles.json", manifest, "collectibles_sha256", 1024 * 1024));
        if (!string.Equals(document.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Collectible build identity differs");
        var tables = document.Child("tables");
        Dictionary<long, Message> Index(string name)
        {
            var rows = tables.Rows(name); if (rows.Length > 10_000 || rows.Any(r => r.I("ID") <= 0)) throw new ProtocolException("Collectible table exceeds bounds");
            return rows.ToDictionary(r => r.I("ID"));
        }
        Cosmetics = new(StringComparer.Ordinal) { ["head_icon"] = Index("p_headicontable"), ["head_frame"] = Index("p_headframetable"), ["title"] = Index("p_titletable"), ["decoration"] = Index("p_profiledecorationtable") };
        CharacterSkins = Index("p_characterskintable"); Books = Index("c_collectionbookcontenttable"); Furniture = Index("p_homedecorationitemtable");
        SilverCreatures = Index("p_silvercreaturegrowthtable");
        Guides = Index("p_guideplatformtable"); var steps = Index("c_guidesteptable"); GuideSteps = [];
        foreach (var (id, row) in Guides)
        {
            HashSet<long> reachable = [];
            foreach (var platform in new[] { "GuideID_PC", "GuideID_Mobile", "GuideID_Gamepad" })
            {
                var next = row.I(platform); HashSet<long> path = [];
                while (next > 0 && steps.TryGetValue(next, out var step) && path.Add(next))
                {
                    if (path.Count > 2048) throw new ProtocolException("Guide step chain exceeds bound");
                    reachable.Add(next); next = step.I("GuideInstanceID");
                }
            }
            GuideSteps[id] = reachable;
        }
        if (SilverCreatures.Values.Any(r => r.I("Level") is < 1 or > 1000 || r.I("Cost") < 0 || r.I("SummonedID") <= 0)) throw new ProtocolException("Silver creature configuration is invalid");
        BookItems = Books.Values.Select(b => b.I("ItemID")).Where(id => id > 0).ToHashSet();
        CosmeticEffects = new() { [effects.I("AddHeadIcon")] = "head_icon", [effects.I("AddHeadFrame")] = "head_frame", [effects.I("AddTitle")] = "title", [effects.I("AddProfileDecoration")] = "decoration" };
    }
}
