namespace SqliteUnderTheHood;

public sealed partial class SqliteDatabase
{
    public PageInspection InspectPage(int pageNumber, int maximumPreviewBytes = 65536)
    {
        if (maximumPreviewBytes is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(maximumPreviewBytes));
        var pageStart = PageStart(pageNumber);
        try { return InspectBtree(pageNumber, maximumPreviewBytes); }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException)
        {
            return new(pageNumber, "Damaged / raw page", 0, [], [],
                Convert.ToHexString(bytes.AsSpan(pageStart, Math.Min(maximumPreviewBytes, PageSize))), [], error.Message);
        }
    }

    private PageInspection InspectBtree(int pageNumber, int maximumPreviewBytes)
    {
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
        regions.AddRange(pageHeader.Freeblocks);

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

}
