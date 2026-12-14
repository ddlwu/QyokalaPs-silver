using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Qyokala.Server.Protocol;

public static class BattleDataCodec
{
    private static ulong Mix(ulong value)
    {
        unchecked
        {
            value = (value ^ (value >> 33)) * BattleDataBuild.MixMultiplier1;
            value = (value ^ (value >> 33)) * BattleDataBuild.MixMultiplier2;
            return value ^ (value >> 33);
        }
    }
    public static byte[] Context(ulong role, uint world, uint attribute)
    {
        if (role == 0 || world == 0 || attribute == 0 || BattleDataBuild.ClientSha256 != Catalog.ClientSha256) throw new ProtocolException("Battle cipher context identity is invalid");
        unchecked
        {
            var value = Mix(role + BattleDataBuild.RoleSalt);
            value = Mix(value ^ ((ulong)world - BattleDataBuild.WorldSubtract));
            value = Mix(value ^ ((ulong)attribute + BattleDataBuild.AttributeSalt));
            var output = new byte[17]; output[0] = (byte)(Mix(value ^ BattleDataBuild.ModeSalt) % 3);
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(1), Mix(value ^ BattleDataBuild.KeySalt1));
            BinaryPrimitives.WriteUInt64LittleEndian(output.AsSpan(9), Mix(value ^ BattleDataBuild.KeySalt2));
            return output;
        }
    }
    public static void ValidateRow(Message row)
    {
        if (!row.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(BattleDataBuild.Fields.Values)) throw new ProtocolException("Battle attribute field set differs from verified build");
        foreach (var (field, name) in BattleDataBuild.Fields)
        {
            if (row[name] is not long value || (field == 40 ? value is < int.MinValue or > int.MaxValue : value is < 0 or > uint.MaxValue))
                throw new ProtocolException("Battle attribute value is outside its native integer range");
        }
        if (row.I("AttributeID") <= 0 || row.I("MAXHP") <= 0) throw new ProtocolException("Battle attribute identity or health is invalid");
    }
    public static byte[] EncodeRow(Message row)
    {
        ValidateRow(row); using var stream = new MemoryStream();
        foreach (var (field, name) in BattleDataBuild.Fields.OrderBy(p => p.Key))
        {
            var value = row.I(name); if (value == 0) continue;
            Wire.Varint(stream, (ulong)field << 3); Wire.Varint(stream, unchecked((ulong)value));
        }
        return stream.ToArray();
    }
    public static Message DecodeRow(byte[] payload)
    {
        if (payload.Length is < 1 or > BattleDataBuild.MaxPayloadBytes) throw new ProtocolException("Battle row payload exceeds bound");
        var result = new Message(BattleDataBuild.Fields.Values.Select(name => new KeyValuePair<string, object>(name, 0L)));
        foreach (var field in Wire.Read(payload))
        {
            if (!BattleDataBuild.Fields.TryGetValue(field.Number, out var name)) continue;
            if (field.Type != 0) throw new ProtocolException("Battle attribute wire type differs");
            result[name] = field.Number == 40 ? (long)unchecked((int)field.Integer) : (long)unchecked((uint)field.Integer);
        }
        ValidateRow(result); return result;
    }
    public static byte[] Encrypt(ulong role, uint world, uint attribute, byte[] payload)
    {
        if (payload.Length is < 1 or > BattleDataBuild.MaxPayloadBytes) throw new ProtocolException("Battle plaintext exceeds bound");
        var context = Context(role, world, attribute);
        try
        {
            var length = payload.Length + 4;
            if (context[0] == 0) length = (length + 15) & ~15;
            else if (context[0] == 1) length = Math.Max(8, (length + 3) & ~3);
            var plain = new byte[length]; BinaryPrimitives.WriteInt32LittleEndian(plain, payload.Length); payload.CopyTo(plain, 4);
            return Transform(plain, context, false);
        }
        finally { CryptographicOperations.ZeroMemory(context); }
    }
    public static byte[] Decrypt(ulong role, uint world, uint attribute, byte[] ciphertext)
    {
        if (ciphertext.Length is < 4 or > BattleDataBuild.MaxPayloadBytes + 16) throw new ProtocolException("Battle ciphertext exceeds bound");
        var context = Context(role, world, attribute);
        try
        {
            var plain = Transform(ciphertext, context, true); var length = BinaryPrimitives.ReadUInt32LittleEndian(plain);
            if (length == 0 || length > BattleDataBuild.MaxPayloadBytes || length > plain.Length - 4) throw new ProtocolException("Battle plaintext length prefix is invalid");
            return plain.AsSpan(4, (int)length).ToArray();
        }
        finally { CryptographicOperations.ZeroMemory(context); }
    }
    private static byte[] Transform(byte[] data, byte[] context, bool decrypt)
    {
        var key = context.AsSpan(1, 16);
        switch (context[0])
        {
            case 0:
                if (data.Length == 0 || data.Length % 16 != 0) throw new ProtocolException("Battle AES block extent is invalid");
                using (var aes = Aes.Create())
                {
                    aes.Key = key.ToArray();
                    return decrypt ? aes.DecryptEcb(data, PaddingMode.None) : aes.EncryptEcb(data, PaddingMode.None);
                }
            case 1: return Xxtea(data, key, decrypt);
            case 2: return Rc4(data, key);
            default: throw new ProtocolException("Unknown battle cipher mode");
        }
    }
    private static byte[] Rc4(byte[] input, ReadOnlySpan<byte> key)
    {
        Span<byte> state = stackalloc byte[256]; for (var n = 0; n < state.Length; n++) state[n] = (byte)n;
        var j = 0;
        for (var n = 0; n < state.Length; n++) { j = (j + state[n] + key[n & 15]) & 255; (state[n], state[j]) = (state[j], state[n]); }
        var output = new byte[input.Length]; var i = 0; j = 0;
        for (var n = 0; n < input.Length; n++)
        {
            i = (i + 1) & 255; j = (j + state[i]) & 255; (state[i], state[j]) = (state[j], state[i]);
            output[n] = (byte)(input[n] ^ state[(state[i] + state[j]) & 255]);
        }
        CryptographicOperations.ZeroMemory(state); return output;
    }
    private static byte[] Xxtea(byte[] input, ReadOnlySpan<byte> keyBytes, bool decrypt)
    {
        if (input.Length < 8 || input.Length % 4 != 0) throw new ProtocolException("Battle XXTEA block extent is invalid");
        var values = new uint[input.Length / 4]; Span<uint> key = stackalloc uint[4];
        for (var i = 0; i < values.Length; i++) values[i] = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(i * 4));
        for (var i = 0; i < key.Length; i++) key[i] = BinaryPrimitives.ReadUInt32LittleEndian(keyBytes[(i * 4)..]);
        unchecked
        {
            const uint delta = 0x9e3779b9; var rounds = 6 + 52 / values.Length;
            if (decrypt)
            {
                var sum = (uint)rounds * delta; var y = values[0];
                while (sum != 0)
                {
                    var e = (sum >> 2) & 3;
                    for (var p = values.Length - 1; p > 0; p--)
                    {
                        var z = values[p - 1]; var mx = (((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^ ((sum ^ y) + (key[(p & 3) ^ (int)e] ^ z));
                        y = values[p] -= mx;
                    }
                    var last = values[^1]; y = values[0] -= (((last >> 5) ^ (y << 2)) + ((y >> 3) ^ (last << 4))) ^ ((sum ^ y) + (key[(int)e] ^ last)); sum -= delta;
                }
            }
            else
            {
                uint sum = 0; var z = values[^1];
                while (rounds-- > 0)
                {
                    sum += delta; var e = (sum >> 2) & 3;
                    for (var p = 0; p < values.Length - 1; p++)
                    {
                        var y = values[p + 1]; var mx = (((z >> 5) ^ (y << 2)) + ((y >> 3) ^ (z << 4))) ^ ((sum ^ y) + (key[(p & 3) ^ (int)e] ^ z));
                        z = values[p] += mx;
                    }
                    var first = values[0]; var index = values.Length - 1;
                    z = values[index] += (((z >> 5) ^ (first << 2)) + ((first >> 3) ^ (z << 4))) ^ ((sum ^ first) + (key[(index & 3) ^ (int)e] ^ z));
                }
            }
        }
        var output = new byte[input.Length]; for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4), values[i]);
        key.Clear(); return output;
    }
}
