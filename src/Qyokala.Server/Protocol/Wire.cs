using System.Buffers.Binary;

namespace Qyokala.Server.Protocol;

public readonly record struct WireField(int Number, int Type, ulong Integer, byte[] Data);
public static class Wire
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public const int MaxFields = 4096;
    public static void Varint(Stream s, ulong value)
    {
        while (value >= 128) { s.WriteByte((byte)((value & 127) | 128)); value >>= 7; }
        s.WriteByte((byte)value);
    }
    public static ulong Varint(ReadOnlySpan<byte> data, ref int offset)
    {
        ulong value = 0;
        for (var shift = 0; shift < 70; shift += 7)
        {
            if (offset >= data.Length) throw new ProtocolException("Truncated protobuf varint");
            var b = data[offset++];
            if (shift == 63 && b > 1) throw new ProtocolException("Protobuf varint overflow");
            value |= (ulong)(b & 127) << shift;
            if (b < 128) return value;
        }
        throw new ProtocolException("Protobuf varint exceeds ten bytes");
    }
    public static List<WireField> Read(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes) throw new ProtocolException("Protobuf message exceeds size limit");
        List<WireField> fields = [];
        var offset = 0;
        while (offset < data.Length)
        {
            if (fields.Count >= MaxFields) throw new ProtocolException("Protobuf field limit exceeded");
            var tag = Varint(data, ref offset);
            if ((tag >> 3) is 0 or >= (1 << 29)) throw new ProtocolException("Invalid protobuf field number");
            var type = (int)(tag & 7);
            if (type == 0) fields.Add(new((int)(tag >> 3), type, Varint(data, ref offset), []));
            else
            {
                var length = type switch { 1 => 8UL, 5 => 4UL, 2 => Varint(data, ref offset), _ => throw new ProtocolException("Unsupported protobuf wire type") };
                if (length > (ulong)(data.Length - offset)) throw new ProtocolException("Truncated protobuf field");
                fields.Add(new((int)(tag >> 3), type, 0, data.Slice(offset, (int)length).ToArray()));
                offset += (int)length;
            }
        }
        return fields;
    }
    public static byte[] Frame(byte type, byte[] body)
    {
        if (body.Length > MaxBytes) throw new ProtocolException("Frame exceeds bound");
        var wire = new byte[5 + body.Length]; wire[0] = type;
        BinaryPrimitives.WriteInt32BigEndian(wire.AsSpan(1), body.Length); body.CopyTo(wire, 5);
        return wire;
    }
}
public sealed record Envelope(Dictionary<int, ulong> Header, byte[] Body)
{
    public int Command => Header.TryGetValue(2, out var n) && n <= int.MaxValue ? (int)n : 0;
    public byte[] Encode()
    {
        if (Header.Count > Wire.MaxFields) throw new ProtocolException("Header field limit exceeded");
        using var h = new MemoryStream();
        foreach (var (number, value) in Header)
        {
            if (number is <= 0 or >= (1 << 29)) throw new ProtocolException("Invalid header field number");
            Wire.Varint(h, (ulong)number << 3); Wire.Varint(h, value);
        }
        using var s = new MemoryStream(); s.WriteByte(10); Wire.Varint(s, (ulong)h.Length); h.WriteTo(s);
        if (Body.Length != 0) { s.WriteByte(18); Wire.Varint(s, (ulong)Body.Length); s.Write(Body); }
        if (s.Length > Wire.MaxBytes) throw new ProtocolException("Envelope exceeds bound");
        return s.ToArray();
    }
    public static Envelope Parse(byte[] wire)
    {
        var fields = Wire.Read(wire);
        if (fields.Any(f => f.Number is not (1 or 2) || f.Type != 2) || fields.Count(f => f.Number == 1) != 1 || fields.Count(f => f.Number == 2) > 1)
            throw new ProtocolException("Unknown or duplicate envelope layout");
        Dictionary<int, ulong> h = [];
        foreach (var f in Wire.Read(fields.Single(f => f.Number == 1).Data))
            if (f.Type != 0 || !h.TryAdd(f.Number, f.Integer)) throw new ProtocolException("Invalid application header");
        return new(h, fields.FirstOrDefault(f => f.Number == 2).Data ?? []);
    }
}
