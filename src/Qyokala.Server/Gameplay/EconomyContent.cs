using System.Globalization;
using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class EconomyContent
{
    public Message Tables { get; }
    public Dictionary<long, Message> Money { get; }
    public Dictionary<long, Message> SystemDrops { get; }
    public Dictionary<long, Message> MonoDrops { get; }
    public Dictionary<long, Message> MainEquipment { get; }
    public Dictionary<long, Message> SubEquipment { get; }
    public Dictionary<long, Message> Motives { get; }
    public Dictionary<long, Message> Gems { get; }
    public Dictionary<long, Message> TeamLevels { get; }
    public Dictionary<long, Message> WorldLevels { get; }
    public Dictionary<long, Message> Recipes { get; }
    public Message UseEffects { get; }
    public Dictionary<long, long> CurrencyItems { get; }
    public long MaximumGems { get; }
    public long MainEquipmentSlot { get; }

    public EconomyContent(string directory, Dictionary<long, Message> items)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "economy_manifest.json")));
        var document = Message.Json(Catalog.VerifiedFile(directory, "economy.json", manifest, "economy_sha256", 4 * 1024 * 1024));
        if (!string.Equals(document.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Economy build identity differs");
        Tables = document.Child("tables"); UseEffects = document.Child("enums").Child("UseEffectType");
        Money = Index("p_moneytable"); SystemDrops = Index("p_droptable_system"); MonoDrops = Index("p_droptable_mono");
        MainEquipment = Index("p_mainequipmenttable"); SubEquipment = Index("p_subequipmenttable"); Motives = Index("p_motivetable"); Gems = Index("p_gemtable");
        TeamLevels = Index("p_teamleveltable"); WorldLevels = Index("p_worldleveltable"); Recipes = Index("p_itemcomposerecipetable");
        CurrencyItems = items.Values.Where(r => r.I("UseType") == UseEffects.I("AddCoin")).ToDictionary(r => r.I("ID"), r => r.Numbers("Param").Single());
        if (Money.Values.Any(r => r.I("MoneyType") != r.I("ID") || !CurrencyItems.TryGetValue(r.I("ItemID"), out var type) || type != r.I("MoneyType")) || CurrencyItems.Values.Any(type => !Money.ContainsKey(type)))
            throw new ProtocolException("Currency mapping differs from item definitions");
        foreach (var group in CurrencyItems.GroupBy(p => p.Value))
            if (group.Select(p => items[p.Key].I("HoldLimit")).Distinct().Count() != 1) throw new ProtocolException("Currency alias limits differ");
        MaximumGems = long.Parse(Tables.Rows("p_gemglobalconfig").Single(r => r.Text("Key") == "MaxGemPerCharacter").Text("Value"), CultureInfo.InvariantCulture);
        MainEquipmentSlot = long.Parse(Tables.Rows("p_equipmentconstconfig").Single(r => r.Text("Key") == "MainEquipmentSlot").Text("Value"), CultureInfo.InvariantCulture);
        if (MaximumGems is < 1 or > 16 || MainEquipment.Keys.Intersect(SubEquipment.Keys).Any() || TeamLevels.Count is < 1 or > 1000 || WorldLevels.Count is < 1 or > 100)
            throw new ProtocolException("Economy content bounds are invalid");
        foreach (var row in SystemDrops.Values.Concat(MonoDrops.Values))
            foreach (var value in row.List("FixedDrop")) _ = ParseItem((string)value);
    }
    private Dictionary<long, Message> Index(string name)
    {
        var rows = Tables.Rows(name);
        if (rows.Length > 100_000 || rows.Any(r => r.I("ID") <= 0)) throw new ProtocolException("Economy table bounds are invalid");
        return rows.ToDictionary(r => r.I("ID"));
    }
    public static (long Item, long Count) ParseItem(string value)
    {
        var parts = value.Split('=');
        if (parts.Length != 2 || parts.Any(p => p.Length is < 1 or > 10 || !p.All(char.IsAsciiDigit)) ||
            !long.TryParse(parts[0], out var id) || !long.TryParse(parts[1], out var count) || id is <= 0 or > uint.MaxValue || count is <= 0 or > uint.MaxValue)
            throw new ProtocolException("Fixed reward item is invalid");
        return (id, count);
    }
    public long Slot(long id) => MainEquipment.ContainsKey(id) ? MainEquipmentSlot : SubEquipment.TryGetValue(id, out var row) ? row.I("Slot") : throw new ArgumentException("Unknown equipment template.");
    public (long Item, long Count)[] FixedDrop(long id)
    {
        if (!SystemDrops.TryGetValue(id, out var row) && !MonoDrops.TryGetValue(id, out row)) throw new ArgumentException($"Reward {id} is missing from the installed build.");
        if (row.Numbers("SubDrops").Length != 0 || row.List("FixedDrop").Length == 0) throw new ArgumentException($"Reward {id} requires unavailable server-side random drop rules.");
        if (row.List("FixedDrop").Length > 256) throw new ArgumentException("Reward item count exceeds bound.");
        return row.List("FixedDrop").Cast<string>().Select(ParseItem).ToArray();
    }
}
