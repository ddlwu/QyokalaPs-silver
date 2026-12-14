using Qyokala.Server.Protocol;

namespace Qyokala.Server.Gameplay;

public sealed class EventContent
{
    public Dictionary<long, Message> Activities { get; }
    public Dictionary<long, Message[]> SignInRewards { get; }
    public Dictionary<long, Message> Abysses { get; }
    public Dictionary<long, Message[]> AbyssLayers { get; }
    public int ResetOffsetMinutes { get; }
    public bool PermanentTaskActivities { get; }
    public EventContent(string directory, Content content)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "events_manifest.json")));
        var document = Message.Json(Catalog.VerifiedFile(directory, "events.json", manifest, "events_sha256", 1024 * 1024));
        var policy = Message.Json(File.ReadAllBytes(Path.Combine(directory, "events_policy.json")));
        if (document.Text("client_sha256") != Catalog.ClientSha256 || policy.Text("client_sha256") != Catalog.ClientSha256 || policy.Text("scope") != "private-server-local-policy")
            throw new ProtocolException("Event content/policy identity differs");
        if (!policy.ContainsKey("reset_offset_minutes") || !policy.ContainsKey("permanent_task_activities") || policy.I("reset_offset_minutes") is < -840 or > 840)
            throw new ProtocolException("Event policy requires an explicit valid reset offset");
        ResetOffsetMinutes = checked((int)policy.I("reset_offset_minutes")); PermanentTaskActivities = policy.Flag("permanent_task_activities");
        var tables = document.Child("tables");
        Dictionary<long, Message> Index(string table)
        {
            var rows = tables.Rows(table);
            if (rows.Length is < 1 or > 4096 || rows.Any(r => r.I("ID") is <= 0 or > uint.MaxValue)) throw new ProtocolException("Event table bound differs: " + table);
            return rows.ToDictionary(r => r.I("ID"));
        }
        Activities = Index("p_newactivitytable"); Abysses = Index("p_abysstable");
        SignInRewards = Index("p_signinactivityrewardtable").Values.GroupBy(r => r.I("ActivityID")).ToDictionary(g => g.Key, g => g.OrderBy(r => r.I("Day")).ToArray());
        AbyssLayers = Index("p_abysslayertable").Values.GroupBy(r => r.I("AbyssID")).ToDictionary(g => g.Key, g => g.OrderBy(r => r.I("LayerIndex")).ToArray());
        foreach (var (activity, rewards) in SignInRewards)
        {
            if (!Activities.ContainsKey(activity) || rewards.Length > 366 || !rewards.Select(r => r.I("Day")).SequenceEqual(Enumerable.Range(1, rewards.Length).Select(n => (long)n))) throw new ProtocolException("Sign-in days are not contiguous");
            foreach (var row in rewards)
            {
                if (row.List("Items").Length is < 1 or > 128) throw new ProtocolException("Sign-in reward count exceeds bound");
                foreach (var item in row.List("Items").Cast<string>().Select(EconomyContent.ParseItem))
                    if (item.Count is <= 0 or > 1_000_000 || !content.Items.ContainsKey(item.Item)) throw new ProtocolException("Sign-in reward reference is invalid");
            }
        }
        if (!Abysses.Keys.ToHashSet().SetEquals(AbyssLayers.Keys) || AbyssLayers.Any(pair => pair.Value.Length > 128 || !pair.Value.Select(r => r.I("LayerIndex")).SequenceEqual(Enumerable.Range(1, pair.Value.Length).Select(n => (long)n)) || pair.Value.Any(r => !content.Maps.ContainsKey(r.I("MapID")) || r.Numbers("RoomID").Length is < 1 or > 128)))
            throw new ProtocolException("Abyss layer references differ");
    }
}
