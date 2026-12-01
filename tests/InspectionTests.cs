using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using SqliteUnderTheHood;
using Xunit;

namespace SqliteUnderTheHood.Tests;

public sealed class InspectionTests
{
    [Theory]
    [InlineData(512)]
    [InlineData(65536)]
    public void QueryLocationsIdentifyProjectedRecordsAfterFilteringAndTruncation(int pageSize)
    {
        using var fixture = new DatabaseFixture($"""
            PRAGMA page_size={pageSize};
            CREATE TABLE items(id INTEGER PRIMARY KEY, name TEXT, notes TEXT);
            WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<80)
            INSERT INTO items SELECT x, printf('item-%03d', x), hex(zeroblob(600)) FROM n;
            """);
        using var database = new SqliteDatabase(fixture.Path);
        var result = database.RunQuery("SELECT name FROM items WHERE id != 1", maximumRows: 7);

        Assert.True(result.Truncated);
        Assert.Equal(7, result.Rows.Count);
        Assert.NotNull(result.RowLocations);
        Assert.Equal(result.Rows.Count, result.RowLocations.Count);
        for (var index = 0; index < result.Rows.Count; index++)
        {
            var location = Assert.IsType<RowLocation>(result.RowLocations[index]);
            var page = database.InspectPage(location.PageNumber);
            var cell = Assert.Single(page.Cells, cell => cell.Index == location.CellIndex);
            Assert.Equal((long)index + 2, cell.RowId);
            Assert.Equal(result.Rows[index][0], cell.Values[1]);
            Assert.Contains(page.Regions, region => region.Offset == cell.Offset && region.Length == cell.Length);
            if (pageSize == 512) Assert.NotEmpty(cell.OverflowPages);
        }
    }

    [Fact]
    public void EmptyResultsAndComputedCountsHaveNoStoredRecordToInspect()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(id INTEGER PRIMARY KEY);");
        using var database = new SqliteDatabase(fixture.Path);
        var empty = database.RunQuery("SELECT * FROM items");
        Assert.Empty(empty.Rows);
        Assert.NotNull(empty.RowLocations);
        Assert.Empty(empty.RowLocations);
        var count = database.RunQuery("SELECT count(*) FROM items");
        Assert.Equal("0", count.Rows.Single().Single());
        Assert.Null(count.RowLocations);
    }

    [Theory]
    [InlineData(512)]
    [InlineData(65536)]
    public void InspectsIndexRecordsOverflowAndFreelist(int pageSize)
    {
        using var fixture = new DatabaseFixture($"""
            PRAGMA page_size={pageSize};
            CREATE TABLE items(id INTEGER PRIMARY KEY, name TEXT UNIQUE);
            CREATE INDEX by_name ON items(name);
            WITH RECURSIVE n(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM n WHERE x<600)
            INSERT INTO items SELECT x, printf('%05d',x) || hex(zeroblob(600)) FROM n;
            CREATE TABLE discarded(value BLOB);
            INSERT INTO discarded VALUES(zeroblob(200000));
            DROP TABLE discarded;
            """);
        using var database = new SqliteDatabase(fixture.Path);
        Assert.Equal(pageSize, database.PageSize);
        Assert.Equal(2, database.Indexes.Count);
        var nodes = database.GetTableTree("by_name");
        var cells = nodes.SelectMany(n => database.InspectPage(n.PageNumber).Cells).ToList();
        Assert.Equal(600, cells.Count);
        Assert.All(cells, cell => Assert.Equal(2, cell.Values.Count));
        Assert.Contains(cells, cell => cell.Values[0].StartsWith("00001", StringComparison.Ordinal));
        if (pageSize == 512) Assert.Contains(cells, c => c.OverflowPages.Count > 0);
        Assert.True(database.InspectFreelist().TotalPages > 0);
        Assert.Empty(database.Diagnose().Issues);
        var page = database.InspectPage(1);
        Assert.Equal(pageSize * 2, page.HexPreview.Length);
        Assert.Contains(page.Regions, r => r.Label == "Database header" && r.Length == 100);
    }

    [Fact]
    public void ReadsCommittedWalSnapshotAndRejectsBadHeaderChecksums()
    {
        using var fixture = new DatabaseFixture("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE items(id INTEGER); INSERT INTO items VALUES(42);", keepOpen: true);
        var snapshot = fixture.Path + ".snapshot";
        File.Copy(fixture.Path, snapshot);
        File.Copy(fixture.Path + "-wal", snapshot + "-wal");
        using (var database = new SqliteDatabase(snapshot))
        {
            var result = database.RunQuery("SELECT id FROM items");
            Assert.Equal("42", result.Rows.Single().Single());
            var location = Assert.IsType<RowLocation>(Assert.Single(result.RowLocations!));
            var cell = database.InspectPage(location.PageNumber).Cells[location.CellIndex];
            Assert.Equal("42", Assert.Single(cell.Values));
            Assert.True(database.Wal.Present);
            Assert.True(database.Wal.CommittedFrames > 0);
            Assert.Contains(database.Wal.Frames, f => f.IsCommit);
        }
        var wal = File.ReadAllBytes(snapshot + "-wal");
        wal[24] ^= 1;
        File.WriteAllBytes(snapshot + "-wal", wal);
        Assert.Throws<InvalidDataException>(() => new SqliteDatabase(snapshot));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoresIncompleteOrDamagedWalTailWithoutPublishingItsCommit(bool corrupt)
    {
        using var fixture = new DatabaseFixture("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE items(id INTEGER); INSERT INTO items VALUES(42);", keepOpen: true);
        var snapshot = fixture.Path + ".snapshot";
        File.Copy(fixture.Path, snapshot);
        File.Copy(fixture.Path + "-wal", snapshot + "-wal");
        var wal = File.ReadAllBytes(snapshot + "-wal");
        if (corrupt) wal[^1] ^= 1;
        else wal = wal[..^1];
        File.WriteAllBytes(snapshot + "-wal", wal);
        using var database = new SqliteDatabase(snapshot);
        Assert.Empty(database.RunQuery("SELECT id FROM items").Rows);
        Assert.Contains(database.Diagnose().Issues, issue => issue.Severity == "warning");
    }

    [Fact]
    public void KeepsDamagedPageBytesAvailableForInspection()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(id INTEGER); INSERT INTO items VALUES(1);");
        int root;
        int size;
        using (var database = new SqliteDatabase(fixture.Path)) { root = database.GetTable("items").RootPage; size = database.PageSize; }
        var data = File.ReadAllBytes(fixture.Path);
        var start = (root - 1) * size;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + 1), (ushort)(size - 4));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + size - 4), (ushort)(size - 4));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(start + size - 2), 4);
        File.WriteAllBytes(fixture.Path, data);
        using var damaged = new SqliteDatabase(fixture.Path);
        var inspection = damaged.InspectPage(root);
        Assert.NotNull(inspection.Diagnostic);
        Assert.Equal(size * 2, inspection.HexPreview.Length);
        Assert.Contains(damaged.Diagnose().Issues, issue => issue.PageNumber == root);
    }

    [Fact]
    public void InspectsWithoutRowidTreesButRejectsMisleadingQueryResults()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(a TEXT, b INTEGER, PRIMARY KEY(b,a)) WITHOUT ROWID; INSERT INTO items VALUES('value',42);");
        using var database = new SqliteDatabase(fixture.Path);
        Assert.Contains(database.GetTableTree("items"), node => node.PageType == "Leaf index B-tree");
        Assert.Equal(["42", "value"], database.InspectPage(database.GetTable("items").RootPage).Cells.Single().Values);
        Assert.Throws<NotSupportedException>(() => database.RunQuery("SELECT * FROM items"));
    }

    [Fact]
    public void BoundsQueryOutputWithoutMaterializingAllMatchingRows()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(id INTEGER PRIMARY KEY, value TEXT); INSERT INTO items(value) VALUES(hex(zeroblob(3000000)));");
        using var database = new SqliteDatabase(fixture.Path);
        var result = database.RunQuery("SELECT value FROM items");
        Assert.True(result.Truncated);
        Assert.Empty(result.Rows);
        Assert.Equal("1", database.RunQuery("SELECT id FROM items").Rows.Single().Single());
    }

    [Theory]
    [InlineData(768)]
    [InlineData(1026)]
    [InlineData(32770)]
    public void RejectsEvenPageSizesThatAreNotPowersOfTwo(ushort size)
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(id INTEGER);");
        var data = File.ReadAllBytes(fixture.Path);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(16), size);
        File.WriteAllBytes(fixture.Path, data);
        Assert.Throws<InvalidDataException>(() => new SqliteDatabase(fixture.Path));
    }

    [Fact]
    public void ReportsDamagedTreeAndFreelistWithPageContext()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(id INTEGER); INSERT INTO items VALUES(1);");
        int root;
        int size;
        using (var original = new SqliteDatabase(fixture.Path)) { root = original.GetTable("items").RootPage; size = original.PageSize; }
        var data = File.ReadAllBytes(fixture.Path);
        data[(root - 1) * size] = 0xff;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(36), 1);
        File.WriteAllBytes(fixture.Path, data);
        using var damaged = new SqliteDatabase(fixture.Path);
        var report = damaged.Diagnose();
        Assert.Contains(report.Issues, i => i.PageNumber == root && i.Severity == "error");
        Assert.Contains(report.Issues, i => i.Message.Contains("Freelist", StringComparison.Ordinal));
    }

    [Fact]
    public void OpensFilesLargerThanTheOldUploadLimit()
    {
        using var fixture = new DatabaseFixture("CREATE TABLE items(data BLOB); INSERT INTO items VALUES(zeroblob(12000000));");
        using var database = new SqliteDatabase(fixture.Path);
        Assert.True(database.FileSizeBytes > 10 * 1024 * 1024);
        Assert.Equal("1", database.RunQuery("SELECT count(*) FROM items").Rows.Single().Single());
    }
}

internal sealed class DatabaseFixture : IDisposable
{
    private readonly string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly SqliteConnection connection;
    public string Path { get; }
    public DatabaseFixture(string sql, bool keepOpen = false)
    {
        Directory.CreateDirectory(directory);
        Path = System.IO.Path.Combine(directory, "fixture.sqlite");
        connection = new SqliteConnection($"Data Source={Path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
        if (!keepOpen) connection.Close();
    }
    public void Dispose() { connection.Dispose(); Directory.Delete(directory, true); }
}
