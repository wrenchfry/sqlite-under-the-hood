using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace SqliteUnderTheHood;

/// <summary>
/// Reads the SQLite file format needed by the inspector without using a SQLite driver.
/// The implementation is intentionally read-only and supports a focused subset of page types.
/// </summary>
public sealed partial class SqliteDatabase : IDisposable
{
    private const int MaximumPayloadBytes = 32 * 1024 * 1024;
    private readonly PageFile bytes;
    private readonly List<TableDefinition> tables;
    private readonly int usablePageSize;
    private readonly Encoding encoding;
    public int PageSize { get; }
    public int PageCount => bytes.Length / PageSize;
    public long FileSizeBytes => bytes.FileLength;
    public string TextEncoding { get; }
    public IReadOnlyList<TableDefinition> Tables => tables;
    public IReadOnlyList<IndexDefinition> Indexes { get; }
    public WalInspection Wal => bytes.Wal;

    public SqliteDatabase(string path, string? walPath = null)
    {
        if (File.Exists(path + "-journal") && new FileInfo(path + "-journal").Length > 0)
            throw new InvalidDataException("A rollback journal is present. Export a consistent SQLite backup before inspection.");
        bytes = new PageFile(path);
        try
        {
        if (Encoding.ASCII.GetString(bytes.AsSpan(0, 16)) != "SQLite format 3\0")
        {
            throw new InvalidDataException("The file is not a SQLite 3 database.");
        }

        PageSize = Read16(16) is 1 ? 65536 : Read16(16);
        if (PageSize < 512 || PageSize > 65536 || (PageSize & (PageSize - 1)) != 0)
        {
            throw new InvalidDataException("Invalid page size.");
        }

        if (bytes.FileLength % PageSize != 0)
        {
            throw new InvalidDataException("The database file does not contain complete pages.");
        }

        bytes.Configure(PageSize, walPath ?? (File.Exists(path + "-wal") ? path + "-wal" : null));

        if (bytes[18] is not (1 or 2) || bytes[19] is not (1 or 2))
        {
            throw new InvalidDataException("Unsupported SQLite file format version.");
        }

        if (bytes[21] != 64 || bytes[22] != 32 || bytes[23] != 32)
        {
            throw new InvalidDataException("Invalid SQLite payload fractions.");
        }

        usablePageSize = PageSize - bytes[20];
        if (usablePageSize < 480)
        {
            throw new InvalidDataException("Invalid SQLite reserved-page size.");
        }

        var encodingId = Read32(56);
        encoding = encodingId switch
        {
            0 or 1 => Encoding.UTF8,
            2 => Encoding.Unicode,
            3 => Encoding.BigEndianUnicode,
            _ => throw new InvalidDataException("Invalid SQLite text encoding.")
        };

        TextEncoding = encodingId switch
        {
            0 or 1 => "UTF-8",
            2 => "UTF-16 little-endian",
            3 => "UTF-16 big-endian",
            _ => throw new InvalidDataException("Invalid SQLite text encoding.")
        };

        var declaredPageCount = Read32(28);
        if (declaredPageCount > PageCount)
        {
            throw new InvalidDataException("The SQLite header refers to pages beyond the end of the file.");
        }

        var schema = ReadPage(1)
            .Select(row => new Schema(row.Text(0), row.Text(1), int.TryParse(row.Text(3), out var root) ? root : 0, row.Text(4)))
            .ToList();
        Indexes = schema.Where(x => x.Type.Equals("index", StringComparison.OrdinalIgnoreCase) && x.RootPage > 0)
            .Select(x => new IndexDefinition(x.Name, x.RootPage, x.Sql)).ToList();
        tables = schema
            .Where(x => x.Type.Equals("table", StringComparison.OrdinalIgnoreCase) && !x.Name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
            .Where(x => x.RootPage > 0)
            .Select(x => new TableDefinition(x.Name, x.RootPage, x.Sql, SchemaParser.Columns(x.Sql), SchemaParser.RowIdColumn(x.Sql))).ToList();
        }
        catch { bytes.Dispose(); throw; }
    }

    public TableDefinition GetTable(string name) => tables.FirstOrDefault(x => x.Name.Equals(Unquote(name), StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"No table named '{name}' exists in this database.");
    public IEnumerable<SqliteRow> ReadRows(TableDefinition table) => ReadPage(table.RootPage, table.RowIdColumn);
    public DatabaseOverview Overview() => new(PageSize, PageCount, FileSizeBytes, TextEncoding, Tables, Indexes, Wal.Message);

    public QueryResult RunQuery(string queryText, int maximumRows = 500)
    {
        if (maximumRows is < 1 or > 1_000) throw new ArgumentOutOfRangeException(nameof(maximumRows));

        var query = SelectQuery.Parse(queryText);
        var table = GetTable(query.Table);
        var columns = query.Columns is ["*"] ? table.Columns : query.Columns;
        if (!query.IsCount)
        {
            foreach (var column in columns)
            {
                if (!table.Columns.Contains(column, StringComparer.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"No column named '{column}' exists in table '{table.Name}'.");
                }
            }
        }

        if (query.Filter is not null && !table.Columns.Contains(query.Filter.Column, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"No column named '{query.Filter.Column}' exists in table '{table.Name}'.");
        }

        var rows = ReadRows(table).Where(row => query.Filter is null || query.Filter.Matches(row, table.Columns));

        if (query.IsCount)
        {
            return new QueryResult(["count(*)"], [[rows.Count().ToString(CultureInfo.InvariantCulture)]], false);
        }

        var materializedRows = rows.Take(maximumRows + 1).ToList();
        var truncated = materializedRows.Count > maximumRows;
        return new QueryResult(
            columns,
            materializedRows.Take(maximumRows).Select(row => (IReadOnlyList<string>)columns.Select(column => row.ValueFor(column, table.Columns)).ToList()).ToList(),
            truncated);
    }

    public PageInspection InspectPage(int pageNumber, int maximumPreviewBytes = 65536)
    {
        if (maximumPreviewBytes is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(maximumPreviewBytes));

        var pageStart = PageStart(pageNumber);
        var headerOffset = pageNumber == 1 ? 100 : 0;
        if (bytes[pageStart + headerOffset] is not (0x02 or 0x05 or 0x0a or 0x0d))
            return new PageInspection(pageNumber, "Raw / overflow / freelist page", 0, [], [],
                Convert.ToHexString(bytes.AsSpan(pageStart, Math.Min(maximumPreviewBytes, PageSize))), []);
        var pageHeader = ReadBtreeHeader(pageNumber);
        var cells = pageHeader.CellOffsets.Select((offset, index) => DescribeCell(pageNumber, index, offset, pageHeader.PageType)).ToList();
        var children = pageHeader.ChildPages;
        var previewLength = Math.Min(maximumPreviewBytes, PageSize);
        var regions = new List<HexRegion>();
        if (pageNumber == 1) regions.Add(new(0, 100, "Database header"));
        var headerSize = pageHeader.PageType is 0x02 or 0x05 ? 12 : 8;
        regions.Add(new(headerOffset, headerSize, "B-tree header"));
        regions.Add(new(headerOffset + headerSize, cells.Count * 2, "Cell pointer array"));
        regions.AddRange(cells.Select(cell => new HexRegion(cell.Offset, cell.Length, $"Cell {cell.Index + 1}")));

        return new PageInspection(
            pageNumber,
            PageTypeName(pageHeader.PageType),
            pageHeader.CellOffsets.Count,
            children,
            cells,
            Convert.ToHexString(bytes.AsSpan(pageStart, previewLength)), regions);
    }

    public IReadOnlyList<PageTreeNode> GetTableTree(string tableName)
    {
        var nodes = new List<PageTreeNode>();
        var pendingPages = new Stack<int>();
        var visitedPages = new HashSet<int>();
        var root = tables.FirstOrDefault(x => x.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase))?.RootPage
            ?? Indexes.FirstOrDefault(x => x.Name.Equals(tableName, StringComparison.OrdinalIgnoreCase))?.RootPage
            ?? throw new ArgumentException($"No table or index named '{tableName}' exists.");
        pendingPages.Push(root);

        while (pendingPages.TryPop(out var pageNumber))
        {
            if (!visitedPages.Add(pageNumber))
            {
                throw new InvalidDataException("The table B-tree contains a page cycle or duplicate child page.");
            }

            var pageHeader = ReadBtreeHeader(pageNumber);
            if (nodes.Count >= 10_000) throw new NotSupportedException("Tree visualization is limited to 10,000 pages.");
            nodes.Add(new PageTreeNode(pageNumber, PageTypeName(pageHeader.PageType), pageHeader.CellOffsets.Count, pageHeader.ChildPages));
            for (var index = pageHeader.ChildPages.Count - 1; index >= 0; index--)
            {
                pendingPages.Push(pageHeader.ChildPages[index]);
            }
        }

        return nodes;
    }

    public void Dispose() => bytes.Dispose();

    private PageCell DescribeCell(int page, int index, int offset, byte type)
    {
        var originalOffset = offset;
        var pageStart = PageStart(page);
        var pageEnd = pageStart + usablePageSize;
        int? child = null;
        if (type is 0x02 or 0x05) { child = ReadRequiredPageReference(offset); offset += 4; }
        if (type == 0x05)
        {
            var (key, length) = Varint(offset, pageEnd);
            return new PageCell(index, originalOffset - pageStart, unchecked((long)key), null, [], length + 4, [], child);
        }
        var (payloadSize, payloadSizeBytes) = Varint(offset, pageEnd);
        var (rowId, rowIdBytes) = type == 0x0d ? Varint(checked(offset + payloadSizeBytes), pageEnd) : (0UL, 0);
        var payloadOffset = checked(offset + payloadSizeBytes + rowIdBytes);
        var checkedSize = CheckedPayloadSize(payloadSize);
        var isIndex = type is 0x02 or 0x0a;
        var localPayload = LocalPayload(checkedSize, isIndex);
        EnsureRange(payloadOffset, localPayload, pageEnd, "Record payload extends beyond its B-tree page.");
        if (localPayload < checkedSize)
        {
            EnsureRange(payloadOffset + localPayload, sizeof(uint), pageEnd, "Overflow-page pointer extends beyond its B-tree page.");
        }

        var overflow = localPayload == checkedSize
            ? []
            : OverflowPageChain(payloadOffset + localPayload, checkedSize - localPayload);
        var values = RecordDecoder.Read(Payload(page, payloadOffset, checkedSize, isIndex), encoding).Select(SqliteRow.Format).ToList();
        return new PageCell(index, originalOffset - pageStart, type == 0x0d ? unchecked((long)rowId) : null,
            checkedSize, overflow, payloadOffset - originalOffset + localPayload + (overflow.Count > 0 ? 4 : 0), values, child);
    }

    private List<int> OverflowPageChain(int pointerOffset, int remaining)
    {
        var overflowPages = new List<int>();
        var nextPage = ReadPageReference(pointerOffset);
        var visitedPages = new HashSet<int>();
        while (remaining > 0)
        {
            if (nextPage == 0)
            {
                throw new InvalidDataException("The overflow-page chain ends before the record payload is complete.");
            }

            if (!visitedPages.Add(nextPage))
            {
                throw new InvalidDataException("The overflow-page chain contains a cycle.");
            }

            overflowPages.Add(nextPage);
            var start = PageStart(nextPage);
            remaining -= Math.Min(usablePageSize - 4, remaining);
            nextPage = remaining > 0 ? ReadPageReference(start) : 0;
        }

        return overflowPages;
    }

    private static string PageTypeName(byte pageType) => pageType switch
    {
        0x02 => "Interior index B-tree",
        0x05 => "Interior table B-tree",
        0x0a => "Leaf index B-tree",
        0x0d => "Leaf table B-tree",
        _ => $"Unknown (0x{pageType:X2})"
    };

    private BtreePageHeader ReadBtreeHeader(int pageNumber)
    {
        var pageStart = PageStart(pageNumber);
        var headerOffset = pageStart + (pageNumber == 1 ? 100 : 0);
        EnsureRange(headerOffset, 8, pageStart + usablePageSize, "B-tree header extends beyond its page.");
        var pageType = bytes[headerOffset];
        if (pageType is not (0x02 or 0x05 or 0x0a or 0x0d))
        {
            throw new InvalidDataException($"Page {pageNumber} has an invalid SQLite B-tree page type.");
        }

        var isInterior = pageType is 0x02 or 0x05;
        var headerSize = isInterior ? 12 : 8;
        EnsureRange(headerOffset, headerSize, pageStart + usablePageSize, "B-tree header extends beyond its page.");
        var cellCount = Read16(headerOffset + 3);
        var pointerArray = checked(headerOffset + headerSize);
        var pointerArrayBytes = checked(cellCount * sizeof(ushort));
        EnsureRange(pointerArray, pointerArrayBytes, pageStart + usablePageSize, "B-tree cell pointers extend beyond their page.");
        var firstCellOffset = checked(pointerArray + pointerArrayBytes);
        var cellOffsets = new List<int>(cellCount);
        var distinctCellOffsets = new HashSet<int>();
        var childPages = new List<int>(isInterior ? cellCount + 1 : 0);

        for (var index = 0; index < cellCount; index++)
        {
            var relativeOffset = Read16(pointerArray + index * sizeof(ushort));
            if (relativeOffset < firstCellOffset - pageStart || relativeOffset >= usablePageSize)
            {
                throw new InvalidDataException($"Cell {index} on page {pageNumber} has an invalid offset.");
            }

            var cellOffset = checked(pageStart + relativeOffset);
            EnsureRange(cellOffset, isInterior ? sizeof(uint) : 1, pageStart + usablePageSize, "B-tree cell extends beyond its page.");
            if (!distinctCellOffsets.Add(cellOffset))
            {
                throw new InvalidDataException($"Page {pageNumber} contains duplicate cell pointers.");
            }

            cellOffsets.Add(cellOffset);
            if (isInterior)
            {
                childPages.Add(ReadRequiredPageReference(cellOffset));
            }
        }

        if (isInterior)
        {
            childPages.Add(ReadRequiredPageReference(headerOffset + 8));
        }

        return new BtreePageHeader(pageType, cellOffsets, childPages);
    }

    private IEnumerable<SqliteRow> ReadPage(int page, string? rowIdColumn = null)
    {
        var pendingPages = new Stack<int>();
        var visitedPages = new HashSet<int>();
        pendingPages.Push(page);

        while (pendingPages.TryPop(out var pageNumber))
        {
            if (!visitedPages.Add(pageNumber))
            {
                throw new InvalidDataException("The table B-tree contains a page cycle or duplicate child page.");
            }

            var pageHeader = ReadBtreeHeader(pageNumber);
            if (pageHeader.PageType == 0x05)
            {
                for (var index = pageHeader.ChildPages.Count - 1; index >= 0; index--)
                {
                    pendingPages.Push(pageHeader.ChildPages[index]);
                }

                continue;
            }

            if (pageHeader.PageType != 0x0d)
            {
                throw new NotSupportedException($"Page {pageNumber} is not a table B-tree page.");
            }

            foreach (var cell in pageHeader.CellOffsets)
            {
                var cellEnd = PageStart(pageNumber) + usablePageSize;
                var (size, sizeBytes) = Varint(cell, cellEnd);
                var (rowId, idBytes) = Varint(checked(cell + sizeBytes), cellEnd);
                var payloadOffset = checked(cell + sizeBytes + idBytes);
                var payloadSize = CheckedPayloadSize(size);
                yield return new SqliteRow(RecordDecoder.Read(Payload(pageNumber, payloadOffset, payloadSize), encoding), unchecked((long)rowId), rowIdColumn);
            }
        }
    }

    private byte[] Payload(int page, int offset, int size, bool isIndex = false)
    {
        var pageEnd = PageStart(page) + usablePageSize;
        var local = LocalPayload(size, isIndex);
        EnsureRange(offset, local, pageEnd, "Record payload extends beyond its B-tree page.");
        if (local == size) return bytes[offset..(offset + size)];

        var result = new byte[size];
        bytes.CopyTo(offset, result, 0, local);
        var copied = local;
        EnsureRange(offset + local, sizeof(uint), pageEnd, "Overflow-page pointer extends beyond its B-tree page.");
        var nextPage = ReadPageReference(offset + local);
        var visitedPages = new HashSet<int>();
        while (copied < size)
        {
            if (nextPage == 0)
            {
                throw new InvalidDataException("The overflow-page chain ends before the record payload is complete.");
            }

            if (!visitedPages.Add(nextPage))
            {
                throw new InvalidDataException("The overflow-page chain contains a cycle.");
            }

            var start = PageStart(nextPage);
            var amount = Math.Min(usablePageSize - 4, size - copied);
            EnsureRange(start + 4, amount, start + usablePageSize, "Overflow payload extends beyond its page.");
            bytes.CopyTo(start + 4, result, copied, amount);
            copied += amount;
            nextPage = copied < size ? ReadPageReference(start) : 0;
        }

        return result;
    }

    private int LocalPayload(int size, bool isIndex = false)
    {
        // This is SQLite's formula for deciding how much of a large payload remains on the B-tree page.
        var minimum = ((usablePageSize - 12) * 32 / 255) - 23;
        var maximum = isIndex ? ((usablePageSize - 12) * 64 / 255) - 23 : usablePageSize - 35;
        if (size <= maximum) return size;
        var candidate = minimum + ((size - minimum) % (usablePageSize - 4));
        return candidate <= maximum ? candidate : minimum;
    }

    private int PageStart(int page)
    {
        if (page < 1 || page > PageCount)
        {
            throw new InvalidDataException($"Page {page} lies outside the database file.");
        }

        return checked((page - 1) * PageSize);
    }

    private ushort Read16(int offset)
    {
        EnsureRange(offset, sizeof(ushort), bytes.Length, "A 16-bit field extends beyond the database file.");
        return BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset, sizeof(ushort)));
    }

    private uint Read32(int offset)
    {
        EnsureRange(offset, sizeof(uint), bytes.Length, "A 32-bit field extends beyond the database file.");
        return BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, sizeof(uint)));
    }

    private int ReadPageReference(int offset)
    {
        var page = Read32(offset);
        if (page == 0)
        {
            return 0;
        }

        if (page > PageCount)
        {
            throw new InvalidDataException($"Page reference {page} lies outside the database file.");
        }

        return checked((int)page);
    }

    private int ReadRequiredPageReference(int offset)
    {
        var page = ReadPageReference(offset);
        return page != 0
            ? page
            : throw new InvalidDataException("A B-tree child page reference cannot be zero.");
    }

    private static (ulong, int) Varint(byte[] source, int offset) => Varint(source, offset, source.Length);

    private (ulong, int) Varint(int offset, int end)
    {
        var length = Math.Min(9, end - offset);
        if (length <= 0) throw new InvalidDataException("Varint extends beyond available data.");
        return Varint(bytes.AsSpan(offset, length).ToArray(), 0, length);
    }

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

    private static int CheckedPayloadSize(ulong payloadSize)
    {
        if (payloadSize > MaximumPayloadBytes)
        {
            throw new InvalidDataException("Record payload exceeds the supported database size.");
        }

        return checked((int)payloadSize);
    }

    private static void EnsureRange(int offset, int length, int end, string message)
    {
        if (offset < 0 || length < 0 || offset > end || length > end - offset)
        {
            throw new InvalidDataException(message);
        }
    }

    private sealed record BtreePageHeader(byte PageType, IReadOnlyList<int> CellOffsets, IReadOnlyList<int> ChildPages);

    internal static string Unquote(string value) => value.Trim() switch
    {
        ['"', .. var content, '"'] => content.Replace("\"\"", "\""),
        ['[', .. var content, ']'] => content,
        ['`', .. var content, '`'] => content,
        var raw => raw
    };
}
