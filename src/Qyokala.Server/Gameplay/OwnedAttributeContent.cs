using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class OwnedAttributeContent
{
    public Dictionary<(long Character, long Level, long Break), Message[]> Characters { get; }
    public Dictionary<long, Message[]> Equipment { get; }
    public Dictionary<long, Message[]> Motives { get; }
    private readonly Dictionary<long, Message> bounds;
    private readonly Message enums;
    public OwnedAttributeContent(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "owned_attributes_manifest.json")));
        var document = Message.Json(Catalog.VerifiedFile(directory, "owned_attributes.json", manifest, "owned_attributes_sha256", 8 * 1024 * 1024));
        if (!string.Equals(document.Text("client_sha256"), Catalog.ClientSha256, StringComparison.OrdinalIgnoreCase)) throw new ProtocolException("Owned attribute build differs");
        enums = document.Child("enums"); bounds = document.Rows("bounds").ToDictionary(r => r.I("attrib_type"));
        Characters = document.Rows("characters").ToDictionary(r => (r.I("id"), r.I("level"), r.I("break_level")), r => r.Rows("attributes"));
        Equipment = document.Rows("equipment").ToDictionary(r => r.I("id"), r => r.Rows("attributes"));
        Motives = document.Rows("motives").ToDictionary(r => r.I("id"), r => r.Rows("attributes"));
        if (Characters.Count is < 1 or > 10_000 || Equipment.Count > 10_000 || Motives.Count > 1000) throw new ProtocolException("Owned attribute profile count exceeds bound");
        foreach (var rows in Characters.Values.Concat(Equipment.Values).Concat(Motives.Values))
            ValidateProfile(rows);
    }
    public void ValidateProfile(Message[] rows)
    {
        if (rows.Length is < 1 or > 256 || rows.Select(r => r.I("attrib_type")).Distinct().Count() != rows.Length) throw new ProtocolException("Owned attribute profile is incomplete");
        foreach (var row in rows)
            if (!row.Keys.ToHashSet().SetEquals(["attrib_type", "total_base", "total_add", "total_multi"]) || !bounds.ContainsKey(row.I("attrib_type")) || row.Values.Any(v => v is not long n || n < int.MinValue || n > int.MaxValue))
                throw new ProtocolException("Owned attribute profile has an invalid field");
    }
    public Message[]? Build(long character, long level, long breakLevel, IEnumerable<long>? equipment = null, long motive = 0, Message[]? additional = null, Message[]? motiveAttributes = null)
    {
        if (!Characters.TryGetValue((character, level, breakLevel), out var characterRows)) return null;
        var result = characterRows.ToDictionary(r => r.I("attrib_type"), r => r.Copy());
        void Add(Message[] source)
        {
            foreach (var row in source)
            {
                var id = row.I("attrib_type"); if (!result.TryGetValue(id, out var target)) result[id] = target = Of(("attrib_type", id));
                foreach (var field in new[] { "total_base", "total_add", "total_multi" }) target[field] = checked(target.I(field) + row.I(field));
            }
        }
        foreach (var id in equipment ?? []) { if (!Equipment.TryGetValue(id, out var rows)) return null; Add(rows); }
        if (motive != 0)
        {
            if (!Motives.TryGetValue(motive, out var baseRows)) return null;
            if (motiveAttributes != null) ValidateProfile(motiveAttributes);
            Add(motiveAttributes ?? baseRows);
        }
        if (additional != null) Add(additional);
        long Current(long maximum)
        {
            var row = result[maximum]; var limits = bounds[maximum];
            var value = decimal.Floor(row.I("total_base") + row.I("total_base") * (decimal)row.I("total_multi") / 10000 + row.I("total_add"));
            return checked((long)Math.Clamp(value, limits.I("minimum"), limits.I("maximum", int.MaxValue)));
        }
        foreach (var (current, maximum) in new[] { (enums.I("HP"), enums.I("MAXHP")), (enums.I("PERMANENT_LIQUID"), enums.I("PERMANENT_LIQUID_MAX")) })
            if (result.ContainsKey(maximum)) result[current] = Of(("attrib_type", current), ("total_base", Current(maximum)), ("total_add", 0), ("total_multi", 0));
        foreach (var row in result.Values) if (row.Values.Any(v => Convert.ToInt64(v) < int.MinValue || Convert.ToInt64(v) > int.MaxValue)) throw new ProtocolException("Combined owned attributes exceed the wire range");
        return result.OrderBy(p => p.Key).Select(p => p.Value).ToArray();
    }
}
