using System.Globalization;
using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class WorldMechanicsContent
{
    public double GameTimeRate { get; }
    public HashSet<long> WeatherTypes { get; }
    public Dictionary<long, Message> Vehicles { get; }
    public Dictionary<long, Message> VehicleSkins { get; }
    public Message[] StoryLevels { get; }
    public WorldMechanicsContent(string directory, Content content)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "world_mechanics_manifest.json")));
        var data = Message.Json(Catalog.VerifiedFile(directory, "world_mechanics.json", manifest, "world_mechanics_sha256", 1024 * 1024));
        if (data.Text("client_sha256") != Catalog.ClientSha256) throw new ProtocolException("World mechanics build differs");
        GameTimeRate = Convert.ToDouble(data["game_time_rate"], CultureInfo.InvariantCulture);
        WeatherTypes = data.Child("weather_types").Values.Select(Convert.ToInt64).ToHashSet();
        if (!double.IsFinite(GameTimeRate) || GameTimeRate is <= 0 or > 10000 || WeatherTypes.Count is < 1 or > 64 || WeatherTypes.Any(id => id is <= 0 or > uint.MaxValue)) throw new ProtocolException("Environment metadata exceeds bounds");
        var tables = data.Child("tables");
        Dictionary<long, Message> Index(string name)
        {
            var rows = tables.Rows(name);
            if (rows.Length is < 1 or > 10000 || rows.Any(r => r.I("ID") is <= 0 or > int.MaxValue)) throw new ProtocolException("Vehicle metadata exceeds bounds");
            return rows.ToDictionary(r => r.I("ID"));
        }
        Vehicles = Index("p_vehicletable"); VehicleSkins = Index("p_vehicleskintable");
        StoryLevels = data.Rows("verified_story_levels");
        if (StoryLevels.Length > 128 || StoryLevels.Select(r => r.Text("level_path")).Distinct().Count() != StoryLevels.Length) throw new ProtocolException("Verified story level count differs");
        foreach (var level in StoryLevels)
        {
            if (!level.Text("level_path").StartsWith("/Game/", StringComparison.Ordinal) || level.Numbers("story_map_ids").Length is < 1 or > 128 || level.Rows("sources").Length is < 1 or > 16) throw new ProtocolException("Verified story level shape differs");
            foreach (var source in level.Rows("sources"))
            {
                var entry = source.Text("entry"); var start = entry.IndexOf("/Content/", StringComparison.Ordinal);
                if (!source.Flag("directory_verified") || source.Text("toc_sha256").Length != 64 || !source.Text("toc_sha256").All(char.IsAsciiHexDigit) || start < 0 || !entry.EndsWith(".umap", StringComparison.Ordinal) ||
                    !string.Equals("/Game/" + entry[(start + 9)..^5], level.Text("level_path").Split('.')[0], StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Story level directory evidence differs");
            }
        }
        foreach (var skin in VehicleSkins.Values)
            if (!Vehicles.ContainsKey(skin.I("VehicleType")) || !content.Items.TryGetValue(skin.I("GoodsId"), out var item) || item.I("UseType") != content.Economy.UseEffects.I("AddVehicleSkin") || !item.Numbers("Param").SequenceEqual(new[] { skin.I("ID") }))
                throw new ProtocolException("Vehicle skin item mapping differs");
    }
}
