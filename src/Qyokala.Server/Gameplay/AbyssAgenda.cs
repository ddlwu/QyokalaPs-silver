using System.Globalization;
using Qyokala.Server.Protocol;
using static Qyokala.Server.Protocol.Message;

namespace Qyokala.Server.Gameplay;

public sealed class AbyssAgenda(Catalog catalog, Content content, Func<DateTimeOffset>? clock = null)
{
    private long Epoch(Message row, string field)
    {
        if (row.Text(field).Length == 0) return 0;
        if (!DateTime.TryParseExact(row.Text(field), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)) throw new ProtocolException("Abyss schedule date is invalid");
        var seconds = new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), TimeSpan.FromMinutes(content.Events.ResetOffsetMinutes)).ToUnixTimeSeconds();
        if (seconds is < 0 or > uint.MaxValue) throw new ProtocolException("Abyss schedule exceeds wire range"); return seconds;
    }
    public List<Envelope>? Handle(string name, Message request)
    {
        if (name != "CS_REQ_ABYSS_INFO") return null;
        var now = (clock?.Invoke() ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var active = content.Events.Abysses.Values.OrderBy(r => r.I("ID")).Select(row => Of(("abyss_id", row.I("ID")), ("start_time", Epoch(row, "StartTime")), ("end_time", Epoch(row, "EndTime"))))
            .Where(row => now >= row.I("start_time") && (row.I("end_time") == 0 || now <= row.I("end_time"))).ToArray();
        // No challenge completion is stored by this backend yet. Never report invented room times, stars or rewards.
        var state = Of(("abyss_list", content.Events.Abysses.Keys.Order().Select(id => Of(("abyss_id", id),
            ("layer_list", content.Events.AbyssLayers[id].Select(layer => Of(("layer", layer.I("LayerIndex")), ("room_list", Array.Empty<Message>()), ("star", 0), ("is_passed", false))).ToArray()),
            ("star_total", 0), ("star_awarded", 0))).ToArray()), ("cur_abyss_id", 0), ("cur_layer", 0), ("cur_room", 0));
        return [catalog.Reply("SC_RES_ABYSS_INFO", Of(("result", 0), ("abyss_data", state), ("active_abyss_list", active)))];
    }
}
