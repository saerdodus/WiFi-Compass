const fs = require("fs"),
  assert = require("assert"),
  path = require("path"),
  { chromium } = require("playwright");
// No real device, saved data or network connection is required.
const out = path.resolve(__dirname, "../build/previews");
fs.mkdirSync(out, { recursive: true });
const dir = __dirname + "/../assets/";
const asset = (n) => fs.readFileSync(dir + n, "utf8");
const html = asset("index.html")
  .replace("/*STYLE*/", () => asset("style.css"))
  .replace("/*APP*/", () => asset("app.js"))
  .replace("/*CORE*/", () => asset("core.js"));
const core = require("../assets/core.js");
let { assess, plan, scoped, defaults, winner } = core;
const stats = assess(
  Array.from({ length: 20 }, (_, i) => ({ tcp: i === 0 ? 1000 : 30, dns: 12 })),
  { ...defaults, peak: 500, p95: 30 },
);
assert.deepStrictEqual(stats.excluded, ["peak"]);
assert.equal(stats.tcp.p95, 30);
assert.equal(assess([{ tcp: -1 }, { tcp: 12 }], defaults).score, null);
assert.equal(assess([{ tcp: -1 }, { tcp: 12 }], { ...defaults, fail: 51 }).score, 762);
assert.equal(winner([{ score: 20 }, { score: 17 }], 5).score, 20);
assert.equal(winner([{ score: null }, { score: null }], 5), null);
assert(!scoped("0000_MIND_1x", { ssid: "unrelated" }));
const aps = Array.from({ length: 22 }, (_, i) => ({
  ssid: "Studio Wi-Fi",
  id: "02:43:50:00:01:" + String(i + 10),
  freq: i === 0 ? 5180 : i === 1 ? 5745 : i % 2 === 0 ? 2437 : 5220,
  band: i >= 2 && i % 2 === 0 ? "2.4" : "5",
  ch: i === 0 ? 36 : i === 1 ? 149 : i % 2 === 0 ? 6 : 44,
  rssi: -48 - i,
  age: 7,
  security: i === 2 || i === 3 ? "WPA2" : "EAP",
  speed: 866,
}));
const state = { fine: true, near: true, location: true, enabled: true, aps, current: aps[0] };
assert.equal(plan(aps[0], aps, { ...defaults, aps: 20 }, () => false).length, 20);
console.log("PASS statistics, exclusions, margin, network scope, 20 candidates");
(async () => {
  const browser = await chromium.launch({
    executablePath:
      process.env.CHROME_PATH || "C:/Program Files/Google/Chrome/Application/chrome.exe",
    headless: true,
    args: ["--disable-background-networking", "--disable-extensions"],
  });
  try {
    const page = await browser.newPage({
      viewport: { width: 393, height: 852 },
      isMobile: true,
      hasTouch: true,
      deviceScaleFactor: 2,
    });
    page.setDefaultTimeout(2600);
    let errors = [];
    page.on("pageerror", (e) => {
      console.error(e);
      errors.push(e.message);
    });
    // Expose just the bridge methods used by the bundled page and record their arguments.
    await page.evaluate(() => {
      window.saved = "{}";
      window.calls = [];
      window.Device = {
        load: () => saved,
        save: (s) => (window.saved = s),
        language: (k) => calls.push(["language", k]),
        stop: () => calls.push(["stop"]),
        runTest: (s) => calls.push(["runTest", s]),
        action: (k) => calls.push(["action", k]),
        target: (s, k) => calls.push(["target", s, k]),
        copy: (s) => calls.push(["copy", s]),
        exportData: (s) => calls.push(["export", s]),
      };
    });
    await page.clock.setFixedTime(new Date(2026, 4, 18, 14, 32, 0));
    await page.setContent(html);
    const click = (k) => page.locator(`[data-do="${k}"]`).first().click();
    const send = (k, v) => page.evaluate(([k, v]) => window.receive(k, v), [k, v]);
    const snap = (n) => page.screenshot({ path: out + "/" + n + ".png" });
    const noOverflow = async () =>
      assert(await page.evaluate(() => document.body.scrollWidth <= innerWidth + 1));
    await send("state", { fine: false });
    await click("ask");
    await snap("permission");
    await send("state", state);
    await click("test");
    const trace = [28, 36, 32, 39, 35, 31, 98, 41, 34, 32, 37, 286, 33, 30, 42, 35, 32, 46, 37, 31];
    for (let i = 0; i < 20; i++)
      await send("point", { tcp: trace[i], dns: 4 + (i % 5), rssi: -48, hasDns: true });
    await send("end", { reason: "done" });
    await page.evaluate(() => (document.getElementById("message").textContent = ""));
    await noOverflow();
    await snap("home");
    assert.equal(await page.evaluate(() => JSON.parse(saved).rows.length), 1);
    // Render each language through the same settings flow used on a device.
    for (const lang of ["en", "ja", "zh"]) {
      const slug = lang === "zh" ? "zh-CN" : lang;
      await click("page-settings");
      await page.selectOption("#s-lang", lang);
      await click("save");
      await page.evaluate(() => {
        document.getElementById("message").textContent = "";
        window.scrollTo(0, 0);
      });
      await noOverflow();
      await snap("android-" + slug);
      await click("page-compare");
      await noOverflow();
      await snap("compare-" + slug);
      await click("page-near");
    }
    await click("ap-1");
    assert.equal(await page.locator('[data-do="suggest"]').count(), 0);
    await click("target");
    await click("untarget");
    await click("ap-2");
    assert.equal(await page.locator('[data-do="suggest"]').count(), 1);
    await click("close");
    await click("page-settings");
    await snap("settings");
    await page.selectOption("#s-lang", "ja");
    await page.fill("#s-aps", "22");
    await click("save");
    assert.equal(await page.locator("#s-aps").count(), 1);
    await page.fill("#s-aps", "8");
    await page.fill("#s-peak", "700");
    await click("save");
    assert.equal(await page.evaluate(() => JSON.parse(saved).settings.aps), 8);
    await noOverflow();
    await snap("jp");
    await click("page-compare");
    await noOverflow();
    assert.equal(await page.locator(".pick:checked").count(), 8);
    await click("newQueue");
    await send("point", { tcp: 170, dns: 8 });
    await send("end", { reason: "done" });
    await snap("queue");
    assert.equal(await page.evaluate(() => JSON.parse(saved).queue.index), 1);
    await click("wifi");
    await send("state", { ...state, current: aps[1] });
    if (await page.locator('[data-do="actual"]').count()) await click("actual");
    else await click("stepTest");
    await send("point", { tcp: 28, dns: 8 });
    await send("end", { reason: "done" });
    for (let i = 0; i < 6; i++) await click("skip");
    await click("winner");
    await click("close");
    await click("share");
    await click("export");
    assert.equal(
      await page.evaluate(
        () => JSON.parse(calls.filter((a) => a[0] === "export").pop()[1]).measurements.length,
      ),
      3,
    );
    await click("endQueue");
    await click("page-settings");
    await page.selectOption("#s-lang", "en");
    await click("save");
    await page.setViewportSize({ width: 1000, height: 730 });
    await page.evaluate(() => (document.getElementById("message").textContent = ""));
    await noOverflow();
    await snap("tablet");
    await click("test");
    await send("point", { tcp: 40, dns: 20 });
    await send("end", { reason: "moved" });
    assert.equal(await page.evaluate(() => JSON.parse(saved).rows.length), 3);
    await click("test");
    await click("stop");
    await send("end", { reason: "stop" });
    await click("page-history");
    await snap("history");
    await click("page-near");
    await page.setViewportSize({ width: 320, height: 640 });
    await send("state", {
      ...state,
      current: { ...aps[0], ssid: "<img src=x onerror=alert(1)>" },
      aps: [{ ...aps[0], ssid: "<img src=x onerror=alert(1)>" }],
    });
    await noOverflow();
    assert.equal(await page.locator("img").count(), 0);
    await click("page-settings");
    await click("reset");
    await click("resetNow");
    assert.equal(await page.evaluate(() => JSON.parse(saved).settings.lang), "zh");
    assert.equal(errors.length, 0);
    console.log(
      "PASS simulated bridge, permissions, guided compare, early exit screens, target details, history, roaming, stop, validation, language switching, narrow layout, JSON, escaping and reset",
    );
  } finally {
    await browser.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
