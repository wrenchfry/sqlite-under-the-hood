# SQLite Under the Hood

A read-only SQLite explorer written in C#. Follow query results down to B-tree pages, records and raw bytes. The application reads files directly; SQLite is used as the reference engine in tests.

[Try the live demo](https://custom-database-manager.onrender.com/), then choose **Explore the sample**.

## Run locally

With the .NET 10 SDK:

```powershell
dotnet run --project SqliteUnderTheHood.csproj -- --urls http://localhost:5087
```

Open [localhost:5087](http://localhost:5087). Use the bundled sample or upload a `.db`, `.sqlite` or `.sqlite3` file, up to 128 MiB per file.

## What you can inspect

- Table and index B-trees, overflow pages, schema and free pages.
- Page hex and ASCII with highlighted headers, pointers and cells.
- WAL frames and commits, plus structural corruption diagnostics.
- Query traversal and a guided walkthrough. Open any result row's storage link to highlight its record bytes.

## Limits and snapshots

Queries support column lists, `*`, `count(*)` and one `WHERE` filter using `=`, `==`, `!=`, `<>`, `IS NULL` or `IS NOT NULL`. Results stop at 500 rows or 4 MiB. Joins, expressions, sorting, grouping, virtual-table queries and writes are unsupported. WITHOUT ROWID and generated-column tables are inspection-only. Traversal shows this reader's table scan.

Use a SQLite backup or a matching database/WAL pair copied with writers stopped: a main file alone can omit committed WAL data. Public uploads expire after 30 minutes of inactivity; run locally for private files. Diagnostics supplement SQLite's `integrity_check`.

## Command line

```powershell
dotnet run -- sample.db ".page 1"
dotnet run -- sample.db "SELECT name FROM inventory WHERE category = 'Lighting'"
```

Also available: `.tree <name>`, `.freelist`, `.wal`, `.check`, `.dbinfo`, `.tables` and `.schema`. An adjacent `sample.db-wal` is detected automatically.

## Tests

```powershell
dotnet test SqliteUnderTheHood.sln --configuration Release
```

Tests cover real SQLite files, malformed pages and query comparisons against SQLite.

For web checks, keep the local server running and use Node.js 22 and Chrome:

```powershell
npm ci --prefix tests/web
npm test --prefix tests/web
npm run test:browser --prefix tests/web
```

## Container

```powershell
docker build -t sqlite-under-the-hood .
docker run --rm -p 8080:8080 sqlite-under-the-hood
```
