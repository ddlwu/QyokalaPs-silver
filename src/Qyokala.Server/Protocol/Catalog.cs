using Google.Protobuf.Reflection;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using F = Google.Protobuf.Reflection.FieldDescriptorProto;

namespace Qyokala.Server.Protocol;

public sealed class Catalog
{
    public const string ClientSha256 = "a100d60c3fd46452060778bcb6931c290382a3a83080717ee4e717eebcda0b45";
    public Dictionary<int, (string Name, string? Type)> Commands { get; } = [];
    public Dictionary<string, int> Ids { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DescriptorProto> Messages { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, Dictionary<string, int>> Enums { get; } = new(StringComparer.Ordinal);
    public ResponseContracts Responses { get; }
    public Catalog(string directory)
    {
        var manifest = Message.Json(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
        var descriptors = VerifiedFile(directory, "client_protocol.pb", manifest, "descriptor_sha256", 16 * 1024 * 1024);
        var commandBytes = VerifiedFile(directory, "commands.json", manifest, "commands_sha256", Wire.MaxBytes);
        var set = FileDescriptorSet.Parser.ParseFrom(descriptors);
        if (set.File.Count != 1) throw new ProtocolException("Unexpected descriptor container");
        var file = set.File[0];
        foreach (var e in file.EnumType) AddEnum(file.Package, e);
        foreach (var m in file.MessageType) AddMessage(file.Package, m);
        foreach (var (id, value) in Message.Json(commandBytes))
        {
            var row = (Message)value; var n = int.Parse(id);
            Commands.Add(n, (row.Text("name"), row["message_type"] as string)); Ids.Add(row.Text("name"), n);
        }
        Responses = new(this);
    }
    public static byte[] VerifiedFile(string dir, string name, Message manifest, string hash, int bound)
    {
        var path = Path.Combine(dir, name);
        if (new FileInfo(path).Length > bound) throw new ProtocolException("Content exceeds bound: " + name);
        var b = File.ReadAllBytes(path);
        if (!string.Equals(manifest.Text("client_sha256"), ClientSha256, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(b)), manifest.Text(hash), StringComparison.OrdinalIgnoreCase))
            throw new ProtocolException("Build or content identity failed: " + name);
        return b;
    }
    private void AddEnum(string prefix, EnumDescriptorProto e) => Enums.Add(prefix + "." + e.Name, e.Value.ToDictionary(v => v.Name, v => v.Number));
    private void AddMessage(string prefix, DescriptorProto m)
    {
        var name = prefix + "." + m.Name; Messages.Add(name, m);
        foreach (var e in m.EnumType) AddEnum(name, e);
        foreach (var n in m.NestedType) AddMessage(name, n);
    }
    public int Enum(string type, string name) => Enums[type.StartsWith("msg.", StringComparison.Ordinal) ? type : "msg." + type][name];
    public int Code(string name) => Enum("EnmTextCode", name);
    public bool Has(string type, string name) => Messages[type.TrimStart('.')].Field.Any(f => f.Name == name);
    public Message Decode(Envelope envelope) => Decode(Type(envelope.Command), envelope.Body);
    public string Type(int command) => Commands.TryGetValue(command, out var c) && c.Type != null ? c.Type : throw new ProtocolException("Command schema unavailable");
    public Message Decode(string type, byte[] bytes, int depth = 0)
    {
        if (depth > 24) throw new ProtocolException("Message nesting exceeds bound");
        var descriptor = Messages[type.TrimStart('.')]; var result = new Message();
        foreach (var w in Wire.Read(bytes))
        {
            var f = descriptor.Field.FirstOrDefault(f => f.Number == w.Number);
            if (f == null) continue;
            var repeated = f.Label == F.Types.Label.Repeated;
            if (repeated && w.Type == 2 && f.Type is not (F.Types.Type.Message or F.Types.Type.String or F.Types.Type.Bytes))
            {
                var offset = 0;
                while (offset < w.Data.Length)
                {
                    if (result.List(f.Name).Length >= Wire.MaxFields) throw new ProtocolException("Packed field limit exceeded");
                    var wt = WireType(f.Type); WireField packed;
                    if (wt == 0) packed = new(f.Number, 0, Wire.Varint(w.Data, ref offset), []);
                    else { var length = wt == 1 ? 8 : 4; if (w.Data.Length - offset < length) throw new ProtocolException("Truncated packed field"); packed = new(f.Number, wt, 0, w.Data.AsSpan(offset, length).ToArray()); offset += length; }
                    Append(result, f.Name, DecodeScalar(f, packed, depth));
                }
                continue;
            }
            if (w.Type != WireType(f.Type)) throw new ProtocolException("Field wire type differs from build schema");
            var value = DecodeScalar(f, w, depth);
            if (repeated) Append(result, f.Name, value);
            else
            {
                if (f.HasOneofIndex) foreach (var other in descriptor.Field.Where(x => x.HasOneofIndex && x.OneofIndex == f.OneofIndex)) result.Remove(other.Name);
                if (value is Message child && result.TryGetValue(f.Name, out var previous) && previous is Message old)
                    foreach (var pair in child) old[pair.Key] = pair.Value;
                else result[f.Name] = value;
            }
        }
        return result;
    }
    private static void Append(Message m, string key, object v) => m[key] = m.List(key).Append(v).ToArray();
    private object DecodeScalar(F f, WireField w, int depth) => f.Type switch
    {
        F.Types.Type.Message => Decode(f.TypeName, w.Data, depth + 1), F.Types.Type.Bytes => w.Data,
        F.Types.Type.String => new UTF8Encoding(false, true).GetString(w.Data), F.Types.Type.Bool => w.Integer != 0,
        F.Types.Type.Int32 or F.Types.Type.Enum => (long)unchecked((int)w.Integer), F.Types.Type.Uint32 => (long)unchecked((uint)w.Integer),
        F.Types.Type.Int64 => unchecked((long)w.Integer), F.Types.Type.Uint64 => w.Integer,
        F.Types.Type.Sint32 => (long)unchecked((int)((w.Integer >> 1) ^ (ulong)-(long)(w.Integer & 1))),
        F.Types.Type.Sint64 => unchecked((long)((w.Integer >> 1) ^ (ulong)-(long)(w.Integer & 1))),
        F.Types.Type.Fixed32 => (long)BinaryPrimitives.ReadUInt32LittleEndian(w.Data), F.Types.Type.Sfixed32 => (long)BinaryPrimitives.ReadInt32LittleEndian(w.Data),
        F.Types.Type.Fixed64 => BinaryPrimitives.ReadUInt64LittleEndian(w.Data), F.Types.Type.Sfixed64 => BinaryPrimitives.ReadInt64LittleEndian(w.Data),
        F.Types.Type.Float => (double)BinaryPrimitives.ReadSingleLittleEndian(w.Data), F.Types.Type.Double => BinaryPrimitives.ReadDoubleLittleEndian(w.Data),
        _ => throw new ProtocolException("Unsupported descriptor field type")
    };
    private static int WireType(F.Types.Type type) => type switch
    {
        F.Types.Type.Message or F.Types.Type.String or F.Types.Type.Bytes => 2,
        F.Types.Type.Double or F.Types.Type.Fixed64 or F.Types.Type.Sfixed64 => 1,
        F.Types.Type.Float or F.Types.Type.Fixed32 or F.Types.Type.Sfixed32 => 5, _ => 0
    };
    public byte[] Encode(string type, Message m, bool explicitRootZeros = false, int depth = 0)
    {
        if (depth > 24) throw new ProtocolException("Message nesting exceeds bound");
        var descriptor = Messages[type.TrimStart('.')];
        foreach (var key in m.Keys) if (!descriptor.Field.Any(f => f.Name == key)) throw new ProtocolException("Unknown field " + type + "." + key);
        using var s = new MemoryStream();
        foreach (var f in descriptor.Field.OrderBy(f => f.Number))
        {
            var present = m.TryGetValue(f.Name, out var value);
            if (!present)
            {
                if (f.Name is "result" or "ret" && WireType(f.Type) == 0) { Wire.Varint(s, (ulong)f.Number << 3); s.WriteByte(0); }
                continue;
            }
            var repeated = f.Label == F.Types.Label.Repeated;
            var values = repeated ? m.List(f.Name) : new[] { value! };
            if (values.Length > Wire.MaxFields) throw new ProtocolException("Response field count exceeds bound");
            var packed = repeated && WireType(f.Type) != 2 && (f.Options == null || !f.Options.HasPacked || f.Options.Packed);
            using var p = new MemoryStream();
            foreach (var v in values)
            {
                if (!repeated && !explicitRootZeros && f.Name is not ("result" or "ret") && !f.HasOneofIndex && IsDefault(v, f.Type)) continue;
                var dest = packed ? p : s;
                if (!packed) Wire.Varint(dest, (ulong)(f.Number << 3 | WireType(f.Type)));
                EncodeScalar(dest, f, v, depth);
            }
            if (packed && p.Length > 0) { Wire.Varint(s, (ulong)(f.Number << 3 | 2)); Wire.Varint(s, (ulong)p.Length); p.WriteTo(s); }
        }
        if (s.Length > Wire.MaxBytes) throw new ProtocolException("Response exceeds bound");
        return s.ToArray();
    }
    private static bool IsDefault(object v, F.Types.Type type) => type switch
    {
        F.Types.Type.Message => false, F.Types.Type.Bytes => v is byte[] b ? b.Length == 0 : ((string)v).Length == 0,
        F.Types.Type.String => ((string)v).Length == 0, F.Types.Type.Bool => !Convert.ToBoolean(v), _ => Convert.ToDouble(v) == 0
    };
    private void EncodeScalar(Stream s, F f, object value, int depth)
    {
        var wt = WireType(f.Type);
        if (wt == 2)
        {
            var b = f.Type == F.Types.Type.Message ? Encode(f.TypeName, (Message)value, false, depth + 1) : value is byte[] bytes ? bytes : Encoding.UTF8.GetBytes((string)value);
            Wire.Varint(s, (ulong)b.Length); s.Write(b); return;
        }
        if (wt == 0)
        {
            ulong n;
            switch (f.Type)
            {
                case F.Types.Type.Bool: n = Convert.ToBoolean(value) ? 1UL : 0; break;
                case F.Types.Type.Uint32: n = Convert.ToUInt32(value); break;
                case F.Types.Type.Uint64: n = Convert.ToUInt64(value); break;
                case F.Types.Type.Int32: case F.Types.Type.Enum: n = unchecked((ulong)Convert.ToInt32(value)); break;
                case F.Types.Type.Sint32: { var i = Convert.ToInt32(value); n = unchecked((uint)((i << 1) ^ (i >> 31))); break; }
                case F.Types.Type.Sint64: { var i = Convert.ToInt64(value); n = unchecked((ulong)((i << 1) ^ (i >> 63))); break; }
                default: n = unchecked((ulong)Convert.ToInt64(value)); break;
            }
            Wire.Varint(s, n); return;
        }
        Span<byte> fixedBytes = stackalloc byte[8];
        switch (f.Type)
        {
            case F.Types.Type.Float: BinaryPrimitives.WriteSingleLittleEndian(fixedBytes, Convert.ToSingle(value)); break;
            case F.Types.Type.Double: BinaryPrimitives.WriteDoubleLittleEndian(fixedBytes, Convert.ToDouble(value)); break;
            case F.Types.Type.Fixed32: BinaryPrimitives.WriteUInt32LittleEndian(fixedBytes, Convert.ToUInt32(value)); break;
            case F.Types.Type.Sfixed32: BinaryPrimitives.WriteInt32LittleEndian(fixedBytes, Convert.ToInt32(value)); break;
            case F.Types.Type.Fixed64: BinaryPrimitives.WriteUInt64LittleEndian(fixedBytes, Convert.ToUInt64(value)); break;
            case F.Types.Type.Sfixed64: BinaryPrimitives.WriteInt64LittleEndian(fixedBytes, Convert.ToInt64(value)); break;
        }
        s.Write(fixedBytes[..(wt == 1 ? 8 : 4)]);
    }
    public Envelope Reply(string name, Message fields) => new(new() { [1] = 1, [2] = (ulong)Ids[name] }, Encode(Type(Ids[name]), fields, true));
    public Message Summary(Envelope e)
    {
        if (!Commands.TryGetValue(e.Command, out var c)) return Message.Of(("command", e.Command), ("schema_available", false));
        var s = Message.Of(("command", e.Command), ("command_name", c.Name), ("schema_available", c.Type != null));
        if (c.Type == null) return s;
        s["message_type"] = c.Type; var m = Decode(e); s["present_fields"] = m.Keys.ToArray();
        if (c.Name.StartsWith("SC_", StringComparison.Ordinal))
        {
            foreach (var k in new[] { "result", "ret" }) if (Has(c.Type, k)) s[k + "_code"] = m.I(k);
            s["repeated_counts"] = new Message(Messages[c.Type].Field.Where(f => f.Label == F.Types.Label.Repeated && m.ContainsKey(f.Name)).Select(f => new KeyValuePair<string, object>(f.Name, m.List(f.Name).Length)));
        }
        return s;
    }
}
