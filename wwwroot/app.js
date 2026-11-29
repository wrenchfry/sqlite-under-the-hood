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
const queryView = document.querySelector("#query-view");
const treeView = document.querySelector("#tree-view");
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
  setView("query");
  const database = response.database;
  overviewVersion++;
  tables = database.tables;
  indexes = database.indexes;
  selectedIndex = null;
  pageCount = database.pageCount;
  document.querySelector('#snapshot-note').textContent = database.snapshot;
  document.querySelector('#page-number').max = pageCount;
  document.querySelector('#trace-output').replaceChildren();
  document.querySelector('#indexes').innerHTML = indexes.length ? indexes.map((item, index) => `<button type="button" class="table-choice" data-index="${index}" aria-pressed="false"><span>${escapeHtml(item.name)}</span><small>Index · root page ${item.rootPage}</small></button>`).join('') : '<p class="muted">No indexes in this snapshot.</p>';
  selectedTable = null;

  document.querySelector("#file-name").textContent = response.fileName;
  metadataElement.innerHTML = [
    ["Page size", `${database.pageSize.toLocaleString()} bytes`],
    ["Pages", database.pageCount.toLocaleString()],
    ["Encoding", database.textEncoding],
    ["File size", formatBytes(database.fileSizeBytes)],
    ["Tables", database.tables.length],
  ]
    .map(
      ([label, value]) =>
        `<div><dt>${label}</dt><dd>${escapeHtml(value)}</dd></div>`,
    )
    .join("");

  tableCountElement.textContent = String(tables.length);
  tablesElement.innerHTML = tables.length
    ? tables
        .map(
          (table, index) => `
            <button
              type="button"
              class="table-choice"
              data-table-index="${index}"
              aria-pressed="false"
            >
              <span>${escapeHtml(table.name)}</span>
              <small>Root page ${table.rootPage} · ${table.columns.length} columns</small>
            </button>`,
        )
        .join("")
    : '<p class="muted">No supported tables were found in this file.</p>';

  workspace.hidden = false;
  sqlInput.disabled = tables.length === 0;
  queryButton.disabled = tables.length === 0;
  selectedTableElement.textContent = tables.length
    ? "Choose a table"
    : "No supported tables";
  setEmptyOutput(
    queryOutput,
    tables.length
      ? "Choose a table to start."
      : "This database does not contain a supported table.",
  );
  setEmptyOutput(
    treeOutput,
    tables.length
      ? "Choose a table, then open Storage pages."
      : "This database does not contain a supported table.",
  );

  if (tables.length > 0) {
    selectTable(0, true);
  }
}

function selectTable(index, runQuery = true) {
  const table = tables[index];
  if (!table) {
    return;
  }

  selectedIndex = null;
  document.querySelectorAll("[data-index]").forEach(button => button.setAttribute("aria-pressed", "false"));
  document.querySelector("#trace-output").replaceChildren();
  selectedTable = table;
  selectedTableElement.textContent = table.name;
  sqlInput.value = `SELECT * FROM "${table.name.replaceAll('"', '""')}"`;
  sqlInput.disabled = false;
  queryButton.disabled = false;

  tablesElement.querySelectorAll("[data-table-index]").forEach((button) => {
    const isSelected = Number(button.dataset.tableIndex) === index;
    button.setAttribute("aria-pressed", String(isSelected));
  });

  setEmptyOutput(queryOutput, `Run a query to read rows from ${table.name}.`);
  setEmptyOutput(
    treeOutput,
    `Select Storage pages to inspect the B-tree for ${table.name}.`,
  );
  if (activeView === "tree") {
    setView("query");
  }
  if (runQuery) {
    runQueryForSelectedTable();
  }
}

function setView(view) {
  activeView = view;
  document.querySelectorAll(".view-panel").forEach(panel => { panel.hidden = panel.id !== view + "-view"; });
  viewButtons.forEach(button => {
    const active = button.dataset.view === view;
    button.classList.toggle("active", active);
    button.setAttribute("aria-pressed", String(active));
  });
  if (view === "tree" && (selectedTable || selectedIndex)) loadTree((selectedIndex || selectedTable).name);
  if (["wal", "freelist", "diagnostics"].includes(view)) loadStructure(view);
}

function renderQuery(result) {
  const headers = result.columns
    .map((column) => `<th scope="col">${escapeHtml(column)}</th>`)
    .join("");
  const rows = result.rows
    .map(
      (row) =>
        `<tr>${row.map((value) => `<td>${escapeHtml(value)}</td>`).join("")}</tr>`,
    )
    .join("");
  const count = result.rows.length;
  const message = result.truncated
    ? `Showing the first ${count} rows. Narrow the query to see fewer results.`
    : `${count} ${count === 1 ? "row" : "rows"} returned.`;
  const notice = result.truncated
    ? '<p class="notice">Results stop at 500 rows or 4 MiB of values. Select fewer columns or narrow the filter.</p>'
    : "";
  const emptyRow = result.columns.length
    ? `<tr><td colspan="${result.columns.length}">No rows matched this query.</td></tr>`
    : "";

  queryOutput.classList.remove("empty");
  queryOutput.innerHTML = `
    <p class="result-summary">${message}</p>
    ${notice}
    <div class="table-scroll">
      <table>
        <thead><tr>${headers}</tr></thead>
        <tbody>${rows || emptyRow}</tbody>
      </table>
    </div>`;
  renderTrace(result.trace);
}

function renderTree(nodes) {
  const pages = nodes
    .map((node) => {
      const children = node.childPages.length
        ? `Child pages: ${node.childPages.join(", ")}`
        : "No child pages";
      return `
        <article class="page-card">
          <div class="page-card-main">
            <strong>Page ${node.pageNumber}</strong>
            <span class="page-kind">${escapeHtml(node.pageType)}</span>
          </div>
          <p>${node.cellCount} ${node.cellCount === 1 ? "cell" : "cells"} · ${children}</p>
          <button type="button" data-page-number="${node.pageNumber}">
            Inspect page
          </button>
        </article>`;
    })
    .join("");

  treeOutput.classList.remove("empty");
  treeOutput.innerHTML = `
    <p class="tree-explainer">
      Start at the table’s root page. Interior pages point to child pages;
      leaf table pages hold rows. Index cells store keys on both interior and leaf pages.
    </p>
    <div class="tree-list">${pages}</div>`;
}

function pageLink(number, label = "Page " + number) {
  return `<button type="button" class="page-link" data-page-number="${number}">${escapeHtml(label)}</button>`;
}

function renderPage(page) {
  currentPage = page;
  hexOffset = 0;
  pageDialogTitle.textContent = "Page " + page.pageNumber;
  pageOutput.innerHTML = `
    <p class="page-type">${escapeHtml(page.pageType)}</p>
    ${page.diagnostic ? '<p class="notice">' + escapeHtml(page.diagnostic) + '</p>' : ''}
    <p>${page.cellCount} cells · snapshot page version</p>
    <div class="page-navigation">${page.pageNumber > 1 ? pageLink(page.pageNumber - 1, "Previous page") : ""}${page.pageNumber < pageCount ? pageLink(page.pageNumber + 1, "Next page") : ""}</div>
    <p>Children: ${page.childPages.map(number => pageLink(number)).join(" ") || "None"}</p>
    <details><summary>Decoded cells (${page.cells.length})</summary>
    <ul class="cell-list">${page.cells.map(cell => `<li>
      <button type="button" data-region="Cell ${cell.index + 1}">Cell ${cell.index + 1} · offset ${cell.offset} · ${cell.length} bytes</button>
      <span>${cell.rowId === null ? "" : "Row ID / separator: " + escapeHtml(cell.rowId)} ${cell.payloadSize === null ? "" : " · payload: " + cell.payloadSize + " bytes"}</span>
      <span>${escapeHtml(cell.values.map(v => v.length > 300 ? v.slice(0, 300) + "…" : v).join(" | "))}</span>
      ${cell.childPage ? pageLink(cell.childPage, "Left child: " + cell.childPage) : ""}
      ${cell.overflowPages.length ? "<span>Overflow: " + cell.overflowPages.map(n => pageLink(n)).join(" ") + "</span>" : ""}
    </li>`).join("")}</ul></details>
    <h3>Page bytes</h3>
    <p class="muted">Choose a structure to highlight its byte range. Hex offsets are relative to this page.</p>
    <div class="hex-legend">${page.regions.filter(r => !r.label.startsWith("Cell ")).map(r => `<button type="button" data-region="${escapeHtml(r.label)}">${escapeHtml(r.label)}</button>`).join("")}</div>
    <p id="hex-selection" role="status">All bytes · 256 bytes at a time</p>
    <div class="hex-controls"><button type="button" data-hex-move="-256">Earlier bytes</button><span id="hex-range"></span><button type="button" data-hex-move="256">Later bytes</button></div>
    <div id="hex-grid" class="hex-grid" aria-label="Hexadecimal page bytes"></div>`;
  renderHex();
}

function renderHex(selected = null) {
  const bytes = currentPage.hexPreview.match(/../g) || [];
  const end = Math.min(bytes.length, hexOffset + 256);
  document.querySelector("#hex-range").textContent = hexOffset + "–" + (end - 1) + " / " + bytes.length;
  pageOutput.querySelector('[data-hex-move="-256"]').disabled = hexOffset === 0;
  pageOutput.querySelector('[data-hex-move="256"]').disabled = end === bytes.length;
  let html = "";
  for (let offset = hexOffset; offset < end; offset += 16) {
    const row = bytes.slice(offset, Math.min(offset + 16, end));
    html += `<div class="hex-row"><span class="hex-address">${offset.toString(16).toUpperCase().padStart(4, "0")}</span><span class="hex-values">${row.map((value, index) => {
      const at = offset + index;
      const region = currentPage.regions.find(r => at >= r.offset && at < r.offset + r.length);
      const selectedByte = selected && at >= selected.offset && at < selected.offset + selected.length;
      const kind = region?.label === "Cell pointer array" ? "pointers" : region?.label.startsWith("Cell ") ? "cell" : region ? "header" : "";
      return `<span class="hex-byte ${kind} ${selectedByte ? "selected" : ""}" title="${escapeHtml((region?.label || "Unallocated / content") + " · byte " + at)}">${value}</span>`;
    }).join(" ")}</span><span class="hex-ascii">${escapeHtml(row.map(value => { const n = parseInt(value, 16); return n >= 32 && n <= 126 ? String.fromCharCode(n) : "."; }).join(""))}</span></div>`;
  }
  document.querySelector("#hex-grid").innerHTML = html;
}

function renderTrace(trace) {
  const output = document.querySelector("#trace-output");
  if (!trace) { output.replaceChildren(); return; }
  output.innerHTML = `<h3>Query traversal</h3><p>${escapeHtml(trace.strategy)}</p>
    <p>${trace.rowsExamined.toLocaleString()} rows examined · ${trace.pagesVisited.toLocaleString()} B-tree pages visited${trace.truncated ? " · first 512 steps shown" : ""}</p>
    <ol class="trace-steps">${trace.steps.map((step, index) => `<li><span>Step ${index + 1}</span>${pageLink(step.pageNumber)}<small>${escapeHtml(step.pageType)} · ${step.cellCount} cells</small></li>`).join("")}</ol>`;
}

async function loadStructure(view) {
  const output = document.querySelector("#" + view + "-output");
  const version = overviewVersion;
  setEmptyOutput(output, "Reading snapshot…");
  try {
    const data = await request("/api/" + view);
    if (version !== overviewVersion) return;
    output.classList.remove("empty");
    if (view === "wal") {
      output.innerHTML = `<p>${escapeHtml(data.message)}</p><p class="muted">Salts and cumulative checksums are validated before a frame is used. Page links open the latest committed snapshot version.</p><div id="wal-frames"></div>`;
      let start = 0;
      function frames() {
        const shown = data.frames.slice(start, start + 100);
        document.querySelector("#wal-frames").innerHTML = `<div class="hex-controls"><button type="button" data-wal-prev ${start === 0 ? "disabled" : ""}>Earlier frames</button><span>${data.frames.length ? start + 1 : 0}–${start + shown.length} / ${data.frames.length}</span><button type="button" data-wal-next ${start + shown.length >= data.frames.length ? "disabled" : ""}>Later frames</button></div><ol class="wal-timeline">${shown.map(frame => `<li class="${frame.isCommit ? "commit" : ""}"><strong>Frame ${frame.number}</strong> → ${pageLink(frame.pageNumber)} <span>${frame.isCommit ? "COMMIT · " + frame.databasePages + " database pages" : frame.number <= data.committedFrames ? "committed" : "uncommitted · ignored"}</span></li>`).join("")}</ol>`;
        output.querySelector("[data-wal-prev]").onclick = () => { start = Math.max(0, start - 100); frames(); };
        output.querySelector("[data-wal-next]").onclick = () => { start += 100; frames(); };
      }
      frames();
    } else if (view === "freelist") {
      output.innerHTML = `<p><strong>${data.totalPages}</strong> free pages · ${data.trunks.length} trunks</p>` + data.trunks.slice(0, 500).map(trunk => `<article class="page-card"><div><strong>Trunk ${trunk.pageNumber}</strong> → ${trunk.nextTrunk || "end"}<p>${trunk.leafPages.length} leaf entries</p>${pageLink(trunk.pageNumber, "Inspect trunk")}<details><summary>Free leaf pages</summary>${trunk.leafPages.slice(0, 500).map(n => pageLink(n)).join(" ")}${trunk.leafPages.length > 500 ? "<p>First 500 entries shown.</p>" : ""}</details></div></article>`).join("") + (data.trunks.length > 500 ? "<p>First 500 trunks shown.</p>" : "");
    } else {
      output.innerHTML = `<p>${data.complete ? "Inspection complete" : "Partial inspection"} · ${data.checkedPages} B-tree pages checked</p>${data.issues.length ? "<ul>" + data.issues.map(issue => `<li class="notice"><strong>${escapeHtml(issue.severity)}</strong> ${issue.pageNumber ? pageLink(issue.pageNumber) : ""} ${escapeHtml(issue.message)}</li>`).join("") + "</ul>" : '<p class="tree-explainer">No structural problems found within these checks.</p>'}`;
    }
  } catch (error) { setEmptyOutput(output, error.message); setStatus(error.message, true); }
}

async function runQueryForSelectedTable() {
  if (!selectedTable) {
    return;
  }

  setStatus(`Running query on ${selectedTable.name}…`);
  try {
    const version = overviewVersion;
    const sql = sqlInput.value;
    const result = await request("/api/query", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ sql: sqlInput.value }),
    });
    if (version !== overviewVersion || sql !== sqlInput.value) return;
    renderQuery(result);
    setStatus("Query complete. The database file was not modified.");
  } catch (error) {
    setEmptyOutput(queryOutput, error.message);
    setStatus(error.message, true);
  }
}

async function loadTree(tableName) {
  setEmptyOutput(treeOutput, `Loading storage pages for ${tableName}…`);
  try {
    const nodes = await request(
      `/api/tables/${encodeURIComponent(tableName)}/tree`,
    );
    if ((selectedIndex || selectedTable)?.name !== tableName || activeView !== "tree") {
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

async function inspectPage(pageNumber) {
  pageDialogTitle.textContent = `Page ${pageNumber}`;
  pageOutput.textContent = "Loading page details…";
  if (!pageDialog.open) {
    pageDialog.showModal();
  }

  try {
    renderPage(await request(`/api/pages/${pageNumber}`));
  } catch (error) {
    pageOutput.textContent = error.message;
    setStatus(error.message, true);
  }
}

uploadForm.addEventListener("submit", async (event) => {
  event.preventDefault();
  const file = fileInput.files[0];
  if (!file) {
    setStatus("Choose a SQLite database file first.", true);
    return;
  }

  uploadButton.disabled = true;
  setStatus("Opening and checking the database…");
  try {
    const formData = new FormData();
    formData.append("file", file);
    const wal = document.querySelector("#wal-file").files[0];
    if (wal) formData.append("wal", wal);
    renderOverview(
      await request("/api/database", { method: "POST", body: formData }),
    );
    setStatus(
      tables.length
        ? `Opened ${file.name}. Choose a table or run the suggested query.`
        : `Opened ${file.name}, but no supported tables were found.`,
    );
  } catch (error) {
    workspace.hidden = true;
    setStatus(error.message, true);
  } finally {
    uploadButton.disabled = false;
  }
});

tablesElement.addEventListener("click", (event) => {
  const button = event.target.closest("[data-table-index]");
  if (button) {
    selectTable(Number(button.dataset.tableIndex));
  }
});

viewButtons.forEach((button) => {
  button.addEventListener("click", () => {
    setView(button.dataset.view);
  });
});

queryForm.addEventListener("submit", (event) => {
  event.preventDefault();
  runQueryForSelectedTable();
});

workspace.addEventListener("click", (event) => {
  const button = event.target.closest("[data-page-number]");
  if (button) {
    inspectPage(Number(button.dataset.pageNumber));
  }
});

document
  .querySelector("#close-page-dialog")
  .addEventListener("click", () => pageDialog.close());

pageDialog.addEventListener("click", (event) => {
  if (event.target === pageDialog) {
    pageDialog.close();
  }
});


document.querySelector("#indexes").addEventListener("click", event => {
  const button = event.target.closest("[data-index]");
  if (!button) return;
  selectedIndex = indexes[Number(button.dataset.index)];
  selectedTable = null;
  selectedTableElement.textContent = selectedIndex.name;
  sqlInput.disabled = true;
  queryButton.disabled = true;
  document.querySelector("#trace-output").replaceChildren();
  setEmptyOutput(queryOutput, "Select a table to run a query. This index can be explored in Storage pages.");
  document.querySelectorAll("[data-table-index], [data-index]").forEach(item => item.setAttribute("aria-pressed", String(item === button)));
  setView("tree");
});

document.querySelector("#page-jump").addEventListener("submit", event => {
  event.preventDefault();
  inspectPage(Number(document.querySelector("#page-number").value));
});

pageOutput.addEventListener("click", event => {
  const link = event.target.closest("[data-page-number]");
  if (link) { inspectPage(Number(link.dataset.pageNumber)); return; }
  const regionButton = event.target.closest("[data-region]");
  if (regionButton) {
    const region = currentPage.regions.find(item => item.label === regionButton.dataset.region);
    if (!region) return;
    hexOffset = Math.floor(region.offset / 256) * 256;
    document.querySelector("#hex-selection").textContent = region.label + " · bytes " + region.offset + "–" + (region.offset + region.length - 1);
    renderHex(region);
    return;
  }
  const move = event.target.closest("[data-hex-move]");
  if (move) { hexOffset += Number(move.dataset.hexMove); renderHex(); }
});

document.querySelector("#open-sample").addEventListener("click", async event => {
  event.target.disabled = true;
  try {
    renderOverview(await request("/api/database/sample", { method: "POST" }));
    setStatus("Sample opened. Explore a table, its indexes, and the bytes.");
  } catch (error) { setStatus(error.message, true); }
  finally { event.target.disabled = false; }
});
