using System.Buffers.Binary;
using System.Text;

namespace SqliteUnderTheHood;

internal static class RecordDecoder
{
    internal static List<object?> Read(byte[] payload, Encoding encoding)
    {
        var (headerSize, headerBytes) = Varint(payload, 0);
        if (headerSize < (ulong)headerBytes || headerSize > (ulong)payload.Length)
        {
            throw new InvalidDataException("Record header extends beyond its payload.");
        }

        var types = new List<ulong>();
        var position = headerBytes;
        while ((ulong)position < headerSize)
        {
            var (type, consumed) = Varint(payload, position);
            types.Add(type);
            position = checked(position + consumed);
            if ((ulong)position > headerSize)
            {
                throw new InvalidDataException("Record serial types extend beyond the record header.");
            }
        }

        var values = new List<object?>();
        var body = (int)headerSize;
        foreach (var type in types) values.Add(Value(payload, ref body, type, encoding));
        return values;
    }

    private static object? Value(byte[] payload, ref int position, ulong type, Encoding encoding)
    {
        var length = type switch
        {
            0 or 8 or 9 => 0,
            1 => 1,
            2 => 2,
            3 => 3,
            4 => 4,
            5 => 6,
            6 or 7 => 8,
            >= 12 => checked((int)((type - (type % 2 == 0 ? 12UL : 13UL)) / 2)),
            _ => throw new NotSupportedException($"SQLite serial type {type} is reserved.")
        };
        if (length > payload.Length - position) throw new InvalidDataException("Record extends beyond its payload.");
        object? result = type switch
        {
            0 => null,
            1 or 2 or 3 or 4 or 5 or 6 => Integer(payload.AsSpan(position, length)),
            7 => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(position, 8))),
            8 => 0L,
            9 => 1L,
            >= 12 when type % 2 == 0 => payload.AsSpan(position, length).ToArray(),
            >= 13 => encoding.GetString(payload, position, length),
            _ => throw new NotSupportedException($"SQLite serial type {type} is reserved.")
        };
        position += length;
        return result;
    }

    private static long Integer(ReadOnlySpan<byte> value)
    {
        if (value.Length == 8) return BinaryPrimitives.ReadInt64BigEndian(value);
        long result = 0;
        foreach (var part in value) result = (result << 8) | part;
        var bits = value.Length * 8;
        return (result & (1L << (bits - 1))) == 0 ? result : result - (1L << bits);
    }

    private static (ulong, int) Varint(byte[] source, int offset) => Varint(source, offset, source.Length);

    private static (ulong, int) Varint(byte[] source, int offset, int end)
    {
        ulong value = 0;
        for (var i = 0; i < 9; i++)
        {
            if (offset < 0 || offset >= end || offset >= source.Length || i >= end - offset)
            {
                throw new InvalidDataException("Varint extends beyond available data.");
            }

            var current = source[offset + i];
            if (i == 8) return ((value << 8) | current, 9);
            value = (value << 7) | (uint)(current & 0x7f);
            if ((current & 0x80) == 0) return (value, i + 1);
        }
        throw new InvalidDataException("Invalid varint.");
    }

}
