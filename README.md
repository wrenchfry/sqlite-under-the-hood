# SQLite Under the Hood

A read-only, interactive SQLite storage explorer for students and curious developers. A custom C# reader connects SQL results to records, B-trees and bytes. SQLite is used as the reference engine in tests, not as the application's reader.

## Try the demo

With the .NET 10 SDK:

```powershell
dotnet run --project SqliteUnderTheHood.csproj -- --urls http://localhost:5087
```

Open [localhost:5087](http://localhost:5087) and choose **Explore the sample**, or upload a `.db`, `.sqlite`, or `.sqlite3` snapshot. The bundled example contains 160 inventory rows, two indexes, overflow records and a freelist. A [hosted demo](https://custom-database-manager.onrender.com/) is also available; its version depends on the deployed revision.

1. Select a table and run a query; follow the numbered **Query traversal** links.
2. Open **B-tree** for a table or index and follow child/overflow links. Use **Schema** to see column affinity, collation and the stored definition.
3. Inspect a page's hex and ASCII bytes; select headers, pointers or cells to highlight their ranges. Jump to any page by number.
4. Explore **Write-ahead log**, **Free pages**, **Diagnostics** and **Learning guide** for the remaining structures and exercises.

Queries support selected columns, `*`, `count(*)`, quoted identifiers and one `=`, `==`, `!=`, `<>`, `IS NULL` or `IS NOT NULL` filter. Comparisons preserve NULL/storage-class behavior, column affinity and built-in BINARY, NOCASE and RTRIM collations. Results stop at 500 rows or 4 MiB of formatted values. The trace shows this reader's table scan, not SQLite's optimizer plan.

Uploads accept up to 128 MiB per file; the local reader handles main files below 2 GiB using a 64-page cache. Use a SQLite backup or a matching database/WAL pair copied with writers stopped. An optional WAL is validated and overlaid through the last valid commit. A main file alone can omit committed WAL data. Public uploads have no login and expire after 30 minutes of inactivity; use a local instance for sensitive files.

Table and index B-trees, including WITHOUT ROWID storage, can be inspected. SQL execution for WITHOUT ROWID/generated-column tables, joins, expressions, sorting, grouping, virtual tables and writes is outside the supported grammar. Diagnostics report structural evidence with page context and retain damaged pages as raw hex; they do not replace SQLite's `integrity_check`.

## Command line

```powershell
dotnet run -- sample.db ".page 1"
dotnet run -- sample.db ".tree inventory_category"
dotnet run -- sample.db ".freelist"
dotnet run -- sample.db ".wal"
dotnet run -- sample.db ".check"
dotnet run -- sample.db "SELECT name FROM inventory WHERE category = 'Fruit'"
```

An adjacent `sample.db-wal` is detected automatically. Inspection commands return JSON; `.check` exits nonzero for errors or an incomplete scan. `.dbinfo`, `.tables` and `.schema` remain available.

## Tests

```powershell
dotnet test SqliteUnderTheHood.sln --configuration Release
```

The suite creates real SQLite files, checks page sizes/encodings and overflow/index structures, mutates copies for corruption tests, and runs 882 query comparisons against SQLite 3.53.3 through the pinned test dependency. Floating-point-to-TEXT conversion can differ with older SQLite versions or FP_DIGITS settings; see [compatibility and architecture](docs/architecture.md).

For web regression checks, install the test-only dependencies with `npm ci --prefix tests/web`, start the server at `http://127.0.0.1:5087`, then run `npm test --prefix tests/web`. Run `npm run test:browser --prefix tests/web` for Chrome desktop/mobile, keyboard, dialog, recovery and automated WCAG checks. Chrome must be installed; set `CHROME_PATH` for a custom executable. Set `EXPLORER_URL` to check another address. Screenshots and accessibility reports are generated under `tests/web/artifacts/`. These checks supplement visual review and do not constitute an accessibility certification. CI runs .NET checks on Windows/Linux and both web checks on Linux.

Use `npm run format:check --prefix tests/web` to check the static UI and browser-test formatting. The browser, accessibility and formatting packages are test-only; the deployed application still serves plain HTML, CSS and JavaScript.

## Further reading

- [Classroom lab](docs/classroom-lab.md): six experiments with predictions, byte ranges and query costs.
- [Architecture and limits](docs/architecture.md): component boundaries, memory, snapshots and comparison semantics.
- [Interface review](docs/design-review.md): book references, comparable database tools, design decisions and remaining usability research.
- [Measured benchmarks](docs/benchmarks.md): workloads, environment, raw samples and tradeoffs.
- [Contributing](CONTRIBUTING.md): reproducible fixtures and a review checklist.

There is no usage telemetry or verified adoption count. Classroom feedback is welcome; usage claims should be supported by evidence.

## Container

```powershell
docker build -t sqlite-under-the-hood .
docker run --rm -p 8080:8080 sqlite-under-the-hood
```

The published application includes the sample and static assets. Uploaded database/WAL pairs are temporary files inside the container.
