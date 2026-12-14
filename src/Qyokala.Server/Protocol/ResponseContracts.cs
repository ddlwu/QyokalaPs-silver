using Google.Protobuf.Reflection;
using static Qyokala.Server.Protocol.Message;
using F = Google.Protobuf.Reflection.FieldDescriptorProto;

namespace Qyokala.Server.Protocol;

public sealed record ResponseContract(string Request, string Response, string[] StatusFields, string Evidence);

public sealed class ResponseContracts
{
    private readonly Catalog catalog;
    public Dictionary<string, ResponseContract> Pairs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string[]> Unresolved { get; } = new(StringComparer.Ordinal);
    public ResponseContracts(Catalog catalog)
    {
        this.catalog = catalog;
        var responses = catalog.Commands.Values.Where(c => c.Name.StartsWith("SC_", StringComparison.Ordinal) && c.Type != null &&
            StatusFields(catalog.Messages[c.Type]).Length != 0 && !c.Name.Contains("_NTF", StringComparison.Ordinal) && !c.Name.Contains("_NOTIFY", StringComparison.Ordinal)).ToArray();
        var byName = responses.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var groups = responses.GroupBy(c => Key(c.Name)).ToDictionary(g => g.Key, g => g.Select(c => c.Name).ToArray(), StringComparer.Ordinal);
        foreach (var request in catalog.Commands.Values.Where(c => c.Name.StartsWith("CS_", StringComparison.Ordinal) && c.Type != null))
        {
            string? response = null; var evidence = "unique native command-name contract with a scalar status field; gameplay is not implemented by this mapping";
            var direct = "SC_" + request.Name[3..];
            if (byName.ContainsKey(direct)) { response = direct; evidence = "matching native CS_/SC_ command names with a scalar status field"; }
            else if (groups.TryGetValue(Key(request.Name), out var candidates) && candidates.Length == 1) response = candidates[0];
            if (request.Name == "CS_REQ_ABYSS_INFO")
            {
                response = "SC_RES_ABYSS_INFO";
                if (!byName.ContainsKey(response)) throw new ProtocolException("Recovered Abyss response contract differs from the build");
                evidence = "matching cs_abyss.proto and native s_CSM_AS_AbyssMain request/response handlers";
            }
            if (response == null) { Unresolved[request.Name] = groups.GetValueOrDefault(Key(request.Name)) ?? []; continue; }
            Pairs.Add(request.Name, new(request.Name, response, StatusFields(catalog.Messages[catalog.Type(catalog.Ids[response])]), evidence));
        }
    }
    private static string[] StatusFields(DescriptorProto descriptor) => descriptor.Field.Where(f => f.Name is "result" or "ret" &&
        f.Label != F.Types.Label.Repeated && f.Type is F.Types.Type.Int32 or F.Types.Type.Uint32 && !f.HasOneofIndex).Select(f => f.Name).ToArray();
    private static string Key(string name)
    {
        var parts = name[3..].ToUpperInvariant().Split('_').ToList();
        static bool Marker(string part) => part is "REQ" or "REQUEST" or "RES" or "RSP" or "RESP" or "RESPONSE" or "ACK";
        if (parts.Count > 1 && Marker(parts[0])) parts.RemoveAt(0);
        if (parts.Count > 1 && Marker(parts[^1])) parts.RemoveAt(parts.Count - 1);
        return string.Join('_', parts);
    }
    public Envelope? Reject(string name, Message request, int code)
    {
        if (code == 0) throw new ArgumentException("An unavailable response cannot report success.");
        if (!Pairs.TryGetValue(name, out var pair)) return null;
        var fields = new Message(); foreach (var status in pair.StatusFields) fields[status] = code;
        var requestType = catalog.Messages[catalog.Type(catalog.Ids[name])];
        var responseType = catalog.Messages[catalog.Type(catalog.Ids[pair.Response])];
        foreach (var field in responseType.Field)
        {
            if (!(field.Name.EndsWith("_id", StringComparison.Ordinal) || field.Name.EndsWith("_uid", StringComparison.Ordinal) || field.Name == "uid")) continue;
            var source = requestType.Field.SingleOrDefault(f => f.Name == field.Name);
            if (source == null || source.Label == F.Types.Label.Repeated || field.Label == F.Types.Label.Repeated || field.HasOneofIndex ||
                source.Type != field.Type || source.TypeName != field.TypeName || field.Type is not (F.Types.Type.Uint32 or F.Types.Type.Uint64 or F.Types.Type.Int32 or F.Types.Type.Int64)) continue;
            if (request.TryGetValue(field.Name, out var value)) fields[field.Name] = value;
        }
        return catalog.Reply(pair.Response, fields);
    }
    public Message Audit() => Of(("client_sha256", Catalog.ClientSha256),
        ("scope", "Response routing only. A resolved pair is not a gameplay implementation or in-game validation."),
        ("counts", Of(("schema_client_commands", catalog.Commands.Values.Count(c => c.Name.StartsWith("CS_", StringComparison.Ordinal) && c.Type != null)),
            ("resolved_status_responses", Pairs.Count), ("unresolved_status_responses", Unresolved.Count))),
        ("pairs", Pairs.Values.OrderBy(p => p.Request, StringComparer.Ordinal).Select(p => Of(("request", p.Request), ("response", p.Response), ("status_fields", p.StatusFields), ("evidence", p.Evidence))).ToArray()),
        ("unresolved", Unresolved.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => Of(("request", p.Key), ("candidates", p.Value), ("reason", p.Value.Length == 0 ? "no unambiguous scalar-status reply; may be a notification or need an explicit native contract" : "ambiguous native names; no reply is guessed"))).ToArray()));
}
