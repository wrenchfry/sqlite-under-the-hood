namespace SqliteUnderTheHood;

public sealed partial class SqliteDatabase
{
    public FreelistInspection InspectFreelist()
    {
        var declared = Read32(36);
        var trunks = new List<FreelistTrunk>();
        var visited = new HashSet<int>();
        var next = ReadPageReference(32);
        while (next != 0)
        {
            if (!visited.Add(next)) throw new InvalidDataException($"Freelist cycle or duplicate at page {next}.");
            var start = PageStart(next);
            var following = ReadPageReference(start);
            var count = Read32(start + 4);
            if (count > usablePageSize / 4 - 2) throw new InvalidDataException($"Freelist trunk {next} has too many leaf entries.");
            var leaves = new List<int>();
            for (var i = 0; i < count; i++)
            {
                var leaf = ReadRequiredPageReference(start + 8 + i * 4);
                if (!visited.Add(leaf)) throw new InvalidDataException($"Freelist contains duplicate page {leaf}.");
                leaves.Add(leaf);
            }
            trunks.Add(new(next, following, leaves));
            next = following;
        }
        if (declared != visited.Count) throw new InvalidDataException($"Freelist header declares {declared} pages, but the chain contains {visited.Count}.");
        return new((int)declared, trunks);
    }

    public DiagnosticReport Diagnose()
    {
        var issues = new List<DiagnosticIssue>();
        var owners = new Dictionary<int, string>();
        var checkedPages = 0;
        void Claim(int page, string owner)
        {
            if (!owners.TryAdd(page, owner)) issues.Add(new("error", page, $"Page shared by {owners[page]} and {owner}."));
        }
        try
        {
            var free = InspectFreelist();
            foreach (var trunk in free.Trunks)
            {
                Claim(trunk.PageNumber, "freelist trunk");
                foreach (var leaf in trunk.LeafPages) Claim(leaf, "freelist leaf");
            }
        }
        catch (InvalidDataException error) { issues.Add(new("error", null, error.Message)); }
        var roots = new[] { (Name: "sqlite_schema", RootPage: 1) }
            .Concat(Tables.Select(t => (t.Name, t.RootPage)))
            .Concat(Indexes.Select(t => (t.Name, t.RootPage)));
        foreach (var root in roots)
        {
            var pending = new Stack<int>();
            var visited = new HashSet<int>();
            pending.Push(root.RootPage);
            while (pending.TryPop(out var number))
            {
                if (++checkedPages > 10_000)
                    return new(false, checkedPages - 1, issues.Append(new DiagnosticIssue("warning", null, "Inspection stopped at 10,000 pages; report is incomplete.")).ToList());
                if (!visited.Add(number)) { issues.Add(new("error", number, $"Cycle or duplicate child in {root.Name}.")); continue; }
                Claim(number, root.Name);
                try
                {
                    var header = ReadBtreeHeader(number);
                    var inspection = InspectPage(number, 1);
                    if (inspection.Diagnostic is not null) issues.Add(new("error", number, inspection.Diagnostic));
                    foreach (var cell in inspection.Cells)
                        if (header.Freeblocks.Any(block => cell.Offset < block.Offset + block.Length && block.Offset < cell.Offset + cell.Length))
                            issues.Add(new("error", number, "A cell overlaps a freeblock."));
                    var ranges = inspection.Cells.OrderBy(c => c.Offset).ToList();
                    for (var i = 1; i < ranges.Count; i++)
                        if (ranges[i - 1].Offset + ranges[i - 1].Length > ranges[i].Offset)
                            issues.Add(new("error", number, "Cell payload ranges overlap."));
                    foreach (var overflow in inspection.Cells.SelectMany(c => c.OverflowPages)) Claim(overflow, $"{root.Name} overflow");
                    foreach (var child in header.ChildPages) pending.Push(child);
                }
                catch (Exception error) when (error is InvalidDataException or NotSupportedException or OverflowException or EndOfStreamException)
                { issues.Add(new("error", number, error.Message)); }
            }
        }
        if (Wal.Message.Contains("mismatch", StringComparison.OrdinalIgnoreCase) || Wal.Message.Contains("Incomplete", StringComparison.OrdinalIgnoreCase))
            issues.Add(new("warning", null, Wal.Message));
        return new(true, checkedPages, issues);
    }
}

public sealed record FreelistTrunk(int PageNumber, int NextTrunk, IReadOnlyList<int> LeafPages);
public sealed record FreelistInspection(int TotalPages, IReadOnlyList<FreelistTrunk> Trunks);
public sealed record DiagnosticIssue(string Severity, int? PageNumber, string Message);
public sealed record DiagnosticReport(bool Complete, int CheckedPages, IReadOnlyList<DiagnosticIssue> Issues);
