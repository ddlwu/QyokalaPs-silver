using System.Globalization;
using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class SystemsContent
{
    public Message Tables { get; }
    public Message Enums { get; }
    public Dictionary<long, Message> Savepoints { get; }
    public Dictionary<long, Message> SavepointTemplates { get; }
    public Dictionary<long, Message> Shops { get; }
    public Dictionary<long, Message> Goods { get; }
    public Dictionary<long, Message> Constellations { get; }
    public Dictionary<long, Message> TalentTemplates { get; }
    public Dictionary<long, Message> MotiveSkins { get; }
    public SystemsContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "systems_manifest.json")));
        var document = Message.Json(Catalog.VerifiedFile(directory, "systems.json", manifest, "systems_sha256", 4 * 1024 * 1024));
        if (document.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("Systems content build differs");
        Tables = document.Child("tables"); Enums = document.Child("enums");
        SavepointTemplates = Index("p_savepointtemplatetable");
        Savepoints = Index("p_functionalnpctable_main").Where(p => p.Value.I("Type") == Enums.Child("FunctionalNPCType").I("SavePoint")).ToDictionary();
        foreach (var point in Savepoints.Values)
        {
            if (!SavepointTemplates.TryGetValue(point.I("TemplateID"), out var template) || template.I("ActivateRange") is <= 0 or > 1_000_000 || point.I("MapID") <= 0)
                throw new ProtocolException("Savepoint template is invalid");
            _ = Vector(point);
        }
        Shops = Index("p_shoptable"); Goods = Index("p_shopgoodstable");
        Constellations = Index("p_constellationtable"); TalentTemplates = Index("p_talenttemplatetable"); MotiveSkins = Index("p_motiveskintable");
    }
    public Dictionary<long, Message> Index(string name)
    {
        var rows = Tables.Rows(name);
        if (rows.Length > 100_000 || rows.Any(r => r.I("ID") <= 0)) throw new ProtocolException("Systems table bounds differ: " + name);
        return rows.ToDictionary(r => r.I("ID"));
    }
    // Matching client table vectors use UE centimeters, Z up. No transforms are guessed.
    public static double[] Vector(Message point)
    {
        var values = point.Child("Position").List("items");
        if (values.Length != 4 || values[0] is not string kind || kind != "FVector") throw new ProtocolException("Unsupported savepoint coordinate encoding");
        var coordinates = values.Skip(1).Select(v => double.Parse((string)v, CultureInfo.InvariantCulture)).ToArray();
        if (coordinates.Any(v => !double.IsFinite(v) || Math.Abs(v) > WorldPosition.Limit)) throw new ProtocolException("Savepoint coordinates exceed bounds");
        return coordinates;
    }
}
