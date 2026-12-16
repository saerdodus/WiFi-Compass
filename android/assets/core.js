"use strict";
// This file is shared by the offline WebView and the Node test harness. Keep it
// independent of Android, DOM state and the local preference store.
const defaults = {
  lang: "zh",
  aps: 3,
  n: 20,
  wait: 1200,
  min: -76,
  fail: 50,
  p95: 0,
  peak: 0,
  early: false,
  remember: false,
  band: "",
  fav: false,
  margin: 5,
};
// The same BSSID can be observed under more than one network name. Encode both
// fields without relying on a separator that could also occur in an SSID.
const idOf = (a) => JSON.stringify([a.ssid, a.id]);
const sameAP = (a, b) => !!(a && b && a.id === b.id && a.ssid === b.ssid);
// Mirror Probe.allowed so history and scan results use the same network scope.
const mind = (s) =>
  ["0000_MIND_1x", "0001_MIND_web", "MIND-wireless-ap-bg", "MIND-wireless-ap-n"].includes(s);
const scoped = (ssid, a) => !!ssid && (a.ssid === ssid || (mind(ssid) && mind(a.ssid)));
// Failures count toward the denominator but never enter the sorted latency list.
// P95 uses the nearest rank, so a single spike in 20 samples can exceed P95.
function metrics(points, k) {
  const ok = points
      .map((a) => a[k])
      .filter((v) => Number.isFinite(v) && v >= 0)
      .sort((a, b) => a - b),
    n = ok.length,
    sent = points.length;
  return {
    sent,
    failed: sent - n,
    median: n ? Math.round(5 * (ok[(n - 1) >> 1] + ok[n >> 1])) / 10 : null,
    p95: n ? ok[Math.ceil(n * 0.95) - 1] : null,
    peak: n ? ok[n - 1] : null,
  };
}
// Mirror Result.Quality in windows/Wireless.cs. A null score disqualifies the
// AP without discarding its raw trace. Only TCP enters the ranking.
function assess(points, p) {
  const tcp = metrics(points, "tcp"),
    dns = metrics(points, "dns"),
    excluded = [];
  if (!tcp.sent || tcp.median == null || tcp.failed * 100 >= p.fail * tcp.sent)
    excluded.push("failure");
  if (p.p95 > 0 && tcp.p95 > p.p95) excluded.push("p95");
  if (p.peak > 0 && tcp.peak > p.peak) excluded.push("peak");
  return {
    tcp,
    dns,
    excluded,
    score: excluded.length
      ? null
      : Math.round(10 * (tcp.median * 0.35 + tcp.p95 * 0.65 + (1500 * tcp.failed) / tcp.sent)) / 10,
  };
}
// Always include the baseline. Recompute diversity bonuses after every pick so
// another channel is considered before filling the list with near-duplicates.
function plan(current, others, p, favorite) {
  if (!current) return [];
  const list = [current],
    pool = others.filter((a) => !sameAP(a, current) && a.rssi >= p.min && a.ch > 0 && a.age <= 120);
  while (list.length < p.aps && pool.length) {
    const priority = (a) =>
      a.rssi +
      (favorite(a) ? 7 : 0) +
      (list.some((b) => a.band === b.band && a.ch === b.ch) ? 0 : 11) +
      (list.some((b) => a.band === b.band) ? 0 : 4);
    pool.sort((a, b) => priority(b) - priority(a));
    list.push(pool.shift());
  }
  return list;
}
// Prefer an eligible baseline within the stay margin. A null result marks a
// skipped slot and must not shift the baseline to a different AP.
function winner(results, margin) {
  const good = results.filter((x) => x && x.score != null).sort((a, b) => a.score - b.score);
  if (!good.length) return null;
  return results[0] && results[0].score != null && results[0].score <= good[0].score + margin
    ? results[0]
    : good[0];
}
if (typeof module !== "undefined")
  module.exports = { metrics, assess, plan, winner, defaults, scoped };
