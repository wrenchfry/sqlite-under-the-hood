using System.Buffers.Binary;

namespace SqliteUnderTheHood;

/// <summary>Validates the checksum chain and exposes only frames through the last commit.</summary>
internal sealed class WalReader : IDisposable
{
    private readonly FileStream stream;
    private readonly Dictionary<int, long> committedPages = [];
    public WalInspection Inspection { get; }

    public WalReader(string path, int pageSize)
    {
        stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try { Inspection = Read(pageSize); }
        catch { stream.Dispose(); throw; }
    }

    private WalInspection Read(int pageSize)
    {
        var header = new byte[32];
        if (stream.Length < header.Length) throw new InvalidDataException("Truncated WAL header.");
        stream.ReadExactly(header);
        var magic = Read32(header, 0);
        if (magic is not (0x377f0682 or 0x377f0683) || Read32(header, 4) != 3007000)
            throw new InvalidDataException("Invalid or unsupported WAL header.");
        if (Read32(header, 8) != pageSize) throw new InvalidDataException("WAL and database page sizes differ.");
        var littleEndian = magic == 0x377f0682;
        var (sum1, sum2) = Checksum(header.AsSpan(0, 24), 0, 0, littleEndian);
        if (sum1 != Read32(header, 24) || sum2 != Read32(header, 28))
            throw new InvalidDataException("WAL header checksum mismatch.");
        var frames = new List<WalFrame>();
        var offsets = new List<long>();
        var frameHeader = new byte[24];
        var page = new byte[pageSize];
        var lastCommit = 0;
        var databasePages = 0;
        var tail = "";
        while (stream.Position < stream.Length)
        {
            if (stream.Length - stream.Position < 24L + pageSize) { tail = "Incomplete trailing frame ignored."; break; }
            if (frames.Count >= 1_000_000) throw new InvalidDataException("WAL exceeds the one-million-frame inspection limit.");
            stream.ReadExactly(frameHeader);
            var offset = stream.Position;
            stream.ReadExactly(page);
            if (!header.AsSpan(16, 8).SequenceEqual(frameHeader.AsSpan(8, 8))) { tail = "WAL salt mismatch; trailing frames ignored."; break; }
            var next = Checksum(frameHeader.AsSpan(0, 8), sum1, sum2, littleEndian);
            next = Checksum(page, next.Item1, next.Item2, littleEndian);
            if (next.Item1 != Read32(frameHeader, 16) || next.Item2 != Read32(frameHeader, 20))
            { tail = "WAL frame checksum mismatch; trailing frames ignored."; break; }
            var pageNumber = Read32(frameHeader, 0);
            var size = Read32(frameHeader, 4);
            if (pageNumber is 0 or > int.MaxValue || size > int.MaxValue / pageSize)
                throw new InvalidDataException("WAL page reference exceeds the supported database size.");
            sum1 = next.Item1; sum2 = next.Item2;
            frames.Add(new WalFrame(frames.Count + 1, (int)pageNumber, (int)size, size != 0));
            offsets.Add(offset);
            if (size != 0) { lastCommit = frames.Count; databasePages = (int)size; }
        }
        for (var i = 0; i < lastCommit; i++)
            if (frames[i].PageNumber <= databasePages) committedPages[frames[i].PageNumber] = offsets[i];
        return new WalInspection(true, pageSize, lastCommit, databasePages, frames,
            $"{lastCommit} frames through the last commit; {frames.Count - lastCommit} uncommitted frames ignored. {tail}".Trim());
    }

    public bool TryReadPage(int pageNumber, byte[] destination)
    {
        if (!committedPages.TryGetValue(pageNumber, out var offset)) return false;
        stream.Position = offset;
        stream.ReadExactly(destination);
        return true;
    }

    private static uint Read32(byte[] data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
    private static (uint, uint) Checksum(ReadOnlySpan<byte> data, uint first, uint second, bool littleEndian)
    {
        unchecked
        {
            for (var i = 0; i < data.Length; i += 8)
            {
                var a = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data[i..]) : BinaryPrimitives.ReadUInt32BigEndian(data[i..]);
                var b = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(data[(i + 4)..]) : BinaryPrimitives.ReadUInt32BigEndian(data[(i + 4)..]);
                first += a + second; second += b + first;
            }
        }
        return (first, second);
    }
    public void Dispose() => stream.Dispose();
}
