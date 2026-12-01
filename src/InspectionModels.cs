using System.Globalization;

namespace SqliteUnderTheHood;

public sealed record ColumnDefinition(string Name, string Affinity, string Collation);
public sealed record TableDefinition(string Name, int RootPage, string Sql, IReadOnlyList<string> Columns, string? RowIdColumn = null)
{
    public IReadOnlyList<ColumnDefinition> ColumnDefinitions { get; } = SchemaParser.Metadata(Sql);
    public bool SupportsQueries { get; } = !SqlLexer.Tokenize(Sql).Any(t => t.Is("WITHOUT") || t.Is("GENERATED") || t.Is("AS"));
}
public sealed record IndexDefinition(string Name, int RootPage, string Sql);
public sealed record DatabaseOverview(int PageSize, int PageCount, long FileSizeBytes, string TextEncoding, IReadOnlyList<TableDefinition> Tables,
    IReadOnlyList<IndexDefinition> Indexes, string Snapshot);
public sealed record RowLocation(int PageNumber, int CellIndex);
public sealed record QueryResult(IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, bool Truncated, QueryTrace? Trace = null,
    IReadOnlyList<RowLocation?>? RowLocations = null);
public sealed record TraversalStep(int PageNumber, string PageType, int CellCount, IReadOnlyList<int> ChildPages);
public sealed class QueryTrace
{
    public string Strategy => "Table scan in B-tree order; secondary indexes are inspected separately.";
    public List<TraversalStep> Steps { get; } = [];
    public int PagesVisited { get; internal set; }
    public int RowsExamined { get; internal set; }
    public bool Truncated => PagesVisited > Steps.Count;
}
public sealed record PageCell(int Index, int Offset, long? RowId, int? PayloadSize, IReadOnlyList<int> OverflowPages, int Length, IReadOnlyList<string> Values, int? ChildPage);
public sealed record HexRegion(int Offset, int Length, string Label);
public sealed record PageInspection(int PageNumber, string PageType, int CellCount, IReadOnlyList<int> ChildPages, IReadOnlyList<PageCell> Cells, string HexPreview, IReadOnlyList<HexRegion> Regions, string? Diagnostic = null);
public sealed record PageTreeNode(int PageNumber, string PageType, int CellCount, IReadOnlyList<int> ChildPages);
internal sealed record Schema(string Type, string Name, int RootPage, string Sql);

public sealed record WalFrame(int Number, int PageNumber, int DatabasePages, bool IsCommit);
public sealed record WalInspection(bool Present, int PageSize, int CommittedFrames, int DatabasePages, IReadOnlyList<WalFrame> Frames, string Message);

public sealed class SqliteRow(IReadOnlyList<object?> values, long? rowId = null, string? rowIdColumn = null, RowLocation? location = null)
{
    public RowLocation? Location { get; } = location;
    public string Text(int index) => Format(values.ElementAtOrDefault(index));
    public string ValueFor(string column, IReadOnlyList<string> columns) => Format(Raw(column, columns));
    public object? Raw(string column, IReadOnlyList<string> columns)
    {
        var index = columns.ToList().FindIndex(x => x.Equals(SqliteDatabase.Unquote(column), StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new ArgumentException($"No column named '{column}' exists in this table.");
        var value = values.ElementAtOrDefault(index);
        return value is null && rowId.HasValue && columns[index].Equals(rowIdColumn, StringComparison.OrdinalIgnoreCase)
            ? rowId.Value
            : value;
    }
    internal static string Format(object? value) => value switch
    {
        null => "NULL",
        byte[] blob => $"X'{Convert.ToHexString(blob)}'",
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
