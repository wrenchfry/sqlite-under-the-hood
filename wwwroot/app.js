const uploadForm = document.querySelector("#upload-form");
const fileInput = document.querySelector("#database-file");
const uploadButton = uploadForm.querySelector('button[type="submit"]');
const workspace = document.querySelector("#workspace");
const statusElement = document.querySelector("#status");
const metadataElement = document.querySelector("#metadata");
const tablesElement = document.querySelector("#tables");
const tableCountElement = document.querySelector("#table-count");
const selectedTableElement = document.querySelector("#selected-table");
const queryForm = document.querySelector("#query-form");
const sqlInput = document.querySelector("#sql");
const queryButton = queryForm.querySelector('button[type="submit"]');
const queryOutput = document.querySelector("#query-output");
const treeOutput = document.querySelector("#tree-output");

const pageDialog = document.querySelector("#page-dialog");
const pageDialogTitle = document.querySelector("#page-dialog-title");
const pageOutput = document.querySelector("#page-output");
const viewButtons = document.querySelectorAll("[data-view]");

let tables = [];
let selectedTable = null;
let activeView = "query";
let indexes = [];
let selectedIndex = null;
let pageCount = 0;
let currentPage = null;
let hexOffset = 0;
let overviewVersion = 0;
let pageSize = 0;
let currentResult = null;
let selectedRegion = null;
let querySequence = 0;
let pageSequence = 0;
let pageHistory = [];
let lastObjectView = "query";
const objectViews = ["query", "tree", "schema"];
const databaseDialog = document.querySelector("#database-dialog");
const valueDialog = document.querySelector("#value-dialog");
const structureCache = new Map();
const treeCache = new Map();
const quoteIdentifier = (name) => '"' + name.replaceAll('"', '""') + '"';
const objectMedia = window.matchMedia?.("(max-width: 720px)");
objectMedia?.addEventListener("change", (event) => {
  document.querySelector("#objects-disclosure").open = !event.matches;
});

async function request(path, options) {
  const response = await fetch(path, options);
  const payload = response.headers
    .get("content-type")
    ?.includes("application/json")
    ? await response.json()
    : null;

  if (!response.ok) {
    throw new Error(
      payload?.error || payload?.title || "The request could not be completed.",
    );
  }

  return payload;
}

function escapeHtml(value) {
  return String(value ?? "").replace(
    /[&<>"']/g,
    (character) =>
      ({
        "&": "&amp;",
        "<": "&lt;",
        ">": "&gt;",
        '"': "&quot;",
        "'": "&#39;",
      })[character],
  );
}

function formatBytes(value) {
  return value < 1024 * 1024
    ? `${(value / 1024).toFixed(1)} KB`
    : `${(value / (1024 * 1024)).toFixed(2)} MB`;
}

function setStatus(message, isError = false) {
  statusElement.textContent = message;
  statusElement.classList.toggle("error", isError);
}

function setEmptyOutput(element, message) {
  element.textContent = message;
  element.classList.add("empty");
}

function renderOverview(response) {
  const database = response.database;
  overviewVersion++;
  structureCache.clear();
  treeCache.clear();
  tables = database.tables;
  indexes = database.indexes;
  pageCount = database.pageCount;
  pageSize = database.pageSize;
  selectedTable = null;
  selectedIndex = null;
  currentResult = null;
  document.body.classList.add("database-open");
  document.querySelector("#intro").hidden = true;
  document.querySelector("#file-name").textContent = response.fileName;
  document.querySelector("#snapshot-note").textContent = database.snapshot;
  document.querySelector("#snapshot-summary").textContent =
    database.snapshot.startsWith("No WAL")
      ? "Main-file snapshot · consistency details"
      : "Committed WAL snapshot · consistency details";
  document.querySelector("#page-number").max = pageCount;
  metadataElement.innerHTML = [
    ["Page size", database.pageSize.toLocaleString() + " B"],
    ["Pages", database.pageCount.toLocaleString()],
    ["Encoding", database.textEncoding],
    ["File size", formatBytes(database.fileSizeBytes)],
    ["Tables / indexes", tables.length + " / " + indexes.length],
  ]
    .map(
      ([label, value]) =>
        `<div><dt>${escapeHtml(label)}</dt><dd>${escapeHtml(value)}</dd></div>`,
    )
    .join("");
  tableCountElement.textContent = tables.length;
  document.querySelector("#index-count").textContent = indexes.length;
  function objectButton(object, index, kind) {
    return `<button type="button" class="table-choice" data-${kind}="${index}" aria-pressed="false" title="${escapeHtml(object.name)} · root page ${object.rootPage}"><span>${escapeHtml(object.name)}</span><small>p. ${object.rootPage}</small></button>`;
  }
  tablesElement.innerHTML = tables.length
    ? tables
        .map((table, index) => objectButton(table, index, "table-index"))
        .join("")
    : '<p class="muted">No stored tables.</p>';
  document.querySelector("#indexes").innerHTML = indexes.length
    ? indexes.map((item, index) => objectButton(item, index, "index")).join("")
    : '<p class="muted">No indexes.</p>';
  document.querySelector("#object-filter").value = "";
  document.querySelector("#no-objects").hidden = true;
  workspace.hidden = false;
  setView("query");
  if (tables.length) selectTable(0);
  else if (indexes.length) selectIndex(0);
  else {
    selectedTableElement.textContent = "No stored tables";
    document.querySelector("#object-description").textContent =
      "You can still inspect page bytes and database tools.";
    setQueryEnabled(false);
    document.querySelector("#inspect-root").disabled = true;
    setEmptyOutput(queryOutput, "This snapshot has no stored table to query.");
    setEmptyOutput(treeOutput, "No table or index B-tree is selected.");
    document.querySelector("#schema-output").textContent =
      "No schema object is selected.";
    document.querySelector("#trace-output").replaceChildren();
    document.querySelector("#trace-summary").textContent = "";
  }
  if (databaseDialog.open) databaseDialog.close();
}

function setQueryEnabled(enabled) {
  sqlInput.disabled = !enabled;
  queryButton.disabled = !enabled;
  document.querySelectorAll("[data-preset]").forEach((button) => {
    button.disabled = !enabled;
  });
  document.querySelector("#query-tab").disabled = !enabled;
}

function updateObjectSelection() {
  const object = selectedIndex || selectedTable;
  selectedTableElement.textContent = object.name;
  document.querySelector("#selection-kind").textContent = selectedIndex
    ? "Index"
    : "Table";
  document.querySelector("#object-description").textContent =
    "Root page " +
    object.rootPage +
    (selectedTable
      ? " · " + selectedTable.columns.length + " columns"
      : " · keys and row locators");
  document.querySelector("#object-selection-label").textContent = object.name;
  document.querySelector("#inspect-root").disabled = false;
  document
    .querySelectorAll("[data-table-index], [data-index]")
    .forEach((button) => {
      const active = selectedIndex
        ? button.dataset.index !== undefined &&
          indexes[Number(button.dataset.index)] === selectedIndex
        : button.dataset.tableIndex !== undefined &&
          tables[Number(button.dataset.tableIndex)] === selectedTable;
      button.setAttribute("aria-pressed", String(active));
    });
  if (window.matchMedia?.("(max-width: 720px)")?.matches)
    document.querySelector("#objects-disclosure").open = false;
  renderSchema(object);
}

function selectTable(index, runQuery = true) {
  const table = tables[index];
  if (!table) return;
  const desiredView = objectViews.includes(activeView) ? activeView : "query";
  querySequence++;
  selectedTable = table;
  selectedIndex = null;
  currentResult = null;
  sqlInput.value = "SELECT * FROM " + quoteIdentifier(table.name);
  setQueryEnabled(table.supportsQueries);
  document.querySelector("#query-error").hidden = true;
  document.querySelector("#trace-output").replaceChildren();
  document.querySelector("#trace-summary").textContent = "";
  setEmptyOutput(
    queryOutput,
    table.supportsQueries
      ? "Run a query to read this table."
      : "This table's storage can be inspected, but its SQL layout is outside this reader's supported subset.",
  );
  updateObjectSelection();
  setView(table.supportsQueries ? desiredView : "tree");
  if (runQuery && activeView === "query") runQueryForSelectedTable();
}

function selectIndex(index) {
  const item = indexes[index];
  if (!item) return;
  querySequence++;
  selectedIndex = item;
  selectedTable = null;
  currentResult = null;
  setQueryEnabled(false);
  document.querySelector("#query-error").hidden = true;
  document.querySelector("#trace-output").replaceChildren();
  document.querySelector("#trace-summary").textContent = "";
  updateObjectSelection();
  setView("tree");
}

function renderSchema(object) {
  const columnRows = selectedTable
    ? selectedTable.columnDefinitions
        .map(
          (column) =>
            `<tr><td class="mono">${escapeHtml(column.name)}${column.name === selectedTable.rowIdColumn ? ' <span class="muted">(rowid alias)</span>' : ""}</td><td>${escapeHtml(column.affinity)}</td><td>${escapeHtml(column.collation)}</td></tr>`,
        )
        .join("")
    : "";
  document.querySelector("#schema-output").innerHTML = `
    ${selectedTable ? '<h3>Columns</h3><div class="table-scroll schema-table"><table><caption class="sr-only">Column affinity and collation</caption><thead><tr><th scope="col">Column</th><th scope="col">Affinity</th><th scope="col">Collation</th></tr></thead><tbody>' + columnRows + "</tbody></table></div>" : ""}
    <h3>Stored definition</h3>${object.sql && object.sql !== "NULL" ? '<pre class="schema-sql">' + escapeHtml(object.sql) + "</pre>" : '<p class="muted">SQLite created this index for a table constraint; no separate CREATE INDEX statement is stored.</p>'}
    ${selectedTable ? '<p class="muted">Affinity guides conversions; a value still has its own SQLite storage class.</p>' : ""}`;
}

function setView(view) {
  if (view === "query" && selectedIndex) view = "tree";
  activeView = view;
  const isObjectView = objectViews.includes(view);
  if (isObjectView) lastObjectView = view;
  document.querySelector("#object-workspace").hidden = !isObjectView;
  document.querySelectorAll(".view-panel").forEach((panel) => {
    panel.hidden = panel.id !== view + "-view";
  });
  viewButtons.forEach((button) => {
    const active = button.dataset.view === view;
    button.classList.toggle("active", active);
    if (button.getAttribute("role") === "tab") {
      button.setAttribute("aria-selected", String(active));
      button.tabIndex = active ? 0 : -1;
    } else button.setAttribute("aria-pressed", String(active));
  });
  document
    .querySelector("#explore-nav")
    .classList.toggle("active", isObjectView);
  document
    .querySelector("#explore-nav")
    .setAttribute("aria-pressed", String(isObjectView));
  if (view === "tree" && (selectedTable || selectedIndex))
    loadTree((selectedIndex || selectedTable).name);
  if (["wal", "freelist", "diagnostics"].includes(view)) loadStructure(view);
}

function renderQuery(result) {
  currentResult = result;
  const headers = result.columns
    .map((column) => `<th scope="col">${escapeHtml(column)}</th>`)
    .join("");
  const rows = result.rows
    .map(
      (row, rowIndex) =>
        `<tr>${row
          .map((value, columnIndex) =>
            value.length > 90
              ? `<td><button type="button" class="value-preview" data-cell-row="${rowIndex}" data-cell-column="${columnIndex}">${escapeHtml(value.slice(0, 90))}…<span class="sr-only"> Open full value in ${escapeHtml(result.columns[columnIndex])}, result row ${rowIndex + 1}</span></button></td>`
              : `<td>${escapeHtml(value)}</td>`,
          )
          .join("")}</tr>`,
    )
    .join("");
  const count = result.rows.length;
  queryOutput.classList.remove("empty");
  queryOutput.innerHTML = `
    <p class="result-summary"><strong>${count.toLocaleString()} ${count === 1 ? "result row" : "result rows"}${result.truncated ? " shown" : ""}</strong><span>Formatted SQLite values</span></p>
    ${result.truncated ? '<p class="notice">Stopped at the 500-row or 4 MiB limit. Select fewer columns or narrow the filter.</p>' : ""}
    <div class="table-scroll" tabindex="0" role="region" aria-label="Query results"><table><caption class="sr-only">Query results</caption><thead><tr>${headers}</tr></thead><tbody>${rows || `<tr><td colspan="${result.columns.length}">No rows matched. Try All rows or change the filter.</td></tr>`}</tbody></table></div>`;
  renderTrace(result.trace);
}

function renderTree(nodes) {
  const depths = new Map([[nodes[0].pageNumber, 0]]);
  const parents = new Map();
  for (const node of nodes)
    for (const child of node.childPages) {
      depths.set(child, (depths.get(node.pageNumber) || 0) + 1);
      parents.set(child, node.pageNumber);
    }
  const shown = nodes.slice(0, 300);
  treeOutput.classList.remove("empty");
  treeOutput.innerHTML = `
    <div class="tree-summary"><span><strong>Root</strong> page ${nodes[0].pageNumber}</span><span>${nodes.length.toLocaleString()} pages</span><span>${Math.max(...depths.values()) + 1} levels</span></div>
    <div class="tree-list" tabindex="0" role="region" aria-label="B-tree pages">${shown
      .map(
        (
          node,
          index,
        ) => `<article class="tree-row ${index === 0 ? "root" : ""}" style="--depth:${depths.get(node.pageNumber) || 0}">
      <div class="page-card-main"><strong>${index === 0 ? "Root · " : ""}Page ${node.pageNumber}</strong><span class="page-kind">${escapeHtml(node.pageType)}</span></div>
      <p>${node.cellCount} cells · depth ${depths.get(node.pageNumber) || 0}${parents.has(node.pageNumber) ? " · parent " + parents.get(node.pageNumber) : ""}</p>
      ${pageLink(node.pageNumber, "Inspect page " + node.pageNumber)}
      ${node.childPages.length ? '<div class="child-links">Children: ' + node.childPages.map((number) => pageLink(number)).join(" ") + "</div>" : ""}
    </article>`,
      )
      .join("")}</div>
    ${nodes.length > shown.length ? '<p class="muted">First 300 pages shown. Use the page-number field to inspect other pages.</p>' : ""}`;
}

function pageLink(number, label = "Page " + number) {
  return `<button type="button" class="page-link" data-page-number="${number}">${escapeHtml(label)}</button>`;
}

function renderPage(page) {
  currentPage = page;
  hexOffset = 0;
  selectedRegion = null;
  pageDialogTitle.textContent = "Page " + page.pageNumber;
  pageOutput.innerHTML = `
    <p class="page-type">${escapeHtml(page.pageType)}</p>
    ${page.diagnostic ? '<p class="notice">' + escapeHtml(page.diagnostic) + "</p>" : ""}
    <p>${page.cellCount} cells · snapshot page version</p>
    <div class="page-navigation"><button type="button" id="page-back" ${pageHistory.length ? "" : "disabled hidden"}>Back to page ${pageHistory.at(-1) || ""}</button>${page.pageNumber > 1 ? pageLink(page.pageNumber - 1, "Previous page") : ""}${page.pageNumber < pageCount ? pageLink(page.pageNumber + 1, "Next page") : ""}<span class="logical-offset">Logical file offset 0x${((page.pageNumber - 1) * pageSize).toString(16).toUpperCase()}</span></div>
    ${page.childPages.length ? `<details id="page-children" ${page.childPages.length <= 4 ? "open" : ""}><summary>Child pages (${page.childPages.length})</summary><div class="child-links">${page.childPages.map((number) => pageLink(number)).join(" ")}</div></details>` : '<p class="muted">No child pages.</p>'}
    <details><summary>Decoded cells (${page.cells.length})</summary>
    <ul class="cell-list">${page.cells
      .map(
        (cell) => `<li>
      <button type="button" data-region="Cell ${cell.index + 1}" data-region-offset="${cell.offset}">Cell ${cell.index + 1} · offset ${cell.offset} · ${cell.length} bytes</button>
      <span>${cell.rowId === null ? "" : "Row ID / separator: " + escapeHtml(cell.rowId)} ${cell.payloadSize === null ? "" : " · payload: " + cell.payloadSize + " bytes"}</span>
      <span>${escapeHtml(cell.values.map((v) => (v.length > 300 ? v.slice(0, 300) + "…" : v)).join(" | "))}</span>
      ${cell.childPage ? pageLink(cell.childPage, "Left child: " + cell.childPage) : ""}
      ${cell.overflowPages.length ? "<span>Overflow: " + cell.overflowPages.map((n) => pageLink(n)).join(" ") + "</span>" : ""}
    </li>`,
      )
      .join("")}</ul></details>
    <h3>Page bytes</h3><div id="byte-map" class="byte-map" role="img" aria-label="Page regions in physical byte order"></div>
    <p class="muted">Choose a structure to highlight its byte range. Hex offsets are relative to this page.</p>
    <div class="hex-legend">${page.regions
      .filter((r) => !/^Cell \d+$/.test(r.label))
      .map(
        (r) =>
          `<button type="button" class="${regionKind(r)}" data-region="${escapeHtml(r.label)}" data-region-offset="${r.offset}">${escapeHtml(r.label)}${r.label === "Freeblock" ? " · " + r.offset : ""}</button>`,
      )
      .join("")}</div>
    <p id="hex-selection" role="status">All bytes · 256 bytes at a time</p>
    <div class="hex-controls"><button type="button" data-hex-move="-256">Earlier bytes</button><span id="hex-range"></span><button type="button" data-hex-move="256">Later bytes</button></div>
    <div id="hex-grid" class="hex-grid" tabindex="0" role="region" aria-label="Hexadecimal page bytes"></div>`;
  renderHex();
}

function regionKind(region) {
  if (!region) return "";
  if (region.label === "Cell pointer array") return "pointers";
  if (/^Cell \d+$/.test(region.label)) return "cell";
  if (region.label === "Freeblock") return "freeblock";
  return "header";
}

function renderHex(selected = selectedRegion) {
  const bytes = currentPage.hexPreview.match(/../g) || [];
  const end = Math.min(bytes.length, hexOffset + 256);
  document.querySelector("#hex-range").textContent =
    hexOffset + "–" + (end - 1) + " / " + bytes.length;
  pageOutput.querySelector('[data-hex-move="-256"]').disabled = hexOffset === 0;
  pageOutput.querySelector('[data-hex-move="256"]').disabled =
    end === bytes.length;
  let html = "";
  for (let offset = hexOffset; offset < end; offset += 16) {
    const row = bytes.slice(offset, Math.min(offset + 16, end));
    html += `<div class="hex-row"><span class="hex-address">${offset.toString(16).toUpperCase().padStart(4, "0")}</span><span class="hex-values">${row
      .map((value, index) => {
        const at = offset + index;
        const region = currentPage.regions.find(
          (r) => at >= r.offset && at < r.offset + r.length,
        );
        const selectedByte =
          selected &&
          at >= selected.offset &&
          at < selected.offset + selected.length;
        const kind = regionKind(region);
        return `<span class="hex-byte ${kind} ${selectedByte ? "selected" : ""}" title="${escapeHtml((region?.label || "Unallocated / content") + " · byte " + at)}">${value}</span>`;
      })
      .join(" ")}</span><span class="hex-ascii">${escapeHtml(
      row
        .map((value) => {
          const n = parseInt(value, 16);
          return n >= 32 && n <= 126 ? String.fromCharCode(n) : ".";
        })
        .join(""),
    )}</span></div>`;
  }
  document.querySelector("#hex-grid").innerHTML = html;
  document.querySelector("#byte-map").innerHTML = currentPage.regions
    .map((region) => {
      const kind = regionKind(region);
      return `<span class="${kind} ${region === selected ? "selected" : ""}" style="left:${(region.offset / bytes.length) * 100}%;width:${(region.length / bytes.length) * 100}%" title="${escapeHtml(region.label)} · ${region.offset}–${region.offset + region.length - 1}"></span>`;
    })
    .join("");
  pageOutput
    .querySelectorAll("[data-region]")
    .forEach((button) =>
      button.setAttribute(
        "aria-pressed",
        String(Number(button.dataset.regionOffset) === selected?.offset),
      ),
    );
}

function renderTrace(trace) {
  const output = document.querySelector("#trace-output");
  document.querySelector("#trace-summary").textContent = trace
    ? trace.rowsExamined.toLocaleString() +
      " rows · " +
      trace.pagesVisited.toLocaleString() +
      " pages"
    : "";
  if (!trace) {
    output.replaceChildren();
    return;
  }
  output.innerHTML = `<p>${escapeHtml(trace.strategy)}</p>
    <p>${trace.rowsExamined.toLocaleString()} rows examined · ${trace.pagesVisited.toLocaleString()} B-tree pages visited${trace.truncated ? " · first 512 steps shown" : ""}</p>
    <ol class="trace-steps">${trace.steps.map((step, index) => `<li><span>Step ${index + 1}</span>${pageLink(step.pageNumber)}<small>${escapeHtml(step.pageType)} · ${step.cellCount} cells</small></li>`).join("")}</ol>`;
}

async function loadStructure(view) {
  const output = document.querySelector("#" + view + "-output");
  const version = overviewVersion;
  setEmptyOutput(output, "Reading snapshot…");
  try {
    const data = structureCache.get(view) || (await request("/api/" + view));
    if (version === overviewVersion) structureCache.set(view, data);
    if (version !== overviewVersion) return;
    output.classList.remove("empty");
    if (view === "wal" && !data.present) {
      output.innerHTML =
        '<div class="empty-state"><h3>No WAL file was supplied</h3><p>You are viewing the main database only. To inspect log frames, reopen a matching database and -wal snapshot copied with writers stopped.</p><button type="button" data-open-database>Open a database with a WAL…</button></div>';
    } else if (view === "wal") {
      output.innerHTML = `<p>${escapeHtml(data.message)}</p><p class="muted">Salts and cumulative checksums are validated before a frame is used. Page links open the latest committed snapshot version.</p><div id="wal-frames"></div>`;
      let start = 0;
      function frames() {
        const shown = data.frames.slice(start, start + 100);
        document.querySelector("#wal-frames").innerHTML =
          `<div class="hex-controls"><button type="button" data-wal-prev ${start === 0 ? "disabled" : ""}>Earlier frames</button><span>${data.frames.length ? start + 1 : 0}–${start + shown.length} / ${data.frames.length}</span><button type="button" data-wal-next ${start + shown.length >= data.frames.length ? "disabled" : ""}>Later frames</button></div><ol class="wal-timeline">${shown.map((frame) => `<li class="${frame.isCommit ? "commit" : ""}"><strong>Frame ${frame.number}</strong> → ${pageLink(frame.pageNumber)} <span>${frame.isCommit ? "COMMIT · " + frame.databasePages + " database pages" : frame.number <= data.committedFrames ? "committed" : "uncommitted · ignored"}</span></li>`).join("")}</ol>`;
        output.querySelector("[data-wal-prev]").onclick = () => {
          start = Math.max(0, start - 100);
          frames();
        };
        output.querySelector("[data-wal-next]").onclick = () => {
          start += 100;
          frames();
        };
      }
      frames();
    } else if (view === "freelist") {
      output.innerHTML =
        data.totalPages === 0
          ? '<div class="empty-state"><h3>No pages on the freelist</h3><p>This is a valid state. SQLite may still have unused space inside active B-tree pages. The learning guide explains the difference.</p><button type="button" data-open-learn>Read the storage guide</button></div>'
          : `<p><strong>${data.totalPages}</strong> free pages · ${data.trunks.length} trunks</p>` +
            data.trunks
              .slice(0, 500)
              .map(
                (trunk) =>
                  `<article class="page-card"><div><strong>Trunk ${trunk.pageNumber}</strong> → ${trunk.nextTrunk || "end"}<p>${trunk.leafPages.length} leaf entries</p>${pageLink(trunk.pageNumber, "Inspect trunk")}<details><summary>Free leaf pages</summary>${trunk.leafPages
                    .slice(0, 500)
                    .map((n) => pageLink(n))
                    .join(
                      " ",
                    )}${trunk.leafPages.length > 500 ? "<p>First 500 entries shown.</p>" : ""}</details></div></article>`,
              )
              .join("") +
            (data.trunks.length > 500 ? "<p>First 500 trunks shown.</p>" : "");
    } else {
      output.innerHTML = `<p>${data.complete ? "Inspection complete" : "Partial inspection"} · ${data.checkedPages} B-tree pages checked</p>${data.issues.length ? "<ul>" + data.issues.map((issue) => `<li class="notice"><strong>${escapeHtml(issue.severity)}</strong> ${issue.pageNumber ? pageLink(issue.pageNumber) : ""} ${escapeHtml(issue.message)}</li>`).join("") + "</ul>" : '<p class="tree-explainer">No structural problems found within these checks.</p>'}`;
    }
  } catch (error) {
    setEmptyOutput(output, error.message);
    setStatus(error.message, true);
  }
}

async function runQueryForSelectedTable() {
  if (!selectedTable?.supportsQueries) return;
  const sequence = ++querySequence;
  const version = overviewVersion;
  const sql = sqlInput.value;
  queryButton.disabled = true;
  queryOutput.setAttribute("aria-busy", "true");
  document.querySelector("#query-error").hidden = true;
  setStatus("Reading rows…");
  try {
    const result = await request("/api/query", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ sql }),
    });
    if (
      sequence !== querySequence ||
      version !== overviewVersion ||
      sql !== sqlInput.value
    )
      return;
    renderQuery(result);
    setStatus(
      "Query complete · " +
        result.rows.length.toLocaleString() +
        " result rows.",
    );
  } catch (error) {
    if (sequence !== querySequence || version !== overviewVersion) return;
    const alert = document.querySelector("#query-error");
    alert.textContent = error.message;
    alert.hidden = false;
    currentResult = null;
    setEmptyOutput(
      queryOutput,
      "Edit the query and run it again, or choose All rows.",
    );
    document.querySelector("#trace-output").replaceChildren();
    document.querySelector("#trace-summary").textContent = "";
    setStatus("The query could not be run.", true);
  } finally {
    if (sequence === querySequence) {
      queryButton.disabled = !selectedTable?.supportsQueries;
      queryOutput.removeAttribute("aria-busy");
    }
  }
}

async function loadTree(tableName) {
  setEmptyOutput(treeOutput, `Loading storage pages for ${tableName}…`);
  try {
    const version = overviewVersion;
    const nodes =
      treeCache.get(tableName) ||
      (await request(`/api/tables/${encodeURIComponent(tableName)}/tree`));
    if (version !== overviewVersion) return;
    treeCache.set(tableName, nodes);
    if (
      (selectedIndex || selectedTable)?.name !== tableName ||
      activeView !== "tree"
    ) {
      return;
    }
    if (nodes.length === 0) {
      setEmptyOutput(treeOutput, "No B-tree pages were found for this table.");
      return;
    }
    renderTree(nodes);
    setStatus(`Showing the B-tree pages for ${tableName}.`);
  } catch (error) {
    setEmptyOutput(treeOutput, error.message);
    setStatus(error.message, true);
  }
}

async function inspectPage(pageNumber, recordHistory = true) {
  if (
    !Number.isInteger(pageNumber) ||
    pageNumber < 1 ||
    pageNumber > pageCount
  ) {
    setStatus("Choose a page from 1 to " + pageCount + ".", true);
    return;
  }
  if (
    recordHistory &&
    pageDialog.open &&
    currentPage &&
    currentPage.pageNumber !== pageNumber
  )
    pageHistory.push(currentPage.pageNumber);
  if (!pageDialog.open) {
    pageHistory = [];
    currentPage = null;
    pageDialog.showModal();
  }
  const sequence = ++pageSequence;
  const version = overviewVersion;
  pageDialogTitle.textContent = "Page " + pageNumber;
  pageOutput.textContent = "Reading page bytes…";
  pageOutput.setAttribute("aria-busy", "true");
  try {
    const page = await request("/api/pages/" + pageNumber);
    if (sequence !== pageSequence || version !== overviewVersion) return;
    renderPage(page);
  } catch (error) {
    if (sequence === pageSequence) pageOutput.textContent = error.message;
  } finally {
    if (sequence === pageSequence) pageOutput.removeAttribute("aria-busy");
  }
}

function openDatabaseChooser() {
  document.querySelector("#upload-error").hidden = true;
  databaseDialog.showModal();
}

document.addEventListener("click", (event) => {
  if (event.target.closest("[data-open-database]")) openDatabaseChooser();
  if (event.target.closest("[data-close-database]")) databaseDialog.close();
  if (event.target.closest("[data-open-learn]")) setView("learn");
});

uploadForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  const file = fileInput.files[0];
  if (!file) return;
  uploadButton.disabled = true;
  document.querySelector("#open-sample").disabled = true;
  document.querySelector("#upload-error").hidden = true;
  overviewVersion++;
  setStatus("Opening " + file.name + "…");
  try {
    const formData = new FormData();
    formData.append("file", file);
    const wal = document.querySelector("#wal-file").files[0];
    if (wal) formData.append("wal", wal);
    renderOverview(
      await request("/api/database", { method: "POST", body: formData }),
    );
    if (!tables.length)
      setStatus("Opened " + file.name + ". No stored tables were found.");
  } catch (error) {
    const alert = document.querySelector("#upload-error");
    alert.textContent =
      error.message +
      (workspace.hidden ? "" : " Your previous snapshot is still open.");
    alert.hidden = false;
    setStatus("The file could not be opened.", true);
  } finally {
    uploadButton.disabled = false;
    document.querySelector("#open-sample").disabled = false;
  }
});

tablesElement.addEventListener("click", (event) => {
  const button = event.target.closest("[data-table-index]");
  if (button) selectTable(Number(button.dataset.tableIndex));
});

document.querySelector("#indexes").addEventListener("click", (event) => {
  const button = event.target.closest("[data-index]");
  if (button) selectIndex(Number(button.dataset.index));
});

viewButtons.forEach((button) =>
  button.addEventListener("click", () => {
    setView(button.dataset.view);
    if (
      activeView === "query" &&
      !currentResult &&
      selectedTable?.supportsQueries
    )
      runQueryForSelectedTable();
  }),
);

document
  .querySelector("#explore-nav")
  .addEventListener("click", () => setView(lastObjectView));
document.querySelector(".view-switch").addEventListener("keydown", (event) => {
  if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
  const tabs = [...document.querySelectorAll('[role="tab"]')].filter(
    (tab) => !tab.disabled,
  );
  const index = tabs.indexOf(document.activeElement);
  let next =
    event.key === "Home"
      ? 0
      : event.key === "End"
        ? tabs.length - 1
        : (index + (event.key === "ArrowRight" ? 1 : -1) + tabs.length) %
          tabs.length;
  event.preventDefault();
  tabs[next].focus();
  tabs[next].click();
});

queryForm.addEventListener("submit", (event) => {
  event.preventDefault();
  runQueryForSelectedTable();
});
sqlInput.addEventListener("keydown", (event) => {
  if ((event.ctrlKey || event.metaKey) && event.key === "Enter") {
    event.preventDefault();
    if (!queryButton.disabled) runQueryForSelectedTable();
  }
});
document.querySelectorAll("[data-preset]").forEach((button) =>
  button.addEventListener("click", () => {
    if (!selectedTable) return;
    sqlInput.value =
      "SELECT " +
      (button.dataset.preset === "count" ? "count(*)" : "*") +
      " FROM " +
      quoteIdentifier(selectedTable.name);
    runQueryForSelectedTable();
  }),
);

document.querySelector("#object-filter").addEventListener("input", (event) => {
  const needle = event.target.value.trim().toLocaleLowerCase();
  const choices = [
    ...document.querySelectorAll("[data-table-index], [data-index]"),
  ];
  choices.forEach((button) => {
    button.hidden = !button.textContent.toLocaleLowerCase().includes(needle);
  });
  document.querySelector("#no-objects").hidden = choices.some(
    (button) => !button.hidden,
  );
});

workspace.addEventListener("click", (event) => {
  const page = event.target.closest("[data-page-number]");
  if (page) inspectPage(Number(page.dataset.pageNumber));
  const cell = event.target.closest("[data-cell-row]");
  if (cell && currentResult) {
    const row = Number(cell.dataset.cellRow);
    const column = Number(cell.dataset.cellColumn);
    const value = currentResult.rows[row][column];
    document.querySelector("#value-title").textContent =
      currentResult.columns[column] + " · result row " + (row + 1);
    document.querySelector("#full-value").textContent = value;
    document.querySelector("#value-note").textContent =
      value.length.toLocaleString() + " characters · formatted value";
    valueDialog.showModal();
  }
});
document
  .querySelector("#close-value")
  .addEventListener("click", () => valueDialog.close());
document.querySelector("#copy-value").addEventListener("click", async () => {
  try {
    await navigator.clipboard.writeText(
      document.querySelector("#full-value").textContent,
    );
    document.querySelector("#value-note").textContent = "Copied to clipboard.";
  } catch {
    document.querySelector("#value-note").textContent =
      "Clipboard access was unavailable. Select the text above to copy it.";
  }
});
document
  .querySelector("#inspect-root")
  .addEventListener("click", () =>
    inspectPage((selectedIndex || selectedTable).rootPage),
  );
document.querySelector("#page-jump").addEventListener("submit", (event) => {
  event.preventDefault();
  inspectPage(Number(document.querySelector("#page-number").value));
});
document
  .querySelector("#close-page-dialog")
  .addEventListener("click", () => pageDialog.close());
pageDialog.addEventListener("close", () => {
  pageSequence++;
});
pageDialog.addEventListener("click", (event) => {
  if (event.target !== pageDialog) return;
  const bounds = pageDialog.getBoundingClientRect();
  if (
    event.clientX < bounds.left ||
    event.clientX > bounds.right ||
    event.clientY < bounds.top ||
    event.clientY > bounds.bottom
  )
    pageDialog.close();
});
pageOutput.addEventListener("click", (event) => {
  if (event.target.closest("#page-back")) {
    const previous = pageHistory.pop();
    if (previous !== undefined) inspectPage(previous, false);
    return;
  }
  const link = event.target.closest("[data-page-number]");
  if (link) {
    inspectPage(Number(link.dataset.pageNumber));
    return;
  }
  const regionButton = event.target.closest("[data-region]");
  if (regionButton) {
    selectedRegion = currentPage.regions.find(
      (region) => region.offset === Number(regionButton.dataset.regionOffset),
    );
    if (!selectedRegion) return;
    hexOffset = Math.floor(selectedRegion.offset / 256) * 256;
    document.querySelector("#hex-selection").textContent =
      selectedRegion.label +
      " · bytes " +
      selectedRegion.offset +
      "–" +
      (selectedRegion.offset + selectedRegion.length - 1) +
      " · " +
      selectedRegion.length +
      " bytes";
    renderHex();
    return;
  }
  const move = event.target.closest("[data-hex-move]");
  if (move) {
    hexOffset += Number(move.dataset.hexMove);
    renderHex();
  }
});

document.querySelectorAll("[data-learn-action]").forEach((button) =>
  button.addEventListener("click", () => {
    if (button.dataset.learnAction === "header") inspectPage(1);
    else setView("tree");
  }),
);

document
  .querySelector("#open-sample")
  .addEventListener("click", async (event) => {
    event.target.disabled = true;
    uploadButton.disabled = true;
    setStatus("Opening the sample…");
    try {
      renderOverview(await request("/api/database/sample", { method: "POST" }));
    } catch (error) {
      setStatus(error.message, true);
    } finally {
      event.target.disabled = false;
      uploadButton.disabled = false;
    }
  });
