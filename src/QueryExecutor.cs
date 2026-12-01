using System.Globalization;

namespace SqliteUnderTheHood;

public sealed partial class SqliteDatabase
{
    public QueryResult RunQuery(string queryText, int maximumRows = 500)
    {
        if (maximumRows is < 1 or > 1_000) throw new ArgumentOutOfRangeException(nameof(maximumRows));

        var query = SelectQuery.Parse(queryText);
        var table = GetTable(query.Table);
        if (!table.SupportsQueries) throw new NotSupportedException("This table uses WITHOUT ROWID or generated columns. Inspect its storage pages instead.");
        var columns = query.IsWildcard ? table.Columns : query.Columns;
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

        var definition = table.ColumnDefinitions.FirstOrDefault(c => c.Name.Equals(query.Filter?.Column, StringComparison.OrdinalIgnoreCase));
        if (definition is not null && definition.Collation.ToUpperInvariant() is not ("BINARY" or "NOCASE" or "RTRIM"))
            throw new NotSupportedException($"Custom collation '{definition.Collation}' is not supported.");
        var trace = new QueryTrace();
        var rows = ReadPage(table.RootPage, table.RowIdColumn, trace).Where(row => query.Filter is null || query.Filter.Matches(row, table.Columns, definition));

        if (query.IsCount)
        {
            return new QueryResult(["count(*)"], [[rows.Count().ToString(CultureInfo.InvariantCulture)]], false, trace);
        }

        var resultRows = new List<IReadOnlyList<string>>();
        var locations = new List<RowLocation?>();
        var resultBytes = 0;
        var truncated = false;
        foreach (var row in rows)
        {
            if (resultRows.Count == maximumRows) { truncated = true; break; }
            var values = columns.Select(column => row.ValueFor(column, table.Columns)).ToList();
            var rowBytes = values.Sum(System.Text.Encoding.UTF8.GetByteCount);
            if (rowBytes > 4 * 1024 * 1024 - resultBytes) { truncated = true; break; }
            resultBytes += rowBytes;
            resultRows.Add(values);
            locations.Add(row.Location);
        }
        return new QueryResult(columns, resultRows, truncated, trace, locations);
    }

}
