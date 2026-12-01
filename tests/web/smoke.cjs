const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { JSDOM } = require("jsdom");

const baseUrl = process.env.EXPLORER_URL || "http://127.0.0.1:5087";
const root = path.resolve(__dirname, "../..");
const dom = new JSDOM(
  fs.readFileSync(path.join(root, "wwwroot/index.html"), "utf8"),
  { url: baseUrl, runScripts: "outside-only" },
);
const { window } = dom;
let cookie = "";
const pending = new Set();
const failures = [];
window.addEventListener("error", (event) => failures.push(event.error));
window.fetch = (url, options = {}) => {
  const operation = fetch(new URL(url, baseUrl), {
    ...options,
    headers: { ...options.headers, ...(cookie ? { Cookie: cookie } : {}) },
  }).then((response) => {
    const sessionCookie = response.headers.get("set-cookie");
    if (sessionCookie) cookie = sessionCookie.split(";")[0];
    return response;
  });
  pending.add(operation);
  operation.finally(() => pending.delete(operation));
  return operation;
};
window.HTMLDialogElement.prototype.showModal = function () {
  this.open = true;
};
window.HTMLDialogElement.prototype.close = function () {
  this.open = false;
};
window.eval(fs.readFileSync(path.join(root, "wwwroot/app.js"), "utf8"));
const document = window.document;

async function until(predicate, label) {
  const end = Date.now() + 10000;
  while (!predicate()) {
    if (failures.length) throw failures[0];
    if (Date.now() >= end)
      throw new Error(
        `Timed out: ${label}; ${document.querySelector("#status").textContent}`,
      );
    await Promise.all([...pending]);
    await new Promise((resolve) => setTimeout(resolve, 10));
  }
}
function clickView(view) {
  document.querySelector(`[data-view="${view}"]`).click();
}

(async () => {
  assert.equal(document.querySelector("#change-database").hidden, true);
  document.querySelector("#open-sample").click();
  await until(
    () => document.querySelector("#query-output table"),
    "sample query",
  );
  assert.equal(document.querySelector("#workspace").hidden, false);
  assert.equal(document.querySelector("#intro").hidden, true);
  assert.equal(document.querySelector("#change-database").hidden, false);
  assert.equal(document.querySelector("#trace-disclosure").open, false);
  assert.equal(document.activeElement.id, "summary-title");
  assert.ok(document.querySelectorAll("#indexes button").length >= 2);
  assert.match(
    document.querySelector("#trace-output").textContent,
    /rows examined/,
  );
  document.querySelector("#walkthrough-next").click();
  await until(
    () =>
      document.querySelector("#walkthrough-title").textContent ===
      "1. Read the count",
    "guided count",
  );
  assert.equal(document.querySelectorAll("[data-row-location]").length, 0);
  document.querySelector("#walkthrough-next").click();
  await until(
    () =>
      document.querySelector("#walkthrough-title").textContent ===
      "2. Follow a stored row",
    "guided rows",
  );
  assert.equal(document.querySelectorAll("[data-row-location]").length, 160);
  document.querySelector("#walkthrough-next").click();
  await until(() => document.querySelector(".row-context"), "guided record");
  assert.match(document.querySelector(".row-context").textContent, /Desk lamp/);
  assert.ok(document.querySelector(".hex-byte.selected"));
  document.querySelector("#close-page-dialog").click();

  clickView("tree");
  await until(
    () => document.querySelector("#tree-output [data-page-number]"),
    "table tree",
  );
  document.querySelector("#tree-output [data-page-number]").click();
  await until(() => document.querySelector("#hex-grid .hex-byte"), "hex bytes");
  assert.equal(document.querySelectorAll("#hex-grid .hex-byte").length, 256);
  document.querySelector('[data-region="B-tree header"]').click();
  assert.ok(document.querySelector(".hex-byte.selected"));
  document.querySelector('[data-hex-move="256"]').click();
  assert.match(document.querySelector("#hex-range").textContent, /^256/);
  document.querySelector("#close-page-dialog").click();

  document.querySelector("#indexes [data-index]").click();
  await until(
    () =>
      document
        .querySelector("#tree-output")
        .textContent.includes("index B-tree"),
    "index tree",
  );
  assert.equal(document.querySelector("#sql").disabled, true);

  clickView("freelist");
  await until(
    () => document.querySelector("#freelist-output .page-card"),
    "freelist",
  );
  clickView("wal");
  await until(
    () => document.querySelector("#wal-output").textContent.includes("No WAL"),
    "WAL state",
  );
  clickView("diagnostics");
  await until(
    () =>
      document
        .querySelector("#diagnostics-output")
        .textContent.includes("No structural problems"),
    "diagnostics",
  );
  clickView("learn");
  assert.equal(document.querySelector("#learn-view").hidden, false);

  document.querySelector("[data-table-index]").click();
  clickView("query");
  document.querySelector("#sql").value = "DELETE FROM inventory";
  document
    .querySelector("#query-form")
    .dispatchEvent(new window.Event("submit", { cancelable: true }));
  await until(
    () => document.querySelector("#status").classList.contains("error"),
    "invalid query",
  );
  assert.match(document.querySelector("#query-error").textContent, /SELECT/);

  // A new snapshot must not retain an inspector from the previous file.
  document.querySelector("#inspect-root").click();
  await until(() => document.querySelector("#hex-grid"), "old inspector");
  document.querySelector("#open-sample").click();
  await until(
    () => !document.querySelector("#open-sample").disabled,
    "snapshot replacement",
  );
  assert.equal(document.querySelector("#page-dialog").open, false);
  assert.equal(document.querySelector("#trace-disclosure").open, false);

  // A failed request for a view the user has left must not replace current feedback.
  const realFetch = window.fetch;
  let rejectTree;
  window.fetch = (url, options) =>
    String(url).includes("/tree")
      ? new Promise((resolve, reject) => {
          rejectTree = reject;
        })
      : realFetch(url, options);
  clickView("tree");
  clickView("schema");
  rejectTree(new Error("Old tree request failed"));
  await new Promise((resolve) => setTimeout(resolve, 0));
  assert.equal(
    document.querySelector("#status").classList.contains("error"),
    false,
  );
  window.fetch = realFetch;

  // A proxy returning an HTML success page must produce an actionable error.
  window.fetch = async () => ({
    ok: true,
    headers: { get: () => "text/html" },
  });
  clickView("query");
  document
    .querySelector("#query-form")
    .dispatchEvent(new window.Event("submit", { cancelable: true }));
  await until(
    () => !document.querySelector("#query-error").hidden,
    "unreadable response",
  );
  assert.match(
    document.querySelector("#query-error").textContent,
    /unreadable response/,
  );
  window.fetch = realFetch;
  assert.equal(failures.length, 0);
  console.log(
    "Web smoke checks passed: sample, rows, trace, table/index trees, hex selection/paging, freelist, WAL, diagnostics, lessons and query errors.",
  );
  window.close();
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
  window.close();
});
