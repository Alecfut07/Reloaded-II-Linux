using System.Buffers.Binary;
using System.Text;

namespace Reloaded.Linux.Core.Steam;

/// <summary>
/// Steam's binary KeyValues format, as used by <c>userdata/&lt;id&gt;/config/shortcuts.vdf</c>.
/// </summary>
/// <remarks>
/// A map is a run of entries ended by <c>0x08</c>. Each entry is a type byte, a NUL-terminated key
/// and a value: <c>0x00</c> nested map, <c>0x01</c> NUL-terminated string, <c>0x02</c> little-endian
/// 32-bit int, <c>0x03</c> 32-bit float, <c>0x07</c> 64-bit int. The file is one map.
///
/// Keys and strings are kept as raw bytes and entries keep their order, so a file we don't change
/// round-trips byte for byte. An unknown type byte is an error: we never rewrite a file we couldn't
/// fully read. Same design as sh-pc-installer's <c>core/shdeck/src/vdf_bin.rs</c>.
/// </remarks>
public static class VdfBinary
{
    private const byte MapType = 0x00;
    private const byte StrType = 0x01;
    private const byte IntType = 0x02;
    private const byte FloatType = 0x03;
    private const byte U64Type = 0x07;
    private const byte EndType = 0x08;

    /// <summary>Parses a whole file.</summary>
    /// <exception cref="FormatException">The data is truncated, has trailing bytes or an unknown type.</exception>
    public static VdfMap Parse(ReadOnlySpan<byte> bytes)
    {
        var pos = 0;
        var map = ReadMap(bytes, ref pos);
        if (pos != bytes.Length)
            throw new FormatException($"{bytes.Length - pos} unexpected bytes after the end");
        return map;
    }

    /// <summary>Serializes a whole file.</summary>
    public static byte[] Serialize(VdfMap map)
    {
        var output = new MemoryStream();
        WriteMap(output, map);
        return output.ToArray();
    }

    private static VdfMap ReadMap(ReadOnlySpan<byte> bytes, ref int pos)
    {
        var map = new VdfMap();
        while (true)
        {
            var type = ReadByte(bytes, ref pos);
            if (type == EndType)
                return map;

            var key = ReadCString(bytes, ref pos);
            VdfValue value = type switch
            {
                MapType => new VdfValue.Map(ReadMap(bytes, ref pos)),
                StrType => new VdfValue.Str(ReadCString(bytes, ref pos)),
                IntType => new VdfValue.Int(BinaryPrimitives.ReadUInt32LittleEndian(Take(bytes, ref pos, 4))),
                FloatType => new VdfValue.Float(BinaryPrimitives.ReadUInt32LittleEndian(Take(bytes, ref pos, 4))),
                U64Type => new VdfValue.U64(BinaryPrimitives.ReadUInt64LittleEndian(Take(bytes, ref pos, 8))),
                _ => throw new FormatException($"unknown type byte 0x{type:X2} at offset {pos - key.Length - 2}")
            };
            map.Add(key, value);
        }
    }

    private static void WriteMap(Stream output, VdfMap map)
    {
        Span<byte> buffer = stackalloc byte[8];
        foreach (var (key, value) in map)
        {
            output.WriteByte(value switch
            {
                VdfValue.Map => MapType,
                VdfValue.Str => StrType,
                VdfValue.Int => IntType,
                VdfValue.Float => FloatType,
                VdfValue.U64 => U64Type,
                _ => throw new InvalidOperationException()
            });
            output.Write(key);
            output.WriteByte(0);

            switch (value)
            {
                case VdfValue.Map m:
                    WriteMap(output, m.Value);
                    break;
                case VdfValue.Str s:
                    output.Write(s.Value);
                    output.WriteByte(0);
                    break;
                case VdfValue.Int i:
                    BinaryPrimitives.WriteUInt32LittleEndian(buffer, i.Value);
                    output.Write(buffer[..4]);
                    break;
                case VdfValue.Float f:
                    BinaryPrimitives.WriteUInt32LittleEndian(buffer, f.Bits);
                    output.Write(buffer[..4]);
                    break;
                case VdfValue.U64 u:
                    BinaryPrimitives.WriteUInt64LittleEndian(buffer, u.Value);
                    output.Write(buffer[..8]);
                    break;
            }
        }
        output.WriteByte(EndType);
    }

    private static byte ReadByte(ReadOnlySpan<byte> bytes, ref int pos)
    {
        if (pos >= bytes.Length)
            throw new FormatException("unexpected end of data");
        return bytes[pos++];
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> bytes, ref int pos, int count)
    {
        if (bytes.Length - pos < count)
            throw new FormatException("unexpected end of data");
        var slice = bytes.Slice(pos, count);
        pos += count;
        return slice;
    }

    private static byte[] ReadCString(ReadOnlySpan<byte> bytes, ref int pos)
    {
        var end = bytes[pos..].IndexOf((byte)0);
        if (end < 0)
            throw new FormatException("unterminated string");
        var value = bytes.Slice(pos, end).ToArray();
        pos += end + 1;
        return value;
    }
}

/// <summary>An ordered list of binary VDF entries. Keys are raw bytes; lookups are ASCII case-insensitive.</summary>
public sealed class VdfMap : List<(byte[] Key, VdfValue Value)>
{
    /// <summary>Adds an entry with a UTF-8 key.</summary>
    public void Add(string key, VdfValue value) => Add((Encoding.UTF8.GetBytes(key), value));

    /// <summary>Adds an entry with a raw key.</summary>
    public void Add(byte[] key, VdfValue value) => Add((key, value));

    /// <summary>The first value whose key matches <paramref name="key"/>, ignoring ASCII case.</summary>
    public VdfValue? Get(string key)
    {
        foreach (var (k, v) in this)
            if (KeyEquals(k, key))
                return v;
        return null;
    }

    /// <summary>The string value of <paramref name="key"/>, decoded as UTF-8, if it is a string.</summary>
    public string? GetString(string key) => Get(key) is VdfValue.Str s ? s.Text : null;

    /// <summary>The int value of <paramref name="key"/>, if it is an int.</summary>
    public uint? GetInt(string key) => Get(key) is VdfValue.Int i ? i.Value : null;

    /// <summary>Sets <paramref name="key"/>, replacing the first match in place or appending.</summary>
    public void Set(string key, VdfValue value)
    {
        for (var x = 0; x < Count; x++)
        {
            if (!KeyEquals(this[x].Key, key))
                continue;
            this[x] = (this[x].Key, value);
            return;
        }
        Add(key, value);
    }

    internal static bool KeyEquals(byte[] raw, string key) =>
        Encoding.UTF8.GetString(raw).Equals(key, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A binary VDF value.</summary>
public abstract record VdfValue
{
    /// <summary>A nested map.</summary>
    public sealed record Map(VdfMap Value) : VdfValue;

    /// <summary>A NUL-terminated string, kept as raw bytes.</summary>
    public sealed record Str(byte[] Value) : VdfValue
    {
        /// <summary>Creates a string value from text, encoded as UTF-8.</summary>
        public Str(string text) : this(Encoding.UTF8.GetBytes(text)) { }

        /// <summary>The value decoded as UTF-8.</summary>
        public string Text => Encoding.UTF8.GetString(Value);
    }

    /// <summary>A little-endian 32-bit int.</summary>
    public sealed record Int(uint Value) : VdfValue;

    /// <summary>The raw bits of a 32-bit float.</summary>
    public sealed record Float(uint Bits) : VdfValue;

    /// <summary>A little-endian 64-bit int.</summary>
    public sealed record U64(ulong Value) : VdfValue;
}
