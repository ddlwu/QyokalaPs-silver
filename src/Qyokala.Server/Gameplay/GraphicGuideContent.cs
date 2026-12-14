using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class GraphicGuideContent
{
    public Dictionary<long, Message> Guides { get; }
    public Dictionary<long, Message> UnlockEvents { get; }
    public Message UnlockTypes { get; }
    public GraphicGuideContent(string directory, SystemsContent systems)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "graphic_guides_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "graphic_guides.json", manifest, "graphic_guides_sha256", 1024 * 1024));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Graphic-guide build differs");
        Dictionary<long, Message> Index(string name)
        {
            var rows = data.Rows(name);
            if (rows.Length is < 1 or > 10_000 || rows.Any(r => r.I("ID") is <= 0 or > uint.MaxValue)) throw new ProtocolException("Graphic-guide content bounds differ");
            return rows.ToDictionary(r => r.I("ID"));
        }
        Guides = Index("guides"); UnlockEvents = Index("unlock_events"); UnlockTypes = data.Child("unlock_types");
        if (UnlockTypes.I("UnlockAnd") <= 0 || UnlockTypes.I("UnlockOr") <= 0 || UnlockTypes.I("UnlockAnd") == UnlockTypes.I("UnlockOr")) throw new ProtocolException("Graphic-guide unlock enum is invalid");
        var conditions = systems.Index("p_unlockconditiontable");
        foreach (var guide in Guides.Values)
        {
            if (guide.I("PopupGuideID") <= 0 || guide.I("DropID") < 0) throw new ProtocolException("Graphic-guide reference is invalid");
            if (guide.I("unlockCondition") == 0) continue;
            if (!conditions.TryGetValue(guide.I("unlockCondition"), out var condition) ||
                condition.Numbers("FinishEvents").Length is < 1 or > 64 || condition.Numbers("FinishEvents").Any(id => !UnlockEvents.ContainsKey(id)))
                throw new ProtocolException("Graphic-guide unlock events are missing");
        }
    }
}
