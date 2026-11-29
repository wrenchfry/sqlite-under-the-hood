namespace SqliteUnderTheHood;

/// <summary>A bounded page cache over a stable, read-only file and optional committed WAL overlay.</summary>
internal sealed class PageFile : IDisposable
{
    private const int CachePages = 64;
    private readonly FileStream stream;
    private readonly Dictionary<int, byte[]> cache = [];
    private readonly Queue<int> order = [];
    private WalReader? wal;
    private int pageSize = 100;
    public int Length { get; private set; }
    public long FileLength => stream.Length;
    public WalInspection Wal => wal?.Inspection ?? new(false, 0, 0, 0, [], "No WAL supplied. The main file must be a consistent snapshot.");

    public PageFile(string path)
    {
        stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 100 or > int.MaxValue)
        {
            stream.Dispose();
            throw new InvalidDataException("Database files must be between 100 bytes and 2 GiB.");
        }
        Length = (int)stream.Length;
    }

    public void Configure(int size, string? walPath)
    {
        pageSize = size;
        cache.Clear();
        order.Clear();
        if (walPath is not null && File.Exists(walPath) && new FileInfo(walPath).Length > 0)
        {
            wal = new WalReader(walPath, size);
            if (wal.Inspection.DatabasePages > 0)
                Length = checked(wal.Inspection.DatabasePages * pageSize);
        }
    }

    public byte this[int offset] => Page(offset / pageSize)[offset % pageSize];
    public byte[] this[Range range]
    {
        get { var (offset, length) = range.GetOffsetAndLength(Length); return AsSpan(offset, length).ToArray(); }
    }

    public ReadOnlySpan<byte> AsSpan(int offset, int length)
    {
        if (offset < 0 || length < 0 || offset > Length - length)
            throw new InvalidDataException("Read extends beyond the database snapshot.");
        if (length == 0) return [];
        var first = offset / pageSize;
        if ((offset + length - 1) / pageSize == first)
            return Page(first).AsSpan(offset % pageSize, length);
        var result = new byte[length];
        CopyTo(offset, result, 0, length);
        return result;
    }

    public void CopyTo(int offset, byte[] destination, int destinationOffset, int length)
    {
        while (length > 0)
        {
            var amount = Math.Min(length, pageSize - offset % pageSize);
            Page(offset / pageSize).AsSpan(offset % pageSize, amount).CopyTo(destination.AsSpan(destinationOffset));
            offset += amount;
            destinationOffset += amount;
            length -= amount;
        }
    }

    private byte[] Page(int index)
    {
        if (cache.TryGetValue(index, out var found)) return found;
        var data = new byte[pageSize];
        if (wal is null || !wal.TryReadPage(index + 1, data))
        {
            stream.Position = (long)index * pageSize;
            stream.ReadExactly(data);
        }
        if (cache.Count == CachePages) cache.Remove(order.Dequeue());
        cache.Add(index, data);
        order.Enqueue(index);
        return data;
    }

    public void Dispose() { wal?.Dispose(); stream.Dispose(); }
}
