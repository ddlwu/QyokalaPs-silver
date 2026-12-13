using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Qyokala.Server.Protocol;

public sealed class ProtocolException(string message) : Exception(message);

// Numeric wire values remain integers. Bytes never pass through a JSON string.
public sealed class Message : Dictionary<string, object>
{
    public Message() : base(StringComparer.Ordinal) { }
    public Message(IEnumerable<KeyValuePair<string, object>> values) : base(values, StringComparer.Ordinal) { }
    public long I(string key, long fallback = 0) => TryGetValue(key, out var v) ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : fallback;
    public ulong U(string key) => TryGetValue(key, out var v) ? Convert.ToUInt64(v, CultureInfo.InvariantCulture) : 0;
    public bool Flag(string key) => TryGetValue(key, out var v) && Convert.ToBoolean(v, CultureInfo.InvariantCulture);
    public string Text(string key, string fallback = "") => TryGetValue(key, out var v) ? v is byte[] b ? Encoding.UTF8.GetString(b) : (string)v : fallback;
    public byte[] Bytes(string key) => TryGetValue(key, out var v) ? v is byte[] b ? b : Encoding.UTF8.GetBytes((string)v) : [];
    public Message Child(string key) => TryGetValue(key, out var v) ? (Message)v : new();
    public object[] List(string key) => TryGetValue(key, out var v) ? ((IEnumerable<object>)v).ToArray() : [];
    public Message[] Rows(string key) => List(key).Cast<Message>().ToArray();
    public long[] Numbers(string key) => List(key).Select(v => Convert.ToInt64(v, CultureInfo.InvariantCulture)).ToArray();
    public Message Copy() => new(this.Select(p => new KeyValuePair<string, object>(p.Key, Clone(p.Value))));
    private static object Clone(object v) => v switch { Message m => m.Copy(), byte[] b => b.ToArray(), IEnumerable<object> a => a.Select(Clone).ToArray(), _ => v };
    public static Message Of(params (string Key, object Value)[] fields) => new(fields.Select(f => new KeyValuePair<string, object>(f.Key, Normalize(f.Value))));
    private static object Normalize(object v) => v switch { byte[] => v, IEnumerable<Message> a => a.Cast<object>().ToArray(), IEnumerable<long> a => a.Cast<object>().ToArray(), IEnumerable<int> a => a.Cast<object>().ToArray(), _ => v };
    public static Message Json(byte[] bytes) { using var d = JsonDocument.Parse(bytes); return (Message)FromJson(d.RootElement); }
    private static object FromJson(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => new Message(e.EnumerateObject().Select(p => new KeyValuePair<string, object>(p.Name, FromJson(p.Value)))),
        JsonValueKind.Array => e.EnumerateArray().Select(FromJson).ToArray(),
        JsonValueKind.Number => e.TryGetInt64(out var n) ? (object)n : e.GetDouble(),
        JsonValueKind.String => e.GetString()!, JsonValueKind.True => true, JsonValueKind.False => false,
        JsonValueKind.Null => null!, _ => throw new ProtocolException("Unsupported JSON value")
    };
}
