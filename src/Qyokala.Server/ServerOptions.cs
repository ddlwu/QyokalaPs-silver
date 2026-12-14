namespace Qyokala.Server;

public sealed record ServerOptions(string Database, string Log, string Data, int[] Ports, int GatePort, int HttpPort, bool UdpAck, int? StopAfter, bool Check, string? GachaRules = null)
{
    public static int[] ParsePorts(string spec)
    {
        SortedSet<int> result = [];
        foreach (var part in spec.Split(','))
        {
            var bounds = part.Split('-'); if (bounds.Length is < 1 or > 2 || !int.TryParse(bounds[0], out var first) || !int.TryParse(bounds[^1], out var last) || first < 1 || last > 65535 || last < first || last - first >= 64) throw new ArgumentException("Use at most 64 valid gate ports");
            for (var port = first; port <= last; port++) result.Add(port); if (result.Count > 64) throw new ArgumentException("Use at most 64 gate ports");
        }
        return result.ToArray();
    }
    public static ServerOptions Parse(string[] args)
    {
        var db = Path.GetFullPath("server/state/offline.sqlite3"); var log = Path.GetFullPath("logs/" + DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-csharp.jsonl"); var data = Path.Combine(AppContext.BaseDirectory, "data");
        var ports = ParsePorts("30000-30060"); var gate = 30014; var http = 31080; var ack = true; int? after = null; var check = false;
        string? gachaRules = null; var disableGacha = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("Missing option value");
            switch (args[i])
            {
                case "--database": db = Path.GetFullPath(Value()); break;
                case "--capture": log = Path.GetFullPath(Value()); break;
                case "--data": data = Path.GetFullPath(Value()); break;
                case "--gacha-rules": gachaRules = Path.GetFullPath(Value()); break;
                case "--no-gacha": disableGacha = true; break;
                case "--ports": ports = ParsePorts(Value()); break;
                case "--gate-port": gate = int.Parse(Value()); break;
                case "--http-port": http = int.Parse(Value()); break;
                case "--stop-after": after = int.Parse(Value()); break;
                case "--no-udp-heartbeat-ack": ack = false; break;
                case "--check": check = true; break;
                default: throw new ArgumentException("Unknown option: " + args[i]);
            }
        }
        if (!ports.Contains(gate) || http is < 1 or > 65535 || ports.Contains(http) || after is < 1 or > 3600) throw new ArgumentException("Invalid advertised gate, HTTP port, or stop-after (1..3600 seconds)");
        if (disableGacha && gachaRules != null) throw new ArgumentException("Use --no-gacha or --gacha-rules, not both.");
        var defaults = Path.Combine(data, "gacha-private-defaults.json");
        if (!disableGacha && gachaRules == null && File.Exists(defaults)) gachaRules = defaults;
        return new(db, log, data, ports, gate, http, ack, after, check, gachaRules);
    }
}
