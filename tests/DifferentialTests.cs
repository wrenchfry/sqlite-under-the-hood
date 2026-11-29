using System.Globalization;
using Microsoft.Data.Sqlite;
using SqliteUnderTheHood;
using Xunit;

namespace SqliteUnderTheHood.Tests;

public sealed class DifferentialTests
{
    [Theory]
    [InlineData("INTEGER")]
    [InlineData("NUMERIC")]
    [InlineData("TEXT")]
    [InlineData("REAL")]
    [InlineData("BLOB")]
    [InlineData("TEXT COLLATE NOCASE")]
    [InlineData("TEXT COLLATE RTRIM")]
    public void EqualityAndNullSemanticsMatchSqlite(string declaration)
    {
        using var fixture = new DatabaseFixture($"""
            CREATE TABLE values_table(id INTEGER PRIMARY KEY, value {declaration});
            INSERT INTO values_table(value) VALUES
                (NULL), (0), (1), (-1), (8.0), (3.5), ('8.0'), ('008'), ('8'), ('text'), ('TEXT'), ('text '),
                (X'38'), (''), ('NULL'), (9007199254740993), (9223372036854775807), (-9223372036854775808),
                (9007199254740992.0), ('3.0e+5'), ('not a number'), (0.1), (1e-5), (1e15), (1e16), (1e-4);
            """);
        using var database = new SqliteDatabase(fixture.Path);
        using var connection = new SqliteConnection($"Data Source={fixture.Path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        string[] literals = ["NULL", "0", "1", "-1", "8", "8.0", "3.5", "'8.0'", "'008'", "'8'", "'text'", "'TEXT'", "'text '", "X'38'", "''", "'NULL'", "9007199254740993", "9007199254740992.0", "9223372036854775807", "9223372036854775808.0", "-9223372036854775808", "'3.0e+5'", "300000", "'not a number'"];
        foreach (var literal in literals.Concat(["0.1", "'0.1'", "1e-5", "1e15", "1e16", "1e-4", "-0.0"]))
            foreach (var op in new[] { "=", "!=", "==", "<>" })
                Compare(connection, database, $"SELECT id FROM values_table WHERE value {op} {literal}");
        Compare(connection, database, "SELECT id FROM values_table WHERE value IS NULL");
        Compare(connection, database, "SELECT id FROM values_table WHERE value IS NOT NULL");
    }

    [Fact]
    public void TokenizesQuotesCommentsAndStatementBoundaries()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE \"odd table\"(\"from\" TEXT, \"*\" INTEGER); INSERT INTO \"odd table\" VALUES('it''s; fine', 7);");
        using var database = new SqliteDatabase(fixture.Path);
        Assert.Equal("7", database.RunQuery("SELECT /* projection */ \"*\" FROM [odd table] WHERE `from` = 'it''s; fine'; -- end").Rows.Single().Single());
        Assert.Throws<ArgumentException>(() => SelectQuery.Parse("SELECT * FROM t WHERE x = 'a' OR 1=1"));
        Assert.Throws<ArgumentException>(() => SelectQuery.Parse("SELECT * FROM t WHERE x = 1; SELECT * FROM t"));
        Assert.Throws<ArgumentException>(() => SelectQuery.Parse("SELECT * FROM t /*"));
    }

    [Fact]
    public void TraceDescribesPagesActuallyVisitedByTheScan()
    {
        using var fixture = new DatabaseFixture("PRAGMA page_size=512; CREATE TABLE items(id INTEGER PRIMARY KEY); WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<1000) INSERT INTO items SELECT x FROM n;");
        using var database = new SqliteDatabase(fixture.Path);
        var result = database.RunQuery("SELECT count(*) FROM items WHERE id = 999");
        Assert.Equal("1", result.Rows.Single().Single());
        Assert.NotNull(result.Trace);
        Assert.Equal(1000, result.Trace.RowsExamined);
        Assert.Equal(database.GetTableTree("items").Select(p => p.PageNumber), result.Trace.Steps.Select(p => p.PageNumber));
    }

    private static void Compare(SqliteConnection connection, SqliteDatabase database, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var expected = new List<string>();
        while (reader.Read()) expected.Add(reader.GetInt64(0).ToString(CultureInfo.InvariantCulture));
        var actual = database.RunQuery(sql).Rows.Select(row => row[0]).ToList();
        reader.Close();
        using var details = connection.CreateCommand();
        details.CommandText = "SELECT sqlite_version() || ':' || quote(value) FROM values_table WHERE id=19";
        Assert.True(expected.SequenceEqual(actual), $"{sql}: SQLite=[{string.Join(',', expected)}]; reader=[{string.Join(',', actual)}]; {details.ExecuteScalar()}");
    }
}
