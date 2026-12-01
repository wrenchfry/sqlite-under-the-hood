const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const { chromium } = require("playwright-core");
const AxeBuilder = require("@axe-core/playwright").default;

const baseUrl = process.env.EXPLORER_URL || "http://127.0.0.1:5087";
const artifacts = path.join(__dirname, "artifacts");
fs.mkdirSync(artifacts, { recursive: true });
const launch = { headless: true };
if (process.env.CHROME_PATH) launch.executablePath = process.env.CHROME_PATH;
else if (process.platform === "win32")
  launch.executablePath =
    "C:/Program Files/Google/Chrome/Application/chrome.exe";
else launch.channel = "chrome";

async function checkAccessibility(page, label) {
  const result = await new AxeBuilder({ page })
    .withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"])
    .analyze();
  fs.writeFileSync(
    path.join(artifacts, `accessibility-${label}.json`),
    JSON.stringify(result.violations, null, 2),
  );
  assert.deepEqual(
    result.violations.map((issue) => ({
      id: issue.id,
      impact: issue.impact,
      count: issue.nodes.length,
      elements: issue.nodes.slice(0, 5).map((node) => node.target),
    })),
    [],
    label,
  );
}

async function noPageOverflow(page) {
  const size = await page.evaluate(() => ({
    viewport: window.innerWidth,
    content: document.documentElement.scrollWidth,
  }));
  assert.ok(
    size.content <= size.viewport,
    `Page overflow: ${JSON.stringify(size)}`,
  );
}

(async () => {
  const browser = await chromium.launch(launch);
  try {
    const context = await browser.newContext({
      viewport: { width: 1440, height: 1000 },
      reducedMotion: "reduce",
    });
    const page = await context.newPage();
    const errors = [];
    page.on("pageerror", (error) => errors.push(error.message));
    await page.goto(baseUrl);
    await page.screenshot({
      path: path.join(artifacts, "welcome-desktop.png"),
      fullPage: true,
    });
    await checkAccessibility(page, "welcome");
    await page.setViewportSize({ width: 320, height: 740 });
    await noPageOverflow(page);
    await page.screenshot({
      path: path.join(artifacts, "welcome-mobile.png"),
      fullPage: true,
    });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page
      .getByRole("button", { name: "Explore the sample", exact: true })
      .click();
    await page.locator("#query-output tbody tr").first().waitFor();
    assert.equal(await page.locator("#intro").isVisible(), false);
    assert.ok((await page.locator("#query-output tbody tr").count()) > 1);
    const rowHeight = await page
      .locator("#query-output tbody tr")
      .nth(1)
      .evaluate((row) => row.getBoundingClientRect().height);
    assert.ok(
      rowHeight < 100,
      `Long value stretched result row to ${rowHeight}px`,
    );
    await page.screenshot({
      path: path.join(artifacts, "rows-desktop.png"),
      fullPage: true,
    });
    await checkAccessibility(page, "rows");
    await noPageOverflow(page);

    await page.locator("[data-cell-row]").first().click();
    await page.getByRole("dialog", { name: "name · result row 2" }).waitFor();
    assert.equal(
      (await page.locator("#full-value").textContent()).length,
      6000,
    );
    await page.keyboard.press("Escape");
    assert.equal(await page.locator("#value-dialog").isVisible(), false);

    await page.locator("#walkthrough > summary").click();
    await page
      .getByRole("button", { name: "Start walkthrough", exact: true })
      .click();
    await page.waitForFunction(
      () =>
        document.querySelector("#walkthrough-title").textContent ===
        "1. Read the count",
    );
    assert.match(
      await page.locator("#walkthrough-description").textContent(),
      /answer is 160/,
    );
    assert.equal(await page.locator("[data-row-location]").count(), 0);
    assert.equal(
      await page.locator("#query-output tbody td").textContent(),
      "160",
    );
    const rowsResponse = page.waitForResponse((response) =>
      response.url().endsWith("/api/query"),
    );
    await page
      .getByRole("button", { name: "Show stored rows", exact: true })
      .click();
    const rowResult = await (await rowsResponse).json();
    await page.waitForFunction(
      () =>
        document.querySelector("#walkthrough-title").textContent ===
        "2. Follow a stored row",
    );
    assert.equal(await page.locator("[data-row-location]").count(), 160);
    assert.equal(
      await page.locator("#trace-disclosure").getAttribute("open"),
      null,
    );
    const firstRecordResponse = page.waitForResponse((response) =>
      response
        .url()
        .endsWith(`/api/pages/${rowResult.rowLocations[0].pageNumber}`),
    );
    await page
      .getByRole("button", { name: "Inspect first row", exact: true })
      .click();
    const firstRecordPage = await (await firstRecordResponse).json();
    await page.locator(".row-context").waitFor();
    assert.match(await page.locator(".row-context").textContent(), /Desk lamp/);
    assert.match(
      await page.locator("#hex-selection").textContent(),
      new RegExp(`^Cell ${rowResult.rowLocations[0].cellIndex + 1} · bytes`),
    );
    assert.ok((await page.locator(".hex-byte.selected").count()) > 0);
    const firstRecordCell = firstRecordPage.cells.find(
      (cell) => cell.index === rowResult.rowLocations[0].cellIndex,
    );
    assert.match(
      await page.locator("#hex-range").textContent(),
      new RegExp(`^${Math.floor(firstRecordCell.offset / 16) * 16}–`),
    );
    await checkAccessibility(page, "result-record");
    await page.screenshot({
      path: path.join(artifacts, "result-record-desktop.png"),
      fullPage: true,
    });
    await page.keyboard.press("Escape");
    assert.equal(
      await page.locator("#walkthrough-title").textContent(),
      "3. Read the record bytes",
    );

    const overflowLocation = rowResult.rowLocations[1];
    const recordResponse = page.waitForResponse((response) =>
      response.url().endsWith(`/api/pages/${overflowLocation.pageNumber}`),
    );
    await page.locator('[data-row-location="1"]').click();
    const recordPage = await (await recordResponse).json();
    const overflowCell = recordPage.cells.find(
      (cell) => cell.index === overflowLocation.cellIndex,
    );
    await page.locator(".row-context").waitFor();
    assert.match(
      await page.locator(".row-context").textContent(),
      /continues on .* overflow pages/,
    );
    await page.locator("#page-output details > summary").click();
    await page
      .locator(".cell-list li")
      .nth(overflowLocation.cellIndex)
      .getByRole("button", {
        name: `Page ${overflowCell.overflowPages[0]}`,
        exact: true,
      })
      .click();
    await page
      .getByRole("heading", {
        name: `Page ${overflowCell.overflowPages[0]}`,
        exact: true,
      })
      .waitFor();
    await page.locator("#hex-grid .hex-byte").first().waitFor();
    assert.equal(await page.locator(".row-context").count(), 0);
    await page.locator("#page-back").click();
    await page.locator(".row-context").waitFor();
    assert.match(
      await page.locator(".row-context").textContent(),
      /Result row 2/,
    );
    assert.ok((await page.locator(".hex-byte.selected").count()) > 0);
    await page.keyboard.press("Escape");

    let releaseQuery;
    let responseReady;
    const delayedQuery = new Promise((resolve) => {
      releaseQuery = resolve;
    });
    const queryStarted = new Promise((resolve) => {
      responseReady = resolve;
    });
    await page.route("**/api/query", async (route) => {
      const response = await route.fetch();
      responseReady();
      await delayedQuery;
      await route.fulfill({ response });
    });
    try {
      await page.locator("#sql").fill("SELECT count(*) FROM inventory");
      await page.locator('#query-form button[type="submit"]').click();
      await queryStarted;
      await page.locator("#sql").fill("SELECT name FROM inventory");
      const responseArrived = page.waitForResponse((response) =>
        response.url().endsWith("/api/query"),
      );
      releaseQuery();
      await responseArrived;
      assert.equal(
        await page.locator("#query-output").getAttribute("aria-busy"),
        null,
      );
      assert.equal(
        await page.locator("#status").textContent(),
        "Query changed. Run it to refresh the results.",
      );
      assert.equal(await page.locator("#query-output tbody tr").count(), 160);
      assert.match(
        await page.locator(".result-summary").textContent(),
        /Previous query results/,
      );
    } finally {
      releaseQuery();
      await page.unroute("**/api/query");
    }

    await page.getByRole("tab", { name: "Schema", exact: true }).click();
    await page.locator("#schema-output .schema-sql").waitFor();
    assert.match(
      await page.locator("#schema-output").textContent(),
      /rowid alias/,
    );
    await page.getByRole("tab", { name: "Schema", exact: true }).focus();
    await page.keyboard.press("ArrowLeft");
    assert.equal(
      await page
        .getByRole("tab", { name: "B-tree", exact: true })
        .getAttribute("aria-selected"),
      "true",
    );
    await page.locator("#tree-output .tree-row").first().waitFor();
    await page.screenshot({
      path: path.join(artifacts, "btree-desktop.png"),
      fullPage: true,
    });
    await page.locator("#inspect-root").click();
    await page.locator("#hex-grid .hex-byte").first().waitFor();
    await page
      .getByRole("button", { name: "B-tree header", exact: true })
      .click();
    assert.ok((await page.locator(".hex-byte.selected").count()) > 0);
    await page
      .getByRole("button", { name: "Later bytes", exact: true })
      .click();
    await page
      .getByRole("button", { name: "Earlier bytes", exact: true })
      .click();
    assert.ok(
      (await page.locator(".hex-byte.selected").count()) > 0,
      "Selection should persist across chunks",
    );
    await page.locator("#page-children > summary").click();
    await page
      .locator("#page-dialog")
      .getByRole("button", { name: "Page 14", exact: true })
      .click();
    await page.getByRole("heading", { name: "Page 14", exact: true }).waitFor();
    await page.locator("#hex-grid .hex-byte").first().waitFor();
    await page.locator("#page-back").click();
    await page.getByRole("heading", { name: "Page 2", exact: true }).waitFor();
    await page.locator("#hex-grid .hex-byte").first().waitFor();
    await page.screenshot({
      path: path.join(artifacts, "page-inspector-desktop.png"),
      fullPage: true,
    });
    await checkAccessibility(page, "page");
    await page.keyboard.press("Escape");
    assert.equal(await page.locator("#page-dialog").isVisible(), false);

    await page
      .getByRole("button", { name: "Diagnostics", exact: true })
      .click();
    await page.locator("#diagnostics-output .tree-explainer").waitFor();
    assert.equal(await page.locator("#object-workspace").isVisible(), false);
    await page.getByRole("button", { name: "Explore", exact: true }).click();
    assert.equal(await page.locator("#object-workspace").isVisible(), true);
    await page.locator("#indexes [data-index]").first().click();
    assert.equal(
      await page
        .getByRole("tab", { name: "Rows & SQL", exact: true })
        .isEnabled(),
      false,
    );
    await page.getByRole("button", { name: "Free pages", exact: true }).click();
    await page.getByRole("button", { name: "Explore", exact: true }).click();
    await page.locator("[data-table-index]").click();
    assert.equal(await page.locator("#object-workspace").isVisible(), true);
    await page.getByRole("tab", { name: "Rows & SQL", exact: true }).click();
    await page.locator("#query-output tbody tr").first().waitFor();
    await page.locator("#sql").fill("SELECT count(*) FROM inventory");
    await page.locator("#sql").press("Control+Enter");
    await page.waitForFunction(
      () =>
        document.querySelector("#query-output tbody")?.rows.length === 1 &&
        document.querySelector("#query-output tbody td")?.textContent === "160",
    );
    await page.locator("#object-filter").fill("does-not-exist");
    assert.equal(await page.locator("#no-objects").isVisible(), true);
    await page.locator("#object-filter").fill("");

    await page.locator("[data-open-database]").first().click();
    await page.locator("#database-file").setInputFiles({
      name: "invalid.sqlite",
      mimeType: "application/octet-stream",
      buffer: Buffer.from("not a database"),
    });
    await page.locator("#upload-form button[type=submit]").click();
    await page.locator("#upload-error").waitFor();
    assert.match(
      await page.locator("#upload-error").textContent(),
      /previous snapshot is still open/,
    );
    await page.keyboard.press("Escape");
    assert.equal(await page.locator("#workspace").isVisible(), true);
    await page.getByRole("button", { name: "Count rows", exact: true }).click();
    await page.waitForFunction(
      () =>
        document.querySelector("#query-output tbody")?.rows.length === 1 &&
        document.querySelector("#query-output tbody td")?.textContent === "160",
    );

    await page.getByRole("button", { name: "All rows", exact: true }).click();
    await page.waitForFunction(
      () => document.querySelector("#query-output tbody")?.rows.length === 160,
    );

    await page.setViewportSize({ width: 390, height: 844 });
    await page.setViewportSize({ width: 320, height: 740 });
    await noPageOverflow(page);
    await page.setViewportSize({ width: 390, height: 844 });
    await noPageOverflow(page);
    await page.screenshot({
      path: path.join(artifacts, "rows-mobile.png"),
      fullPage: true,
    });
    await checkAccessibility(page, "mobile");
    await page.locator('[data-row-location="0"]').click();
    await page.locator(".row-context").waitFor();
    await noPageOverflow(page);
    await checkAccessibility(page, "mobile-record");
    await page.screenshot({
      path: path.join(artifacts, "result-record-mobile.png"),
      fullPage: true,
    });
    await page.keyboard.press("Escape");
    await page
      .getByRole("button", { name: "Inspect root page", exact: true })
      .click();
    await page.locator("#hex-grid .hex-byte").first().waitFor();
    await noPageOverflow(page);
    const dialogBounds = await page.locator("#page-dialog").boundingBox();
    assert.ok(dialogBounds.width <= 390 && dialogBounds.x >= 0);
    await page.screenshot({
      path: path.join(artifacts, "page-inspector-mobile.png"),
      fullPage: true,
    });
    await checkAccessibility(page, "mobile-page");
    await page.keyboard.press("Escape");
    assert.deepEqual(errors, []);
    console.log(
      "Chrome checks passed: guided query walkthrough, row-to-record links, overflow navigation, edited-query recovery, desktop/mobile layout, keyboard controls, upload recovery and WCAG A/AA checks.",
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
